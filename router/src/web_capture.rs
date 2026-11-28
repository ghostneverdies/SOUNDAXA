use crate::{
    devices::{self, sample_time, Apartment, Capture, CaptureQueue, Faults},
    wasapi::AudioTask,
    wave_format::WaveFormat,
};
use std::{
    sync::{
        atomic::{AtomicBool, AtomicU64, Ordering},
        mpsc, Arc, Mutex,
    },
    thread,
    time::{Duration, Instant},
};
use windows::{
    core::{implement, Interface, Ref, Result, HRESULT},
    Win32::{
        Foundation::*,
        Media::Audio::*,
        System::Com::{
            CoTaskMemAlloc, CoTaskMemFree,
            StructuredStorage::{PropVariantClear, PROPVARIANT},
            BLOB,
        },
        System::Threading::{CreateEventW, WaitForSingleObject},
        System::Variant::VT_BLOB,
    },
};

#[implement(IActivateAudioInterfaceCompletionHandler)]
struct CompletionHandler {
    tx: mpsc::SyncSender<Result<IAudioClient>>,
}

impl IActivateAudioInterfaceCompletionHandler_Impl for CompletionHandler_Impl {
    fn ActivateCompleted(
        &self,
        activateoperation: Ref<'_, IActivateAudioInterfaceAsyncOperation>,
    ) -> Result<()> {
        let result = (|| unsafe {
            let operation = activateoperation.ok()?;
            let mut hr = HRESULT(0);
            let mut unk: Option<windows::core::IUnknown> = None;
            operation.GetActivateResult(&mut hr, &mut unk)?;
            hr.ok()?;
            let unk = unk.ok_or_else(|| windows::core::Error::from_hresult(E_POINTER))?;
            unk.cast::<IAudioClient>()
        })();
        let _ = self.tx.send(result);
        Ok(())
    }
}

unsafe fn activate_process_loopback(pid: u32) -> std::result::Result<IAudioClient, String> {
    crate::dlog!("web_capture", "activate_process_loopback pid={pid}");
    let params = AUDIOCLIENT_ACTIVATION_PARAMS {
        ActivationType: AUDIOCLIENT_ACTIVATION_TYPE_PROCESS_LOOPBACK,
        Anonymous: AUDIOCLIENT_ACTIVATION_PARAMS_0 {
            ProcessLoopbackParams: AUDIOCLIENT_PROCESS_LOOPBACK_PARAMS {
                TargetProcessId: pid,
                ProcessLoopbackMode: PROCESS_LOOPBACK_MODE_INCLUDE_TARGET_PROCESS_TREE,
            },
        },
    };
    let size = std::mem::size_of::<AUDIOCLIENT_ACTIVATION_PARAMS>();
    let blob_data = CoTaskMemAlloc(size);
    if blob_data.is_null() {
        return Err("Failed to allocate activation params".into());
    }
    std::ptr::copy_nonoverlapping(&params as *const _ as *const u8, blob_data.cast(), size);

    let mut prop = PROPVARIANT::default();
    {
        let inner = &mut prop.Anonymous.Anonymous;
        (*inner).vt = VT_BLOB;
        (*inner).wReserved1 = 0;
        (*inner).wReserved2 = 0;
        (*inner).wReserved3 = 0;
        (*inner).Anonymous.blob = BLOB {
            cbSize: size as u32,
            pBlobData: blob_data.cast(),
        };
    }

    let (tx, rx) = mpsc::sync_channel(1);
    let handler: IActivateAudioInterfaceCompletionHandler = CompletionHandler { tx }.into();
    let activate_result = ActivateAudioInterfaceAsync(
        VIRTUAL_AUDIO_DEVICE_PROCESS_LOOPBACK,
        &IAudioClient::IID,
        Some(&prop),
        &handler,
    );
    crate::dlog!(
        "web_capture",
        "ActivateAudioInterfaceAsync returned {:?}",
        activate_result
            .as_ref()
            .map(|_| "ok")
            .map_err(|e| e.to_string())
    );

    let result = match activate_result {
        Ok(operation) => {
            let result = rx
                .recv_timeout(Duration::from_secs(10))
                .map_err(|e| format!("Process loopback activation timed out: {e}"))?
                .map_err(|e| e.to_string());
            crate::dlog!(
                "web_capture",
                "activation completion result {:?}",
                result.as_ref().map(|_| "ok").map_err(|e| e.clone())
            );
            drop(operation);
            result
        }
        Err(e) => {
            crate::dlog!("web_capture", "ActivateAudioInterfaceAsync failed {e}");
            Err(e.to_string())
        }
    };

    let _ = PropVariantClear(&mut prop);
    result
}

static WEB_CAPTURE_FRAMES: AtomicU64 = AtomicU64::new(0);

pub fn capture_frames() -> u64 {
    WEB_CAPTURE_FRAMES.load(Ordering::Relaxed)
}

pub fn start(pid: u32, faults: Faults) -> std::result::Result<(devices::Stream, Capture), String> {
    crate::dlog!("web_capture", "start requested pid={pid}");
    WEB_CAPTURE_FRAMES.store(0, Ordering::Relaxed);
    let event = Arc::new(crate::wasapi::Event(
        unsafe { CreateEventW(None, false, false, None) }.map_err(|e| e.to_string())?,
    ));
    let stop = Arc::new(AtomicBool::new(false));
    let (ready, receive) = mpsc::sync_channel(1);
    let (signal, cancelled) = (event.clone(), stop.clone());
    let worker = thread::Builder::new()
        .name("SOUNDAXA web capture".into())
        .spawn(move || {
            let run = || -> Result<()> {
                unsafe {
                    let _com = Apartment::enter()?;
                    let _task = AudioTask::enter();
                    let mut last_err: Option<windows::core::Error> = None;
                    let mut initialized: Option<(IAudioClient, WaveFormat)> = None;
                    let flag_attempts = [
                        AUDCLNT_STREAMFLAGS_EVENTCALLBACK | AUDCLNT_STREAMFLAGS_LOOPBACK,
                        AUDCLNT_STREAMFLAGS_EVENTCALLBACK,
                    ];
                    'outer: for &flags in &flag_attempts {
                        let client = match activate_process_loopback(pid) {
                            Ok(c) => c,
                            Err(e) => {
                                last_err = Some(windows::core::Error::new(
                                    E_FAIL,
                                    format!("activate: {e}"),
                                ));
                                break 'outer;
                            }
                        };
                        let mut candidates: Vec<WaveFormat> = Vec::new();
                        if let Ok(mix) = WaveFormat::mix(&client) {
                            candidates.push(mix);
                        }
                        if let Ok(def) = WaveFormat::default_48k() {
                            candidates.push(def);
                        }
                        // If process loopback requires a specific format, ask it.
                        {
                            let mut closest: *mut WAVEFORMATEX = std::ptr::null_mut();
                            let hr = client.IsFormatSupported(
                                AUDCLNT_SHAREMODE_SHARED,
                                candidates[0].raw,
                                Some(&mut closest),
                            );
                            if hr == S_OK {
                                // candidates[0] is supported, keep as-is
                            } else if hr == S_FALSE && !closest.is_null() {
                                if let Ok(f) = WaveFormat::from_raw(closest) {
                                    candidates.insert(0, f);
                                } else {
                                    CoTaskMemFree(Some(closest.cast()));
                                }
                            } else if !closest.is_null() {
                                CoTaskMemFree(Some(closest.cast()));
                            }
                        }
                        for cand in candidates {
                            crate::dlog!(
                                "web_capture",
                                "try init flags={:?} rate={} ch={} bits={} float={}",
                                flags,
                                cand.rate,
                                cand.channels,
                                cand.bytes * 8,
                                cand.floating
                            );
                            match client.Initialize(
                                AUDCLNT_SHAREMODE_SHARED,
                                flags,
                                100_000,
                                0,
                                cand.raw,
                                None,
                            ) {
                                Ok(()) => {
                                    crate::dlog!("web_capture", "init OK flags={:?}", flags);
                                    initialized = Some((client, cand));
                                    break 'outer;
                                }
                                Err(e) => {
                                    crate::dlog!(
                                        "web_capture",
                                        "init FAIL flags={:?} err={e}",
                                        flags
                                    );
                                    last_err = Some(windows::core::Error::new(
                                        e.code(),
                                        format!("initialize flags={:?}: {e}", flags),
                                    ));
                                }
                            }
                        }
                    }
                    let (client, format) = initialized.ok_or_else(|| {
                        let e = last_err.unwrap_or_else(|| {
                            windows::core::Error::new(E_FAIL, "web capture init failed")
                        });
                        crate::dlog!("web_capture", "init failed: {e}");
                        e
                    })?;
                    crate::dlog!(
                        "web_capture",
                        "initialized format rate={} ch={} bits={} float={} block={}",
                        format.rate,
                        format.channels,
                        format.bytes * 8,
                        format.floating,
                        format.channels * format.bytes
                    );
                    client.SetEventHandle(signal.0).map_err(|e| {
                        crate::dlog!("web_capture", "SetEventHandle failed: {e}");
                        windows::core::Error::new(e.code(), format!("set_event: {e}"))
                    })?;
                    let capture_client: IAudioCaptureClient = client.GetService().map_err(|e| {
                        crate::dlog!("web_capture", "GetService IAudioCaptureClient failed: {e}");
                        windows::core::Error::new(e.code(), format!("get_capture_service: {e}"))
                    })?;
                    let queue = Arc::new(Mutex::new(CaptureQueue::new(format.rate)));
                    client.Start().map_err(|e| {
                        crate::dlog!("web_capture", "Start failed: {e}");
                        e
                    })?;
                    crate::dlog!("web_capture", "capture started pid={pid}");
                    let _ = ready.send(Ok(queue.clone()));

                    let _start_time = Instant::now();
                    let mut last_log = Instant::now();
                    let mut last_frames = 0u64;
                    while !cancelled.load(Ordering::Acquire) {
                        let wait = WaitForSingleObject(signal.0, 200);
                        if cancelled.load(Ordering::Acquire) {
                            break;
                        }
                        if wait == WAIT_FAILED {
                            return Err(windows::core::Error::from_win32());
                        }
                        pump_capture(&capture_client, &queue, &format)?;
                        if last_log.elapsed() >= Duration::from_secs(1) {
                            let frames = WEB_CAPTURE_FRAMES.load(Ordering::Relaxed);
                            let delta = frames.saturating_sub(last_frames);
                            last_frames = frames;
                            last_log = Instant::now();
                            crate::dlog!(
                                "web_capture",
                                "tick pid={pid} total_frames={frames} delta_1s={delta} wait={:?}",
                                wait
                            );
                        }
                    }
                    crate::dlog!(
                        "web_capture",
                        "capture loop exiting pid={pid} total_frames={}",
                        WEB_CAPTURE_FRAMES.load(Ordering::Relaxed)
                    );
                    let _ = client.Stop();
                    Ok(())
                }
            };
            if let Err(error) = run() {
                let text = format!("Web capture: {error}");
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

    let stream = crate::wasapi::Stream {
        event,
        stop,
        worker: Some(worker),
    };
    match receive.recv_timeout(Duration::from_secs(12)) {
        Ok(Ok(queue)) => Ok((stream, queue)),
        Ok(Err(error)) => Err(error),
        Err(error) => Err(format!("Web capture did not start: {error}")),
    }
}

unsafe fn pump_capture(
    capture: &IAudioCaptureClient,
    queue: &Capture,
    format: &WaveFormat,
) -> Result<()> {
    while capture.GetNextPacketSize()? > 0 {
        let (mut data, mut frames, mut flags, mut timestamp) =
            (std::ptr::null_mut(), 0u32, 0u32, 0u64);
        capture.GetBuffer(
            &mut data,
            &mut frames,
            &mut flags,
            None,
            Some(&mut timestamp),
        )?;
        if let Ok(mut queue) = queue.lock() {
            let timed = flags & AUDCLNT_BUFFERFLAGS_TIMESTAMP_ERROR.0 as u32 == 0;
            let start = Duration::from_nanos(timestamp.saturating_mul(100));
            WEB_CAPTURE_FRAMES.fetch_add(frames as u64, Ordering::Relaxed);
            let silent_flag = flags & AUDCLNT_BUFFERFLAGS_SILENT.0 as u32 != 0;
            let mut peak = 0f32;
            for i in 0..frames as usize {
                let sample = |c: usize| {
                    if silent_flag || data.is_null() {
                        0.
                    } else {
                        format.read(data, i * format.channels + c)
                    }
                };
                let left =
                    (0..format.channels).map(sample).sum::<f32>() / format.channels.max(1) as f32;
                let right = left;
                peak = peak.max(left.abs());
                if timed {
                    queue.push(sample_time(start, i, format.rate), [left, right]);
                } else {
                    queue.audio.push([left, right]);
                }
            }
            static LAST_PEAK_LOG: std::sync::atomic::AtomicU64 =
                std::sync::atomic::AtomicU64::new(0);
            let now_ms = std::time::SystemTime::now()
                .duration_since(std::time::UNIX_EPOCH)
                .map(|d| d.as_millis() as u64)
                .unwrap_or(0);
            let last = LAST_PEAK_LOG.load(Ordering::Relaxed);
            if now_ms.saturating_sub(last) >= 1000 {
                LAST_PEAK_LOG.store(now_ms, Ordering::Relaxed);
                crate::dlog!("web_capture", "pump frames={frames} silent_flag={silent_flag} peak={peak:.5} timed={timed} flags={flags}");
            }
        }
        capture.ReleaseBuffer(frames)?;
    }
    Ok(())
}
