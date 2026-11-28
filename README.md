# SOUNDAXA

WPF soundboard for Windows (.NET Framework 4.8), by GHO5T.

GHO5T is not affiliated with My Instants or YouTube. Streaming copyrighted music from YouTube to other people on Discord or any other platform may be illegal. GHO5T is not responsible for any misuse of this app. This app is provided "as is", without warranty of any kind.

## Features

- Local sound library with search, volume, loop, and per-sound settings.
- Myinstants browsing, preview, and import into the local library.
- YouTube tab using embedded WebView2.
- Audio routing through the native `soundaxa_router.dll` (VB-CABLE broadcast, listening device, microphone, noise/echo processing).
- System tray icon: open, stop all sounds, exit. Closing or minimizing hides the app to the tray.

## Audio behavior

- Local soundboard and microphone routing follow the app's Broadcast/Listening/Hear-sounds controls.
- Audio played in the YouTube tab is routed through the app's audio output path to VB-CABLE. Its volume follows the **Broadcast** control, but it is not affected by **Listening** / **Hear sounds** controls. Use **Stop all** to stop YouTube playback.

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

## Disclaimer

GHO5T is not affiliated with My Instants or YouTube.

Streaming copyrighted music from YouTube to other people on Discord or any other platform may be illegal. You are responsible for how you use this app.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL GHO5T BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.

## License

[MIT](LICENSE). `router/SONORA-LICENSE` applies to Sonora components used by the native router.
