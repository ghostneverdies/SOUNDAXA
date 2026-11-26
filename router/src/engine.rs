use crate::devices::{self, Capture, Faults, Queue};
use crate::mixer::{AudioQueue, Levels, Mixer, FRAMES, RATE};
use crate::speech::SpeechProcessor;
use crate::{Command, Source};
use serde_json::{json, Value};
use std::{
    sync::{mpsc, Arc, Mutex},
    thread,
    time::{Duration, Instant},
};

#[derive(Default)]
struct Streams {
    broadcast: Option<devices::Stream>,
    monitor: Option<devices::Stream>,
    microphone: Option<devices::Stream>,
    reference: Option<devices::Stream>,
    broadcast_id: String,
    monitor_id: String,
    mic_id: String,
    reference_id: String,
    broadcast_queue: Option<Queue>,
    monitor_queue: Option<Queue>,
    mic_queue: Option<Capture>,
    reference_queue: Option<Capture>,
}

impl Streams {
    fn configure(&mut self, value: Value, faults: Faults) -> Value {
        if value["force"].as_bool() == Some(true) {
            *self = Self::default();
        }
        let mut errors = Vec::new();
        for monitor in [false, true] {
            let key = if monitor { "monitor" } else { "broadcast" };
            let wanted = value[key].as_str().unwrap_or("");
            let (id, stream, queue) = if monitor {
                (
                    &mut self.monitor_id,
                    &mut self.monitor,
                    &mut self.monitor_queue,
                )
            } else {
                (
                    &mut self.broadcast_id,
                    &mut self.broadcast,
                    &mut self.broadcast_queue,
                )
            };
            if wanted == id && stream.is_some() {
                continue;
            }
            *stream = None;
            *queue = None;
            *id = wanted.to_owned();
            if wanted.is_empty() {
                continue;
            }
            let ring = Arc::new(Mutex::new(AudioQueue::new(RATE as u32)));
            match devices::output(
                wanted,
                ring.clone(),
                faults.clone(),
                if monitor { "Listening" } else { "Broadcast" },
            ) {
                Ok(opened) => {
                    *stream = Some(opened);
                    *queue = Some(ring);
                }
                Err(error) => errors.push(format!("{key}: {error}")),
            }
        }
        let mic = value["microphone"].as_str().unwrap_or("");
        if mic != self.mic_id || (self.microphone.is_none() && !mic.is_empty()) {
            self.microphone = None;
            self.mic_queue = None;
            self.mic_id = mic.to_owned();
            if !mic.is_empty() {
                match devices::microphone(mic, faults.clone()) {
                    Ok((stream, queue)) => {
                        self.microphone = Some(stream);
                        self.mic_queue = Some(queue);
                    }
                    Err(error) => errors.push(format!("Microphone: {error}")),
                }
            }
        }
        let reference = value["echoReference"].as_str().unwrap_or("");
        if reference != self.reference_id || (self.reference.is_none() && !reference.is_empty()) {
            self.reference = None;
            self.reference_queue = None;
            self.reference_id = reference.to_owned();
            if !reference.is_empty() {
                match devices::echo_reference(reference, faults) {
                    Ok((stream, queue)) => {
                        self.reference = Some(stream);
                        self.reference_queue = Some(queue);
                    }
                    Err(error) => errors.push(format!("Echo cancellation unavailable: {error}")),
                }
            }
        }
        if value["echoRequested"].as_bool() == Some(true) && reference.is_empty() {
            errors.push("Echo cancellation needs a listening device. Microphone noise cancellation remains available.".into());
        }
        json!({"broadcast": self.broadcast.is_some(), "monitor": self.monitor.is_some(), "echoReference": self.reference.is_some(),
            "microphone": self.microphone.is_some(), "message": errors.join("\n")})
    }
}

impl Streams {
    fn aligned_capture(
        &self,
        cursor: &mut Option<Duration>,
        mic: &mut [[f32; 2]; FRAMES],
        reference: &mut [[f32; 2]; FRAMES],
    ) -> bool {
        let (Some(mic_queue), Some(reference_queue)) = (&self.mic_queue, &self.reference_queue)
        else {
            return false;
        };
        let (Ok(mut microphone), Ok(mut render)) = (mic_queue.lock(), reference_queue.lock())
        else {
            return false;
        };
        crate::devices::CaptureQueue::align(&mut microphone, &mut render, cursor, mic, reference)
    }
}

pub(crate) fn run(
    commands: mpsc::Receiver<Command>,
    source: Source,
    levels: Arc<Mutex<Levels>>,
    faults: Faults,
    peaks: Arc<Mutex<[f32; 5]>>,
) {
    use windows::Win32::Media::{timeBeginPeriod, timeEndPeriod};
    struct Timer;
    impl Drop for Timer {
        fn drop(&mut self) {
            unsafe {
                timeEndPeriod(1);
            }
        }
    }
    unsafe {
        timeBeginPeriod(1);
    }
    let _timer = Timer;
    let _audio_task = crate::wasapi::AudioTask::enter();
    let mut streams = Streams::default();
    let mut mixer = Mixer::default();
    let mut speech = SpeechProcessor::default();
    let mut mic_active = false;
    let mut capture_cursor = None;
    let mut sound = [0.; FRAMES * 2];
    let mut mic = [[0.; 2]; FRAMES];
    let mut broadcast = mic;
    let mut monitor = mic;
    let mut reference = mic;
    let mut deadline = Instant::now();
    loop {
        while let Ok(command) = commands.try_recv() {
            match command {
                Command::Stop => return,
                Command::Configure(value, reply) => {
                    speech.reset();
                    capture_cursor = None;
                    let _ = reply.send(streams.configure(value, faults.clone()));
                    deadline = Instant::now();
                }
            }
        }
        sound.fill(0.);
        source(sound.as_mut_ptr(), sound.len() as u32);
        mic.fill([0.; 2]);
        if let Some(queue) = &streams.mic_queue {
            if let Ok(mut queue) = queue.lock() {
                for frame in &mut mic {
                    *frame = queue.audio.read(RATE as u32);
                }
            }
        }
        let current = *levels.lock().unwrap_or_else(|e| e.into_inner());
        reference.fill([0.; 2]);
        let echo_ready = current.mic_enabled
            && current.echo_cancellation
            && streams.reference.is_some()
            && streams.aligned_capture(&mut capture_cursor, &mut mic, &mut reference);
        if !echo_ready {
            capture_cursor = None;
        }
        let input_peak = mic
            .iter()
            .flatten()
            .fold(0f32, |peak, value| peak.max(value.abs()));
        let reference_peak = reference
            .iter()
            .flatten()
            .fold(0f32, |peak, value| peak.max(value.abs()));
        if current.mic_enabled {
            if let Err(error) =
                speech.process(&mut mic, &reference, current.noise_cancellation, echo_ready)
            {
                if let Ok(mut faults) = faults.lock() {
                    faults.push(format!("Voice processing: {error}"));
                }
            }
        } else if mic_active {
            speech.reset();
        }
        mic_active = current.mic_enabled;
        let peak = mixer.mix(&sound, &mic, current, &mut broadcast, &mut monitor);
        *peaks.lock().unwrap_or_else(|e| e.into_inner()) =
            [peak[0], peak[1], peak[2], reference_peak, input_peak];
        for (queue, data) in [
            (&streams.broadcast_queue, &broadcast),
            (&streams.monitor_queue, &monitor),
        ] {
            if let Some(queue) = queue {
                if let Ok(mut queue) = queue.lock() {
                    for frame in data {
                        queue.push(*frame);
                    }
                }
            }
        }
        deadline += Duration::from_millis(10);
        let now = Instant::now();
        if deadline > now {
            thread::sleep(deadline - now);
        } else if now.duration_since(deadline) > Duration::from_millis(30) {
            deadline = now;
        }
    }
}
