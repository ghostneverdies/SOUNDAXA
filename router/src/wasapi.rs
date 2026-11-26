use crate::{
    devices::{self, sample_time, Apartment, Capture, CaptureQueue, Faults, Queue},
    wave_format::WaveFormat,
};
use std::{
    sync::{
        atomic::{AtomicBool, Ordering},
        mpsc, Arc, Mutex,
    },
    thread,
    time::Duration,
};
use windows::{
    core::{w, Interface, Result},
    Win32::{
        Foundation::*,
        Media::Audio::*,
        System::{Com::CLSCTX_ALL, Threading::*},
    },
};

struct Event(HANDLE);
// Kernel events support concurrent waits/signals; Arc keeps the handle alive.
unsafe impl Send for Event {}
unsafe impl Sync for Event {}
impl Drop for Event {
    fn drop(&mut self) {
        unsafe {
            let _ = CloseHandle(self.0);
        }
    }
}
pub(crate) struct AudioTask(Option<HANDLE>);
impl AudioTask {
    pub(crate) fn enter() -> Self {
        let mut index = 0;
        Self(unsafe { AvSetMmThreadCharacteristicsW(w!("Audio"), &mut index).ok() })
    }
}
impl Drop for AudioTask {
    fn drop(&mut self) {
        if let Some(handle) = self.0 {
            unsafe {
                let _ = AvRevertMmThreadCharacteristics(handle);
            }
        }
    }
}

// COM clients and their services are created, used, stopped and released on
// one dedicated event-driven worker. No COM interface crosses thread boundaries.
pub struct Stream {
    event: Arc<Event>,
    stop: Arc<AtomicBool>,
    worker: Option<thread::JoinHandle<()>>,
}
impl Stream {
    pub fn open(
        id: &str,
        output: Option<Queue>,
        faults: Faults,
        path: &'static str,
        loopback: bool,
    ) -> std::result::Result<(Self, Option<Capture>), String> {
        let event = Arc::new(Event(
            unsafe { CreateEventW(None, false, false, None) }.map_err(|e| e.to_string())?,
        ));
        let stop = Arc::new(AtomicBool::new(false));
        let (ready, receive) = mpsc::sync_channel(1);
        let (signal, cancelled, id) = (event.clone(), stop.clone(), id.to_owned());
        let worker = thread::Builder::new()
            .name(format!("SoundDeck {path}"))
            .spawn(move || {
                let run = || -> Result<()> {
                    unsafe {
                        let _com = Apartment::enter()?;
                        let _task = AudioTask::enter();
                        let mut endpoint = Endpoint::open(&id, output, loopback, signal.0)?;
                        let capture = endpoint.capture.as_ref().map(|(_, q)| q.clone());
                        endpoint.client.Start()?;
                        let _ = ready.send(Ok(capture));
                        while !cancelled.load(Ordering::Acquire) {
                            let result = WaitForSingleObject(signal.0, 200);
                            if cancelled.load(Ordering::Acquire) {
                                break;
                            }
                            if result == WAIT_FAILED {
                                return Err(windows::core::Error::from_win32());
                            }
                            // Drain every packet even after a timeout (loopback can be idle).
                            endpoint.pump()?;
                        }
                        Ok(())
                    }
                };
                if let Err(error) = run() {
                    let text = format!("{path}: {error}");
                    let _ = ready.send(Err(text.clone()));
                    if !cancelled.load(Ordering::Acquire) {
                        if let Ok(mut faults) = faults.lock() {
                            if faults.len() < 8 {
                                faults.push(text);
                            }
                        }
                    }
                }
            })
            .map_err(|e| e.to_string())?;
        let stream = Self {
            event,
            stop,
            worker: Some(worker),
        };
        match receive.recv_timeout(Duration::from_secs(12)) {
            Ok(Ok(capture)) => Ok((stream, capture)),
            Ok(Err(error)) => Err(error),
            Err(error) => Err(format!("{path} did not start: {error}")),
        }
    }
}
impl Drop for Stream {
    fn drop(&mut self) {
        self.stop.store(true, Ordering::Release);
        unsafe {
            let _ = SetEvent(self.event.0);
        }
        if let Some(worker) = self.worker.take() {
            let _ = worker.join();
        }
    }
}

struct Endpoint {
    client: IAudioClient,
    render: Option<(IAudioRenderClient, Queue)>,
    capture: Option<(IAudioCaptureClient, Capture)>,
    format: WaveFormat,
    capacity: u32,
    loopback: bool,
}
impl Endpoint {
    unsafe fn open(id: &str, output: Option<Queue>, loopback: bool, event: HANDLE) -> Result<Self> {
        let device = devices::find(id, output.is_none() && !loopback)?;
        let mut client: IAudioClient = device.Activate(CLSCTX_ALL, None)?;
        let format = WaveFormat::mix(&client)?;
        let flags = AUDCLNT_STREAMFLAGS_EVENTCALLBACK
            | if loopback {
                AUDCLNT_STREAMFLAGS_LOOPBACK
            } else {
                0
            };
        // IAudioClient3 permits the endpoint's minimum supported engine period.
        // Older endpoints (and loopback) use the standard shared-mode path.
        let low_latency = if !loopback {
            client.cast::<IAudioClient3>().and_then(|client3| {
                let (mut default, mut fundamental, mut minimum, mut maximum) = (0, 0, 0, 0);
                client3.GetSharedModeEnginePeriod(
                    format.raw,
                    &mut default,
                    &mut fundamental,
                    &mut minimum,
                    &mut maximum,
                )?;
                let period = minimum.max(fundamental).max(1);
                client3.InitializeSharedAudioStream(flags, period, format.raw, None)
            })
        } else {
            Err(windows::core::Error::from_hresult(windows::core::HRESULT(
                0x80004001u32 as i32,
            )))
        };
        if low_latency.is_err() {
            // A failed Initialize can leave its client unusable; activate afresh.
            client = device.Activate(CLSCTX_ALL, None)?;
            client.Initialize(
                AUDCLNT_SHAREMODE_SHARED,
                flags,
                100_000,
                0,
                format.raw,
                None,
            )?;
        }
        client.SetEventHandle(event)?;
        let capacity = client.GetBufferSize()?;
        let (render, capture) = if let Some(queue) = output {
            let render: IAudioRenderClient = client.GetService()?;
            render.GetBuffer(capacity)?;
            render.ReleaseBuffer(capacity, AUDCLNT_BUFFERFLAGS_SILENT.0 as u32)?;
            (Some((render, queue)), None)
        } else {
            let queue = Arc::new(Mutex::new(CaptureQueue::new(format.rate)));
            (None, Some((client.GetService()?, queue)))
        };
        Ok(Self {
            client,
            render,
            capture,
            format,
            capacity,
            loopback,
        })
    }
    unsafe fn pump(&mut self) -> Result<()> {
        if let Some((render, queue)) = &self.render {
            let available = self
                .capacity
                .saturating_sub(self.client.GetCurrentPadding()?);
            if available == 0 {
                return Ok(());
            }
            let data = render.GetBuffer(available)?;
            if let Ok(mut queue) = queue.lock() {
                for i in 0..available as usize {
                    let stereo = queue.read(self.format.rate);
                    for c in 0..self.format.channels {
                        let sample = if self.format.channels == 1 {
                            (stereo[0] + stereo[1]) * 0.5
                        } else if c < 2 {
                            stereo[c]
                        } else {
                            0.
                        };
                        self.format
                            .write(data, i * self.format.channels + c, sample);
                    }
                }
                render.ReleaseBuffer(available, 0)?;
            } else {
                render.ReleaseBuffer(available, AUDCLNT_BUFFERFLAGS_SILENT.0 as u32)?;
            }
        }
        if let Some((capture, queue)) = &self.capture {
            while capture.GetNextPacketSize()? > 0 {
                let (mut data, mut frames, mut flags, mut timestamp) =
                    (std::ptr::null_mut(), 0, 0, 0);
                capture.GetBuffer(
                    &mut data,
                    &mut frames,
                    &mut flags,
                    None,
                    Some(&mut timestamp),
                )?;
                if let Ok(mut queue) = queue.lock() {
                    // Never invent timestamps for AEC. Invalid packets still
                    // reach the raw microphone FIFO but not the echo timeline.
                    let timed = flags & AUDCLNT_BUFFERFLAGS_TIMESTAMP_ERROR.0 as u32 == 0;
                    let start = Duration::from_nanos(timestamp.saturating_mul(100));
                    for i in 0..frames as usize {
                        let sample = |c| {
                            if flags & AUDCLNT_BUFFERFLAGS_SILENT.0 as u32 != 0 || data.is_null() {
                                0.
                            } else {
                                self.format.read(data, i * self.format.channels + c)
                            }
                        };
                        let left = if self.loopback {
                            (0..self.format.channels).map(sample).sum::<f32>()
                                / self.format.channels as f32
                        } else {
                            sample(0)
                        };
                        let right = if self.loopback || self.format.channels == 1 {
                            left
                        } else {
                            sample(1)
                        };
                        if timed {
                            queue.push(sample_time(start, i, self.format.rate), [left, right]);
                        } else {
                            queue.audio.push([left, right]);
                        }
                    }
                }
                capture.ReleaseBuffer(frames)?;
            }
        }
        Ok(())
    }
}
impl Drop for Endpoint {
    fn drop(&mut self) {
        unsafe {
            let _ = self.client.Stop();
        }
    }
}
