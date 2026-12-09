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

struct Streams {
    broadcast: Option<devices::Stream>,
    monitor: Option<devices::Stream>,
    microphone: Option<devices::Stream>,
    reference: Option<devices::Stream>,
    web: Option<devices::Stream>,
    broadcast_id: String,
    monitor_id: String,
    mic_id: String,
    reference_id: String,
    broadcast_queue: Option<Queue>,
    monitor_queue: Option<Queue>,
    mic_queue: Option<Capture>,
    reference_queue: Option<Capture>,
    web_queue: Option<Capture>,
    web_pid: u32,
}

impl Default for Streams {
    fn default() -> Self {
        Self {
            broadcast: None,
            monitor: None,
            microphone: None,
            reference: None,
            web: None,
            broadcast_id: String::new(),
            monitor_id: String::new(),
            mic_id: String::new(),
            reference_id: String::new(),
            broadcast_queue: None,
            monitor_queue: None,
            mic_queue: None,
            reference_queue: None,
            web_queue: None,
            web_pid: 0,
        }
    }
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
    web_audio: Arc<Mutex<AudioQueue>>,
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
    let mut pending_web: Option<(
        u32,
        mpsc::Receiver<std::result::Result<(devices::Stream, Capture), String>>,
        mpsc::Sender<Value>,
    )> = None;
    let mut deadline = Instant::now();
    loop {
        if let Some((pid, rx, reply)) = pending_web.take() {
            match rx.try_recv() {
                Ok(Ok((stream, queue))) => {
                    crate::dlog!("engine", "pending web capture ready pid={pid}");
                    streams.web_pid = pid;
                    streams.web = Some(stream);
                    streams.web_queue = Some(queue);
                    let _ = reply.send(json!({"ok": true, "pid": pid}));
                }
                Ok(Err(error)) => {
                    crate::dlog!("engine", "pending web capture error pid={pid} err={error}");
                    if streams.web_pid == pid {
                        streams.web_pid = 0;
                    }
                    let _ = reply.send(json!({"ok": false, "pid": pid, "error": error}));
                }
                Err(mpsc::TryRecvError::Empty) => {
                    pending_web = Some((pid, rx, reply));
                }
                Err(mpsc::TryRecvError::Disconnected) => {
                    crate::dlog!("engine", "pending web capture disconnected pid={pid}");
                    if streams.web_pid == pid {
                        streams.web_pid = 0;
                    }
                    let _ = reply.send(json!({"ok": false, "pid": pid, "error": "Web capture worker disconnected"}));
                }
            }
        }
        while let Ok(command) = commands.try_recv() {
            match command {
                Command::Stop => return,
                Command::Configure(value, reply) => {
                    speech.reset();
                    capture_cursor = None;
                    let _ = reply.send(streams.configure(value, faults.clone()));
                    deadline = Instant::now();
                }
                Command::SetWebCapture(pid, reply) => {
                    crate::dlog!(
                        "engine",
                        "SetWebCapture cmd pid={pid} current_web_pid={} has_web={}",
                        streams.web_pid,
                        streams.web.is_some()
                    );
                    if pid == 0 {
                        streams.web = None;
                        streams.web_queue = None;
                        streams.web_pid = 0;
                        pending_web = None;
                        let _ = reply.send(json!({"ok": true, "pid": 0}));
                    } else if pid == streams.web_pid && streams.web.is_some() {
                        let _ = reply.send(json!({"ok": true, "pid": pid}));
                    } else {
                        streams.web = None;
                        streams.web_queue = None;
                        streams.web_pid = pid;
                        let (tx, rx) = mpsc::sync_channel(1);
                        let faults = faults.clone();
                        thread::Builder::new()
                            .name("SOUNDAXA web capture start".into())
                            .spawn(move || {
                                let res = crate::web_capture::start(pid, faults);
                                crate::dlog!(
                                    "engine",
                                    "web_capture.start result ok={}",
                                    res.is_ok()
                                );
                                let _ = tx.send(res);
                            })
                            .ok();
                        pending_web = Some((pid, rx, reply));
                    }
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
        let mut web_buf = [[0f32; 2]; FRAMES];
        let mut has_web = false;
        if let Some(queue) = &streams.web_queue {
            if let Ok(mut web) = queue.lock() {
                has_web = true;
                for i in 0..FRAMES {
                    web_buf[i] = web.audio.read(RATE as u32);
                }
            }
        }
        if !has_web {
            if let Ok(mut web) = web_audio.lock() {
                for i in 0..FRAMES {
                    web_buf[i] = web.read(RATE as u32);
                }
            }
        }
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
        let mut peak = mixer.mix(&sound, &mic, current, &mut broadcast, &mut monitor);
        // YouTube audio plays locally on its own and is not routed to the listening output, but
        // it should still show up on the Listening meter. Meter only: no gain, no extra routing.
        for frame in web_buf.iter() {
            let level = crate::mixer::clean(frame[0])
                .abs()
                .max(crate::mixer::clean(frame[1]).abs());
            peak[1] = peak[1].max(level);
        }
        let web_gain = current.broadcast;
        if web_gain > 0. {
            for i in 0..FRAMES {
                let w0 = crate::mixer::clean(web_buf[i][0]) * web_gain;
                let w1 = crate::mixer::clean(web_buf[i][1]) * web_gain;
                if w0 == 0. && w1 == 0. {
                    continue;
                }
                let out0 = crate::mixer::clean(broadcast[i][0] + w0);
                let out1 = crate::mixer::clean(broadcast[i][1] + w1);
                broadcast[i][0] = out0.clamp(-1., 1.);
                broadcast[i][1] = out1.clamp(-1., 1.);
                peak[0] = peak[0].max(out0.abs()).max(out1.abs());
            }
        }
        {
            use std::sync::atomic::{AtomicU64, Ordering};
            static LAST_PEAK_LOG: AtomicU64 = AtomicU64::new(0);
            let now_ms = std::time::SystemTime::now()
                .duration_since(std::time::UNIX_EPOCH)
                .map(|d| d.as_millis() as u64)
                .unwrap_or(0);
            let last = LAST_PEAK_LOG.load(Ordering::Relaxed);
            if now_ms.saturating_sub(last) >= 1000 {
                LAST_PEAK_LOG.store(now_ms, Ordering::Relaxed);
                let web_frames = crate::web_capture::capture_frames();
                crate::dlog!(
                    "engine",
                    "mix peak_bcast={:.4} peak_monitor={:.4} web_frames={} bcast_level={} hear={}",
                    peak[0],
                    peak[1],
                    web_frames,
                    current.broadcast,
                    current.hear_sounds
                );
            }
        }
        {
            // Hold the loudest value until sd_status reads it, so short peaks are not missed.
            let mut held = peaks.lock().unwrap_or_else(|e| e.into_inner());
            let latest = [peak[0], peak[1], peak[2], reference_peak, input_peak];
            for (held, latest) in held.iter_mut().zip(latest) {
                *held = held.max(latest);
            }
        }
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
