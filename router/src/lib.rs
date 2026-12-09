mod debug_log;
mod devices;
mod engine;
mod mixer;
mod speech;
mod wasapi;
mod wave_format;
mod web_capture;

use devices::Faults;
use engine::run;
use mixer::Levels;
use serde_json::{json, Value};
use std::{
    ffi::{c_char, CStr, CString},
    panic::{catch_unwind, AssertUnwindSafe},
    ptr,
    sync::{mpsc, Arc, Mutex},
    thread,
    time::Duration,
};

type Source = extern "C" fn(*mut f32, u32);
enum Command {
    Configure(Value, mpsc::Sender<Value>),
    SetWebCapture(u32, mpsc::Sender<Value>),
    Stop,
}
pub struct Router {
    commands: mpsc::Sender<Command>,
    levels: Arc<Mutex<Levels>>,
    faults: Faults,
    peaks: Arc<Mutex<[f32; 5]>>,
    thread: Option<thread::JoinHandle<()>>,
}

fn string(value: impl ToString) -> *mut c_char {
    CString::new(value.to_string().replace('\0', ""))
        .unwrap()
        .into_raw()
}
fn guarded(action: impl FnOnce() -> Result<Value, String>) -> *mut c_char {
    match catch_unwind(AssertUnwindSafe(action)) {
        Ok(Ok(value)) => string(value),
        Ok(Err(error)) => string(json!({"error": error})),
        Err(_) => {
            string(json!({"error": "The native audio router encountered an internal error."}))
        }
    }
}

#[no_mangle]
pub extern "C" fn sd_devices() -> *mut c_char {
    guarded(devices::catalogue)
}

#[no_mangle]
pub unsafe extern "C" fn sd_free_string(value: *mut c_char) {
    if !value.is_null() {
        drop(CString::from_raw(value));
    }
}

#[no_mangle]
pub extern "C" fn sd_create(source: Option<Source>) -> *mut Router {
    catch_unwind(AssertUnwindSafe(|| {
        let source = source?;
        let (commands, receiver) = mpsc::channel();
        let levels = Arc::new(Mutex::new(Levels::default()));
        let faults = Arc::new(Mutex::new(Vec::new()));
        let peaks = Arc::new(Mutex::new([0.; 5]));
        let web_audio = Arc::new(Mutex::new(crate::mixer::AudioQueue::new(48_000)));
        let (l, f, p, w) = (
            levels.clone(),
            faults.clone(),
            peaks.clone(),
            web_audio.clone(),
        );
        let worker = thread::Builder::new()
            .name("SOUNDAXA mixer".into())
            .spawn(move || {
                if catch_unwind(AssertUnwindSafe(|| {
                    run(receiver, source, l, f.clone(), p, w)
                }))
                .is_err()
                {
                    if let Ok(mut faults) = f.lock() {
                        faults.push("The native audio mixer stopped unexpectedly.".into());
                    }
                }
            })
            .ok()?;
        Some(Box::into_raw(Box::new(Router {
            commands,
            levels,
            faults,
            peaks,
            thread: Some(worker),
        })))
    }))
    .ok()
    .flatten()
    .unwrap_or(ptr::null_mut())
}

#[no_mangle]
pub unsafe extern "C" fn sd_configure(
    router: *mut Router,
    configuration: *const c_char,
) -> *mut c_char {
    guarded(|| {
        let router = router.as_ref().ok_or("Audio router is not running.")?;
        if configuration.is_null() {
            return Err("Missing audio configuration.".into());
        }
        let value = serde_json::from_slice(CStr::from_ptr(configuration).to_bytes())
            .map_err(|e| e.to_string())?;
        let (send, receive) = mpsc::channel();
        router
            .commands
            .send(Command::Configure(value, send))
            .map_err(|e| e.to_string())?;
        receive
            .recv_timeout(Duration::from_secs(15))
            .map_err(|_| "Audio devices took too long to respond.".into())
    })
}

#[no_mangle]
pub unsafe extern "C" fn sd_levels(
    router: *mut Router,
    broadcast: f32,
    listening: f32,
    microphone: f32,
    flags: u32,
) {
    let _ = catch_unwind(AssertUnwindSafe(|| {
        if let Some(router) = router.as_ref() {
            let b = mixer::clean(broadcast).clamp(0., 2.);
            let l = mixer::clean(listening).clamp(0., 2.);
            let m = mixer::clean(microphone).clamp(0., 2.);
            if let Ok(mut levels) = router.levels.lock() {
                *levels = Levels {
                    broadcast: b,
                    listening: l,
                    microphone: m,
                    hear_sounds: flags & 1 != 0,
                    hear_mic: flags & 2 != 0,
                    mic_enabled: flags & 4 != 0,
                    noise_cancellation: flags & 8 != 0,
                    echo_cancellation: flags & 16 != 0,
                };
            }
            crate::dlog!("ffi", "sd_levels b={b} l={l} m={m} flags={flags}");
        }
    }));
}

#[no_mangle]
pub unsafe extern "C" fn sd_status(router: *mut Router) -> *mut c_char {
    guarded(|| {
        let router = router.as_ref().ok_or("Audio router is not running.")?;
        let faults: Vec<_> = router
            .faults
            .lock()
            .map_err(|e| e.to_string())?
            .drain(..)
            .collect();
        let peaks = std::mem::take(&mut *router.peaks.lock().map_err(|e| e.to_string())?);
        Ok(
            json!({"faults": faults, "peaks": &peaks[..3], "referencePeak": peaks[3], "microphoneInputPeak": peaks[4]}),
        )
    })
}

#[no_mangle]
pub unsafe extern "C" fn sd_set_web_capture(router: *mut Router, pid: u32) -> *mut c_char {
    guarded(|| {
        crate::dlog!(
            "ffi",
            "sd_set_web_capture pid={pid} router_null={}",
            router.is_null()
        );
        let router = router.as_ref().ok_or("Audio router is not running.")?;
        let (send, receive) = mpsc::channel();
        router
            .commands
            .send(Command::SetWebCapture(pid, send))
            .map_err(|e| e.to_string())?;
        let result = receive
            .recv_timeout(Duration::from_secs(15))
            .map_err(|_| "Web audio capture took too long to respond.".to_string());
        crate::dlog!(
            "ffi",
            "sd_set_web_capture result {:?}",
            result
                .as_ref()
                .map(|v| v.to_string())
                .map_err(|e| e.clone())
        );
        result
    })
}

#[no_mangle]
pub unsafe extern "C" fn sd_destroy(router: *mut Router) {
    let _ = catch_unwind(AssertUnwindSafe(|| {
        if router.is_null() {
            return;
        }
        let mut router = Box::from_raw(router);
        let _ = router.commands.send(Command::Stop);
        if let Some(worker) = router.thread.take() {
            let _ = worker.join();
        }
    }));
}
