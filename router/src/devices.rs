use crate::mixer::{AudioQueue, Frame};
pub use crate::wasapi::Stream;
use serde_json::{json, Value};
use std::{
    collections::VecDeque,
    sync::{Arc, Mutex},
    time::Duration,
};
use windows::{
    core::{PCWSTR, PWSTR},
    Win32::{
        Devices::FunctionDiscovery::PKEY_Device_FriendlyName,
        Media::Audio::*,
        System::Com::StructuredStorage::{PropVariantClear, PropVariantToStringAlloc},
        System::Com::*,
    },
};
pub type Queue = Arc<Mutex<AudioQueue>>;
pub type Capture = Arc<Mutex<CaptureQueue>>;
pub type Faults = Arc<Mutex<Vec<String>>>;

// Balance COM initialization on the calling thread, including existing STA hosts.
pub struct Apartment(bool);
impl Apartment {
    pub fn enter() -> windows::core::Result<Self> {
        let hr = unsafe { CoInitializeEx(None, COINIT_MULTITHREADED) };
        if hr.0 == 0x80010106u32 as i32 {
            return Ok(Self(false));
        }
        hr.ok()?;
        Ok(Self(true))
    }
}
impl Drop for Apartment {
    fn drop(&mut self) {
        if self.0 {
            unsafe {
                CoUninitialize();
            }
        }
    }
}

unsafe fn enumerator() -> windows::core::Result<IMMDeviceEnumerator> {
    CoCreateInstance(&MMDeviceEnumerator, None, CLSCTX_ALL)
}
unsafe fn owned_text(text: PWSTR) -> String {
    let value = text.to_string().unwrap_or_default();
    CoTaskMemFree(Some(text.0.cast()));
    value
}
unsafe fn endpoint_id(device: &IMMDevice) -> windows::core::Result<String> {
    Ok(format!("wasapi:{}", owned_text(device.GetId()?)))
}
pub fn catalogue() -> Result<Value, String> {
    let _com = Apartment::enter().map_err(|e| e.to_string())?;
    unsafe { catalogue_inner().map_err(|e| e.to_string()) }
}
unsafe fn catalogue_inner() -> windows::core::Result<Value> {
    let enumerator = enumerator()?;
    let mut result = Vec::new();
    for (input, flow) in [(false, eRender), (true, eCapture)] {
        let default = enumerator
            .GetDefaultAudioEndpoint(flow, eConsole)
            .ok()
            .and_then(|d| endpoint_id(&d).ok());
        let devices = enumerator.EnumAudioEndpoints(flow, DEVICE_STATE_ACTIVE)?;
        for i in 0..devices.GetCount()? {
            let device = devices.Item(i)?;
            let id = endpoint_id(&device)?;
            let properties = device.OpenPropertyStore(STGM_READ)?;
            let mut value = properties.GetValue(&PKEY_Device_FriendlyName)?;
            let name = PropVariantToStringAlloc(&value)
                .map(|p| owned_text(p))
                .unwrap_or_else(|_| "Audio device".into());
            PropVariantClear(&mut value)?;
            result.push(json!({"id": id, "name": name, "driver": "", "input": input, "isDefault": Some(&id) == default.as_ref()}));
        }
    }
    Ok(json!(result))
}
pub unsafe fn find(id: &str, input: bool) -> windows::core::Result<IMMDevice> {
    let enumerator = enumerator()?;
    if id == "default" {
        return enumerator
            .GetDefaultAudioEndpoint(if input { eCapture } else { eRender }, eConsole);
    }
    let wide: Vec<u16> = id
        .strip_prefix("wasapi:")
        .unwrap_or(id)
        .encode_utf16()
        .chain(Some(0))
        .collect();
    enumerator.GetDevice(PCWSTR(wide.as_ptr()))
}
pub fn output(
    id: &str,
    queue: Queue,
    faults: Faults,
    path: &'static str,
) -> Result<Stream, String> {
    Stream::open(id, Some(queue), faults, path, false).map(|(stream, _)| stream)
}
pub fn microphone(id: &str, faults: Faults) -> Result<(Stream, Capture), String> {
    Stream::open(id, None, faults, "Microphone", false)
        .map(|(stream, queue)| (stream, queue.expect("capture queue")))
}
pub fn echo_reference(id: &str, faults: Faults) -> Result<(Stream, Capture), String> {
    Stream::open(id, None, faults, "Echo reference", true)
        .map(|(stream, queue)| (stream, queue.expect("capture queue")))
}

// Playback and microphone devices have different buffering and hardware clocks.
// Keep their original WASAPI capture timestamps for AEC instead of independently
// stretching the two signals to fit FIFO targets, which destroys correlation.
pub struct CaptureQueue {
    pub audio: AudioQueue,
    timeline: VecDeque<(Duration, Frame)>,
    capacity: usize,
}

impl CaptureQueue {
    pub fn new(rate: u32) -> Self {
        Self {
            audio: AudioQueue::new(rate),
            timeline: VecDeque::with_capacity(rate as usize / 2),
            capacity: rate as usize / 2,
        }
    }
    pub fn push(&mut self, at: Duration, frame: Frame) {
        self.audio.push(frame);
        if self.timeline.len() >= self.capacity {
            self.timeline.pop_front();
        }
        if self.timeline.back().is_some_and(|(last, _)| at <= *last) {
            return;
        }
        self.timeline.push_back((at, frame));
    }
    pub fn align(
        microphone: &mut Self,
        render: &mut Self,
        cursor: &mut Option<Duration>,
        mic: &mut [Frame; crate::mixer::FRAMES],
        reference: &mut [Frame; crate::mixer::FRAMES],
    ) -> bool {
        use crate::mixer::{FRAMES, RATE};
        let (Some(a), Some(b)) = (microphone.latest(), render.latest()) else {
            return false;
        };
        let latest = a.min(b);
        let stale = cursor.is_some_and(|at| {
            latest
                .checked_sub(at)
                .is_some_and(|delay| delay > Duration::from_millis(60))
        });
        if stale {
            *cursor = None;
        }
        let start = cursor.unwrap_or_else(|| {
            latest
                .checked_sub(Duration::from_millis(30))
                .unwrap_or(latest)
        });
        let mut input = [[0.; 2]; FRAMES];
        let mut echo = input;
        for i in 0..FRAMES {
            let at = sample_time(start, i, RATE as u32);
            let (Some(m), Some(r)) = (microphone.sample(at), render.sample(at)) else {
                *cursor = None;
                return false;
            };
            input[i] = m;
            echo[i] = r;
        }
        *mic = input;
        *reference = echo;
        *cursor = start.checked_add(Duration::from_millis(10));
        true
    }
    pub fn latest(&self) -> Option<Duration> {
        self.timeline.back().map(|(at, _)| *at)
    }
    pub fn sample(&mut self, at: Duration) -> Option<Frame> {
        while self.timeline.len() > 1 && self.timeline[1].0 <= at {
            self.timeline.pop_front();
        }
        let &(a, left) = self.timeline.front()?;
        if at < a {
            return None;
        }
        if at == a {
            return Some(left);
        }
        let &(b, right) = self.timeline.get(1)?;
        let span = b.checked_sub(a)?.as_secs_f64();
        // Missing packets must not be turned into a long invented waveform.
        if span <= 0. || span > 0.005 {
            return None;
        }
        let phase = (at.checked_sub(a)?.as_secs_f64() / span) as f32;
        Some([0, 1].map(|c| left[c] + (right[c] - left[c]) * phase))
    }
}

pub fn sample_time(start: Duration, frame: usize, rate: u32) -> Duration {
    start
        .checked_add(Duration::from_nanos(
            frame as u64 * 1_000_000_000 / rate as u64,
        ))
        .unwrap_or(start)
}
