use std::{
    fs::OpenOptions,
    io::Write,
    sync::Mutex,
    time::{SystemTime, UNIX_EPOCH},
};

static LOCK: Mutex<()> = Mutex::new(());

pub fn log(tag: &str, msg: impl std::fmt::Display) {
    let Ok(_g) = LOCK.lock() else { return };
    let ts = SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .map(|d| d.as_millis())
        .unwrap_or(0);
    let path = std::env::temp_dir().join("SOUNDAXA-debug.log");
    if let Ok(mut f) = OpenOptions::new().create(true).append(true).open(path) {
        let _ = writeln!(f, "[RUST {ts}][{tag}] {msg}");
        let _ = f.flush();
    }
}

#[macro_export]
macro_rules! dlog {
    ($tag:expr, $($arg:tt)*) => {
        $crate::debug_log::log($tag, format_args!($($arg)*))
    };
}
