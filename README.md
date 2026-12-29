# SOUNDAXA

<p align="center">
  <img src="ui/SOUNDAXA.svg" alt="SOUNDAXA animated logo" width="96" height="96" />
</p>

<p align="center">
  A Windows soundboard with VB-CABLE routing, Myinstants, and a YouTube tab.
</p>

<p align="center">
  <img alt="Platform" src="https://img.shields.io/badge/platform-Windows%20x64-0A7CFF?logo=windows&logoColor=white" />
  <img alt=".NET Framework" src="https://img.shields.io/badge/.NET%20Framework-4.8-512BD4?logo=dotnet&logoColor=white" />
  <img alt="UI" src="https://img.shields.io/badge/UI-WPF%20%2B%20WebView2-0F9D58" />
  <img alt="Audio" src="https://img.shields.io/badge/audio-NAudio%20%2B%20rust%20router%20engine-1F6FEB" />
  <a href="LICENSE"><img alt="License" src="https://img.shields.io/badge/license-MIT-2EA043" /></a>
  <a href=".github/workflows/release.yml"><img alt="Release workflow" src="https://img.shields.io/badge/workflow-release-8A2BE2?logo=githubactions&logoColor=white" /></a>
</p>

SOUNDAXA is a desktop soundboard for Windows built by GHO5T. It combines a local sound library, Myinstants browsing/import, a YouTube tab, and native audio routing so sounds and microphone audio can be sent through VB-CABLE for apps like Discord.

## Downloads

<p align="center">
  <a href="https://github.com/ghostneverdies/SOUNDAXA/releases/latest">
    <img alt="Click here to download Setup" src="https://img.shields.io/badge/Click%20here%20to%20download-Setup-2EA043?style=for-the-badge&logo=windows&logoColor=white" />
  </a>
  &nbsp;
  <a href="https://github.com/ghostneverdies/SOUNDAXA/releases/latest">
    <img alt="Click here to download Portable ZIP" src="https://img.shields.io/badge/Click%20here%20to%20download-Portable%20ZIP-0A7CFF?style=for-the-badge&logo=7zip&logoColor=white" />
  </a>
</p>

<p align="center">
  New to GitHub? Click a button above to open the latest release page, then download the <b>installer executable</b> or the <b>portable ZIP file</b>.
</p>

## Features

- **Local sound library** — import sounds, search, play/stop, per-sound volume, loop, hotkeys, and quick right-click sound settings.
- **Sound editor** - trim library sounds with a waveform timeline (split, delete selection, undo, then save).
- **Myinstants integration** — browse, search, preview, and save Myinstants sounds into the local library.
- **YouTube tab** — embedded WebView2 YouTube view with playback routed through the app's audio path.
- **Audio routing** — native `soundaxa_router.dll` handles broadcast output, listening output, microphone routing, and noise/echo processing options.
- **Soundboard controls** — global volume, per-board loop, overlap/restart behavior, and stop-all.
- **Level meters** — live Broadcast and Listening meters (0–200%) under the volume sliders.
- **Interface scale** — 50% to 200%, from **Settings** or with `Ctrl +`, `Ctrl -` and `Ctrl 0`. The choice is saved.
- **Windows accent border** — the active window uses your accent color (Windows 11).
- **System tray** — closing the window keeps the app in the tray, with quick actions: Open SOUNDAXA, Stop all sounds, Reconnect VB-CABLE, Restart SOUNDAXA, Exit.

## Audio Behavior

- Local soundboard and microphone routing follow the app's Broadcast/Listening/Hear-sounds controls.
- Audio played in the YouTube tab is routed through the app's output path to VB-CABLE. Its volume follows **Broadcast**, but it is not affected by **Listening** / **Hear sounds**.
- Use **Stop all** to stop local sounds and pause YouTube playback.

## Requirements

- Windows x64, Windows 10 build 19041 or newer
- [.NET Framework 4.8](https://dotnet.microsoft.com/download/dotnet-framework/net48)
- [Microsoft Edge WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/) (for the interface and the YouTube tab)
- [VB-CABLE](https://vb-audio.com/Cable/) (for virtual broadcast output)

## Usage (Discord / voice chat)

1. Install VB-CABLE and start SOUNDAXA.
2. In SOUNDAXA **Settings**, pick your normal microphone and output devices.
3. In Discord, go to **User Settings → Voice & Video**.
4. Set **Input Device** to **CABLE Output (VB-Audio Virtual Cable)**.
5. Keep **Output Device** as your normal headphones/speakers.

Discord will hear the SOUNDAXA mix sent to VB-CABLE (local sounds, YouTube audio, and your mic if it is turned on).

## Build

### Prerequisites

- .NET SDK (the project targets .NET Framework 4.8)
- Rust toolchain (`cargo`) for `router/`
- Visual Studio / Build Tools with .NET Framework 4.8 targeting support

### Build locally

```powershell
cargo build --release --locked --manifest-path router/Cargo.toml
dotnet build -c Release
```

### Publish a portable folder

```powershell
dotnet publish -c Release -o publish
```

The publish output includes `SOUNDAXA.exe`, `soundaxa_router.dll`, and required dependencies.

### Release

Set `AppVersion` in `installer/installer.iss`, push, then run the **Release** workflow from the Actions tab on the branch you want to release. It creates the `v<version>` tag, the installer and the portable ZIP.

## Data

User data is stored in `%LocalAppData%\SOUNDAXA`:

- library state and settings, including the interface scale
- imported audio files
- WebView2 profile
- Myinstants cache

## Troubleshooting

- **No sound in Discord:** right-click the tray icon and choose **Reconnect VB-CABLE**.
- **Delete the whole library:** **Settings → Danger zone → Delete all sounds**.
- **Debug log:** `%TEMP%\SOUNDAXA-debug.log` (audio routing / WebView capture diagnostics). Include relevant lines when reporting an issue.

## License

[MIT](LICENSE)

`router/SONORA-LICENSE` applies to Sonora components used by the native router.

## Disclaimer

GHO5T is not affiliated with My Instants or YouTube.

You are responsible for how you use this app. Streaming copyrighted music from YouTube to other people on Discord or any other platform may be illegal in your jurisdiction.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL GHO5T BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.