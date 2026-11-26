# SOUNDAXA

WPF soundboard for Windows (.NET Framework 4.8), by GHO5T.

## Features

- Local sound library with search, volume, loop, and per-sound settings.
- Myinstants browsing, preview, and import into the local library.
- YouTube tab using embedded WebView2.
- Audio routing through the native `soundaxa_router.dll` (VB-CABLE broadcast, listening device, microphone, noise/echo processing).
- System tray icon: open, stop all sounds, exit. Closing or minimizing hides the app to the tray.

## Requirements

- Windows x64
- .NET Framework 4.8
- [Microsoft Edge WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/) for the YouTube tab
- [VB-CABLE](https://vb-audio.com/Cable/) for broadcast output

## Build

Prerequisites:

- .NET SDK with .NET Framework 4.8 targeting/build support
- Rust toolchain (`cargo`) for `router/`

Build the native router and app:

```powershell
cargo build --release --locked --manifest-path router/Cargo.toml
dotnet build -c Release
```

Publish a portable folder:

```powershell
dotnet publish -c Release -o publish
```

The publish output includes `SOUNDAXA.exe`, `soundaxa_router.dll`, and required dependencies.

## Data

User data is stored in `%LocalAppData%\SOUNDAXA` (library state, imported audio, WebView2 profile, Myinstants cache).

## License

[MIT](LICENSE). `router/SONORA-LICENSE` applies to Sonora components used by the native router.
