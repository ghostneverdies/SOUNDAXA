using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace SOUNDAXA;

public partial class MainWindow : Window
{
    private const string PreviewId = "myinstants-preview";
    private const string CableDownload = "https://download.vb-audio.com/Download_CABLE/VBCABLE_Driver_Pack45.zip";
    private const string WebView2Download = "https://developer.microsoft.com/microsoft-edge/webview2/";

    private readonly LibraryAudio library = new();
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly DispatcherTimer timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(100) };
    private readonly DispatcherTimer saveTimer = new() { Interval = TimeSpan.FromMilliseconds(450) };

    private bool ready, closed, importing, allowClose;
    private bool appWebReady, appWebWarningOpen, routingInitialized;
    private DispatcherTimer? webViewRetry;

    private bool webReady, webInitAttempted, webInitializing, youtubePlaying, showingYouTube;
    private bool youTubeOccluded;
    private uint webCapturePid;
    private string? youTubeUserData;

    private AudioDevice[] audioDevices = Array.Empty<AudioDevice>();
    private bool routingBusy, routingNeedsReconnect, cableMissing, microphoneConnected, broadcastConnected, listeningConnected;
    private int meterTick;

    private bool loadingMyinstants, moreInstants, myinstantsSoundActive;
    private CancellationTokenSource? myinstantsPlayback, myinstantsSearch;
    private readonly CancellationTokenSource instantsLifetime = new();
    private readonly HashSet<string> addingInstants = new();
    private List<InstantSound> instantSounds = new();
    private int instantsPage = 1, instantsVersion, instantsSection;
    private string instantQuery = "", myinstantsSoundUrl = "", myinstantsSoundTitle = "";

    private readonly Dictionary<int, string> hotkeyIds = new();
    private bool globalHotkeysRegistered;
    private int nextHotkeyId = 0x5000;

    private Task<CoreWebView2Environment>? uiEnvironment;
    private DispatcherTimer? revealTimer;
    private bool warmingYouTube;

    private static async Task<CoreWebView2Environment> CreateUiEnvironmentAsync()
    {
        var profile = Path.Combine(LibraryAudio.DataDirectory, "WebView2", "UI");
        Directory.CreateDirectory(profile);
        // Keeps the page rendering while the window is still cloaked.
        var options = new CoreWebView2EnvironmentOptions("--disable-features=CalculateNativeWinOcclusion");
        return await CoreWebView2Environment.CreateAsync(null, profile, options);
    }

    public MainWindow()
    {
        uiEnvironment = CreateUiEnvironmentAsync();
        InitializeComponent();
        System.Windows.Shell.WindowChrome.SetWindowChrome(this, new System.Windows.Shell.WindowChrome
        {
            CaptionHeight = 0,
            GlassFrameThickness = new Thickness(-1),
            ResizeBorderThickness = new Thickness(6),
            UseAeroCaptionButtons = false
        });
        timer.Tick += (_, _) => SamplePlayback();
        saveTimer.Tick += (_, _) => { saveTimer.Stop(); Save(); };
        library.PlaybackError += message => Dispatcher.BeginInvoke(new Action(() => Toast(message, "error")));
        AudioRouter.Failed += RouterFailed;
        Activated += (_, _) => UnregisterGlobalHotkeys();
        Deactivated += (_, _) => { if (ready && !closed) RegisterGlobalHotkeys(); };
        Closing += (_, e) =>
        {
            if (allowClose) return;
            e.Cancel = true;
            ShowInTaskbar = true;
            WindowState = WindowState.Minimized;
            Hide();
            if (ready && !closed) RegisterGlobalHotkeys();
        };
        Closed += (_, _) => Shutdown();
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        if (ready) return;
        ApplyMaximized16By9();
        try
        {
            library.Load();
            ready = true;
            timer.Start();
            if (library.RecoveryNotice != null) Toast(library.RecoveryNotice);
            await StartAsync();
        }
        catch (Exception ex)
        {
            RevealWindow();
            MessageBox.Show(ex.Message, "SOUNDAXA could not start", MessageBoxButton.OK, MessageBoxImage.Error);
            allowClose = true;
            try { TrayIcon?.Dispose(); } catch { }
            Close();
        }
    }

    private async Task StartAsync()
    {
        if (!await EnsureAppWebAsync()) return;
        if (!routingInitialized)
        {
            routingInitialized = true;
            await InitializeRoutingAsync();
        }
        await WarmUpYouTubeAsync();
    }

    private async Task WarmUpYouTubeAsync()
    {
        await Task.Delay(1500);
        if (closed || webReady || webInitAttempted || showingYouTube) return;
        warmingYouTube = true;
        // The control has to be visible to initialize, so keep it outside the window.
        Canvas.SetLeft(YouTubeWeb, -10000);
        Canvas.SetTop(YouTubeWeb, 0);
        YouTubeWeb.Width = 1280;
        YouTubeWeb.Height = 720;
        try { await EnsureYouTubeAsync(); }
        finally
        {
            warmingYouTube = false;
            if (!closed) UpdateYouTubeVisibility();
        }
    }

    private void SetCloaked(bool cloaked)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        var value = cloaked ? 1 : 0;
        DwmSetWindowAttribute(hwnd, 13, ref value, sizeof(int));
    }

    private void RevealWindow()
    {
        if (revealTimer == null) return;
        revealTimer.Stop();
        revealTimer = null;
        SetCloaked(false);
        Activate();
    }

    private void ApplyMaximized16By9()
    {
        var work = SystemParameters.WorkArea;
        const double ratio = 16d / 9d;
        var width = work.Width;
        var height = width / ratio;
        if (height > work.Height)
        {
            height = work.Height;
            width = height * ratio;
        }
        Width = Math.Floor(width);
        Height = Math.Floor(height);
        Left = Math.Floor(work.Left + (work.Width - Width) / 2);
        Top = Math.Floor(work.Top + (work.Height - Height) / 2);
        WindowState = WindowState.Normal;
    }

    private void Shutdown()
    {
        closed = true;
        ready = false;
        timer.Stop();
        saveTimer.Stop();
        webViewRetry?.Stop();
        try { UnregisterGlobalHotkeys(); } catch { }
        try { instantsLifetime.Cancel(); } catch { }
        try { myinstantsSearch?.Cancel(); } catch { }
        try { myinstantsPlayback?.Cancel(); } catch { }
        try { library.Dispose(); } catch (Exception ex) { Debug.WriteLine(ex); }
        AudioRouter.Failed -= RouterFailed;
        AudioRouter.Shutdown();
        try { YouTubeWeb?.Dispose(); } catch { }
        try { AppWeb?.Dispose(); } catch { }
        try { CleanupWebViewUserData(); } catch { }
        try { TrayIcon?.Dispose(); } catch { }
    }


    private async Task<bool> EnsureAppWebAsync()
    {
        if (appWebReady) return true;
        if (AppWeb == null) return false;

        string? version = null;
        try { version = CoreWebView2Environment.GetAvailableBrowserVersionString(); } catch { version = null; }
        if (string.IsNullOrWhiteSpace(version))
        {
            await ShowWebView2WarningAsync();
            return false;
        }

        try
        {
            AppWeb.DefaultBackgroundColor = System.Drawing.Color.FromArgb(11, 13, 18);
            var env = await (uiEnvironment ??= CreateUiEnvironmentAsync());
            await AppWeb.EnsureCoreWebView2Async(env);

            var core = AppWeb.CoreWebView2;
            if (core == null) throw new InvalidOperationException("WebView2 failed to initialize.");

            core.Settings.IsZoomControlEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.IsSwipeNavigationEnabled = false;
            core.Settings.IsPinchZoomEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.AreHostObjectsAllowed = false;
            core.Settings.AreBrowserAcceleratorKeysEnabled = false;
            core.Settings.AreDevToolsEnabled = false;
            core.SetVirtualHostNameToFolderMapping("app.local", Path.Combine(AppContext.BaseDirectory, "ui"), CoreWebView2HostResourceAccessKind.Allow);
            Directory.CreateDirectory(LibraryAudio.AudioDirectory);
            core.SetVirtualHostNameToFolderMapping("media.local", LibraryAudio.AudioDirectory, CoreWebView2HostResourceAccessKind.Allow);
            core.NavigationStarting += (_, args) =>
            {
                if (!args.Uri.StartsWith("https://app.local/", StringComparison.OrdinalIgnoreCase) &&
                    !args.Uri.Equals("about:blank", StringComparison.OrdinalIgnoreCase)) args.Cancel = true;
            };
            core.NewWindowRequested += (_, args) => args.Handled = true;
            core.WebMessageReceived += OnAppMessage;
            core.Navigate("https://app.local/index.html");

            appWebReady = true;
            StopWebViewRetry();
            return true;
        }
        catch (WebView2RuntimeNotFoundException)
        {
            uiEnvironment = null;
            await ShowWebView2WarningAsync();
            return false;
        }
        catch (Exception ex)
        {
            uiEnvironment = null;
            Debug.WriteLine(ex);
            await ShowWebView2WarningAsync();
            return false;
        }
    }

    private async Task ShowWebView2WarningAsync()
    {
        if (closed || appWebWarningOpen) return;
        RevealWindow();
        appWebWarningOpen = true;
        HideYouTube();
        var appWebWasVisible = AppWeb?.Visibility == Visibility.Visible;
        if (AppWeb != null) AppWeb.Visibility = Visibility.Collapsed;
        try
        {
            var dialog = new ContentDialog()
            {
                Title = "WebView2 Runtime not detected",
                Content = "SOUNDAXA needs the Microsoft Edge WebView2 Runtime to display its interface. Install the runtime, then restart SOUNDAXA.",
                PrimaryButtonText = "Download",
                CloseButtonText = "Exit"
            };
            var result = await dialog.ShowAsync(RootGrid);
            if (result == ContentDialogResult.Primary)
            {
                OpenUrl(WebView2Download);
                StartWebViewRetry();
            }
            else
            {
                allowClose = true;
                try { TrayIcon?.Dispose(); } catch { }
                Close();
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
            Toast("WebView2 Runtime is required. Install it and restart SOUNDAXA.", "error");
        }
        finally
        {
            appWebWarningOpen = false;
            if (!closed && appWebWasVisible && AppWeb != null) AppWeb.Visibility = Visibility.Visible;
        }
    }

    private void StartWebViewRetry()
    {
        if (webViewRetry != null) return;
        webViewRetry = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        webViewRetry.Tick += async (_, _) =>
        {
            if (closed) { StopWebViewRetry(); return; }
            string? version = null;
            try { version = CoreWebView2Environment.GetAvailableBrowserVersionString(); } catch { }
            if (string.IsNullOrWhiteSpace(version)) return;
            StopWebViewRetry();
            await StartAsync();
        };
        webViewRetry.Start();
    }

    private void StopWebViewRetry()
    {
        webViewRetry?.Stop();
        webViewRetry = null;
    }

    private void OnAppMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        _ = HandleAppMessageAsync(e);
    }

    private async Task HandleAppMessageAsync(CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            var msg = JObject.Parse(e.WebMessageAsJson);
            var type = Text(msg, "type");
            switch (type)
            {
                case "ready":
                    ApplyInterfaceScale();
                    SendInitial();
                    Post(new { type = "warmup" });
                    break;

                case "painted":
                    RevealWindow();
                    break;

                case "add":
                    await AddSoundsAsync();
                    break;

                case "drop":
                    {
                        var paths = e.AdditionalObjects?.OfType<CoreWebView2File>().Select(f => f.Path).ToArray();
                        if (paths != null && paths.Length > 0) await ImportFiles(paths);
                        break;
                    }

                case "openFolder":
                    OpenAudioFolder();
                    break;

                case "reveal":
                    RevealSound(Text(msg, "id"));
                    break;

                case "remove":
                    DeleteSound(Text(msg, "id"));
                    break;

                case "toggle":
                    ToggleSound(Text(msg, "id"), Flag(msg, "restart"));
                    break;

                case "stop":
                    StopSound(Text(msg, "id"));
                    break;

                case "stopAll":
                    StopAllPlayback();
                    break;

                case "setVolume":
                    SetVolume(Number(msg, "value", library.State.Volume));
                    break;

                case "setLoopAll":
                    library.State.LoopAll = Flag(msg, "value");
                    QueueSave();
                    PushState();
                    break;

                case "setCompact":
                    library.State.Compact = Flag(msg, "value");
                    QueueSave();
                    PushState();
                    break;

                case "setMyinstantsCompact":
                    library.State.MyinstantsCompact = Flag(msg, "value");
                    QueueSave();
                    PushState();
                    break;

                case "settings.set":
                    if (msg["clickRestart"] != null) library.State.ClickRestart = Flag(msg, "clickRestart");
                    if (msg["allowOverlap"] != null) library.State.AllowOverlap = Flag(msg, "allowOverlap");
                    if (msg["interfaceScale"] != null)
                    {
                        library.State.InterfaceScale = Math.Min(200, Math.Max(50, (int)Number(msg, "interfaceScale", 100)));
                        ApplyInterfaceScale();
                    }
                    QueueSave();
                    PushState();
                    break;

                case "board.loop":
                    {
                        var board = library.Offline;
                        board.Loop = Flag(msg, "value");
                        QueueSave();
                        PushState();
                        SendLibrary();
                        break;
                    }

                case "board.delete":
                    {
                        var board = library.Offline;
                        StopAllPlayback();
                        foreach (var clip in board.Sounds.ToArray())
                        {
                            try { library.RemoveSound(clip.Id); } catch { }
                        }
                        board.Loop = false;
                        QueueSave();
                        PushState();
                        SendLibrary();
                        Toast("Soundboard cleared", "info");
                        break;
                    }

                case "sound.update":
                    UpdateSound(msg);
                    break;

                case "sound.edit":
                    EditSound(msg);
                    break;

                case "sound.preview":
                    PreviewSound(msg);
                    break;

                case "sound.loop":
                    {
                        var clip = library.Sound(Text(msg, "id"));
                        clip.Loop = Flag(msg, "value");
                        QueueSave();
                        SendLibrary();
                        break;
                    }

                case "myinstants.search":
                    instantQuery = Text(msg, "query").Trim();
                    instantsSection = (int)Number(msg, "section", instantsSection);
                    await FetchInstants(true);
                    break;

                case "myinstants.home":
                    instantQuery = "";
                    instantsSection = 0;
                    await FetchInstants(true);
                    break;

                case "myinstants.more":
                    await FetchInstants(false);
                    break;

                case "myinstants.refresh":
                    await FetchInstants(true);
                    break;

                case "myinstants.preview":
                    await TogglePreviewAsync(Text(msg, "url"), Text(msg, "name"));
                    break;

                case "myinstants.add":
                    await AddInstantAsync(Text(msg, "url"), Text(msg, "name"));
                    break;

                case "routing.refresh":
                    await RefreshDevicesAsync();
                    break;

                case "routing.set":
                    await SetRoutingTogglesAsync(msg);
                    break;

                case "routing.apply":
                    await ApplyRoutingAsync(msg);
                    break;

                case "window.drag":
                    BeginWindowDrag();
                    break;

                case "window.minimize":
                    WindowState = WindowState.Minimized;
                    break;

                case "window.maximize":
                    ToggleMaximize();
                    break;

                case "window.close":
                    Close();
                    break;

                case "youtube.show":
                    // The page reports CSS pixels; WPF needs them multiplied by the interface scale.
                    var zoom = AppWeb.ZoomFactor;
                    await ShowYouTubeAsync(Number(msg, "x", 0) * zoom, Number(msg, "y", 0) * zoom, Number(msg, "width", 1) * zoom, Number(msg, "height", 1) * zoom);
                    break;

                case "youtube.hide":
                    HideYouTube();
                    break;

                case "youtube.occlude":
                    youTubeOccluded = Flag(msg, "hidden");
                    UpdateYouTubeVisibility();
                    break;

                case "youtube.navigate":
                    NavigateYouTube(Text(msg, "text"));
                    break;

                case "youtube.back":
                    if (YouTubeWeb?.CoreWebView2?.CanGoBack == true) YouTubeWeb.CoreWebView2.GoBack();
                    break;

                case "youtube.home":
                    NavigateYouTube("https://www.youtube.com");
                    break;

                case "youtube.reload":
                    ReloadYouTube();
                    break;
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
            if (!closed) Toast(ex.Message, "error");
        }
    }

    private void ApplyInterfaceScale()
    {
        var percent = Math.Min(200, Math.Max(50, library.State.InterfaceScale));
        AppWeb.ZoomFactor = percent / 100d;
    }

    private void SendInitial()
    {
        PushState();
        SendLibrary();
        PushDevices();
        PushRoutingState();
        Post(new { type = "myinstants", reset = true, loading = false, items = InstantPayload(), status = instantSounds.Count > 0 ? instantSounds.Count + " sounds" : "", more = moreInstants });
        Post(new { type = "youtube.state", playing = youtubePlaying });
    }


    private void Post(object payload)
    {
        try
        {
            AppWeb?.CoreWebView2?.PostWebMessageAsJson(JsonConvert.SerializeObject(payload));
        }
        catch (Exception ex) { Debug.WriteLine(ex); }
    }

    private void Toast(string text, string kind = "info") => Post(new { type = "toast", kind, text });

    private void PushState()
    {
        if (!ready) return;
        var board = library.Offline;
        Post(new
        {
            type = "state",
            volume = Math.Min(2f, Math.Max(0f, library.State.Volume)),
            loopAll = library.State.LoopAll,
            compact = library.State.Compact,
            myinstantsCompact = library.State.MyinstantsCompact,
            clickRestart = library.State.ClickRestart,
            allowOverlap = library.State.AllowOverlap,
            interfaceScale = library.State.InterfaceScale,
            board = new { id = board.Id, name = board.Name, loop = board.Loop, count = board.Sounds.Count }
        });
    }

    private void SendLibrary()
    {
        if (!ready) return;
        var board = library.Offline;
        var sounds = board.Sounds.Select(clip => new
        {
            id = clip.Id,
            name = clip.Name,
            duration = clip.Duration,
            volume = clip.Volume,
            loop = clip.Loop,
            hotkey = clip.Hotkey
        }).ToArray();
        Post(new { type = "library", sounds, board = new { id = board.Id, name = board.Name, loop = board.Loop, count = board.Sounds.Count } });
        RefreshSavedInstants();
        RegisterGlobalHotkeys();
    }

    private void SamplePlayback()
    {
        if (!ready || closed) return;
        try
        {
            var positions = library.Playback();
            Post(new
            {
                type = "progress",
                items = positions.Select(p => new { id = p.Id, progress = p.Progress, duration = p.Duration, loop = p.Loop }).ToArray(),
                youtube = youtubePlaying
            });
            UpdateMyinstantsPlayback(positions);
            UpdateRoutingMeters();
        }
        catch (Exception ex) { Debug.WriteLine(ex); }
    }

    private void SetVolume(double value)
    {
        library.State.Volume = (float)Math.Max(0d, Math.Min(2d, value));
        AudioRouter.SetLevels(library.State.Volume, EffectiveRoutingSettings());
        QueueSave();
    }

    private void Save() { if (!ready) return; try { library.Save(); } catch (Exception ex) { Toast("Could not save: " + ex.Message, "error"); } }
    private void QueueSave() { saveTimer.Stop(); saveTimer.Start(); }


    private async Task AddSoundsAsync()
    {
        if (!ready || importing) return;
        var picker = new OpenFileDialog
        {
            Title = "Add sounds",
            Multiselect = true,
            CheckFileExists = true,
            Filter = "Audio files|*.wav;*.mp3;*.m4a;*.aac;*.wma;*.aiff;*.aif;*.flac|All files|*.*"
        };
        if (picker.ShowDialog(this) == true) await ImportFiles(picker.FileNames);
    }

    private async Task ImportFiles(string[] files)
    {
        if (!ready || importing) return;
        importing = true;
        Post(new { type = "importing", active = true, total = files.Length });
        var errors = new List<string>();
        try
        {
            var board = library.Offline;
            for (var i = 0; i < files.Length; i++)
            {
                if (closed) return;
                Post(new { type = "importing", active = true, index = i + 1, total = files.Length, name = Path.GetFileName(files[i]) });
                try { await library.Import(board, files[i]); }
                catch (Exception ex) { errors.Add(Path.GetFileName(files[i]) + ": " + ex.Message); }
                if (!closed) Save();
            }
        }
        catch (Exception ex) { errors.Add(ex.Message); }
        finally
        {
            importing = false;
            Post(new { type = "importing", active = false });
            if (!closed)
            {
                SendLibrary();
                if (files.Length > 0) Toast(files.Length == 1 ? "Added 1 sound" : $"Added {files.Length} sounds");
                if (errors.Count > 0) Toast(string.Join("\n", errors.Take(5)), "error");
            }
        }
    }

    private void OpenAudioFolder()
    {
        try
        {
            var folder = Path.Combine(LibraryAudio.DataDirectory, "Audio");
            Directory.CreateDirectory(folder);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
        }
        catch (Exception ex) { Toast("Could not open the folder: " + ex.Message, "error"); }
    }

    private void RevealSound(string id)
    {
        try
        {
            var clip = library.Sound(id);
            var path = Path.Combine(LibraryAudio.DataDirectory, "Audio", clip.File);
            if (File.Exists(path))
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
            else Toast("That file is missing.", "error");
        }
        catch (Exception ex) { Toast(ex.Message, "error"); }
    }

    private void ToggleSound(string id, bool restart)
    {
        if (!ready) return;
        try
        {
            var playing = library.Playback().Any(p => p.Id == id);
            if (playing && restart)
            {
                library.Stop(id);
                library.Toggle(id);
            }
            else library.Toggle(id);
            SamplePlayback();
        }
        catch (Exception ex) { Toast(ex.Message, "error"); }
    }

    private void StopSound(string id)
    {
        if (!ready) return;
        library.Stop(id);
        SamplePlayback();
    }

    private void UpdateSound(JObject msg)
    {
        try
        {
            var id = Text(msg, "id");
            var clip = library.Sound(id);
            var name = Text(msg, "name").Trim();
            if (name.Length == 0 || name.Length > 80) throw new InvalidOperationException("Use a name between 1 and 80 characters.");
            clip.Name = name;
            clip.Volume = (float)Math.Max(0d, Math.Min(2d, Number(msg, "volume", clip.Volume)));
            clip.Loop = Flag(msg, "loop", clip.Loop);
            var hotkey = LibraryAudio.NormalizeHotkey(Text(msg, "hotkey"));
            var duplicate = hotkey.Length > 0
                ? library.Offline.Sounds.FirstOrDefault(other => other.Id != clip.Id && string.Equals(other.Hotkey, hotkey, StringComparison.OrdinalIgnoreCase))
                : null;
            if (duplicate != null)
                throw new InvalidOperationException($"Hotkey already used by \"{duplicate.Name}\".");
            clip.Hotkey = hotkey;
            library.RefreshVolume();
            Save();
            SendLibrary();
            Toast("Saved \u201c" + clip.Name + "\u201d");
        }
        catch (Exception ex) { Toast(ex.Message, "error"); }
    }

    private void PreviewSound(JObject msg)
    {
        var id = Text(msg, "id");
        try
        {
            var clip = library.Sound(id);
            var src = Path.Combine(LibraryAudio.AudioDirectory, clip.File);
            if (!File.Exists(src)) throw new FileNotFoundException("This audio file is missing.");
            var dir = Path.Combine(LibraryAudio.AudioDirectory, ".preview");
            Directory.CreateDirectory(dir);
            var name = new string(id.Where(char.IsLetterOrDigit).ToArray());
            if (name.Length == 0) name = "sound";
            var dest = Path.Combine(dir, name + ".wav");
            using (var reader = new NAudio.Wave.AudioFileReader(src))
                NAudio.Wave.WaveFileWriter.CreateWaveFile16(dest, reader);
            Post(new { type = "sound.preview", id, ok = true, file = ".preview/" + name + ".wav" });
        }
        catch (Exception ex)
        {
            Post(new { type = "sound.preview", id, ok = false, error = ex.Message });
        }
    }

    private void EditSound(JObject msg)
    {
        if (!ready) return;
        try
        {
            var id = Text(msg, "id");
            var clip = library.Sound(id);

            var src = Path.Combine(LibraryAudio.AudioDirectory, clip.File);
            if (!File.Exists(src)) throw new FileNotFoundException("This audio file is missing. Remove this sound and import it again.");

            library.Stop(id);
            string destName = clip.File;
            string destPath = src;
            double newDuration = 0;

            using (var reader = new NAudio.Wave.AudioFileReader(src))
            {
                var total = reader.TotalTime.TotalSeconds;

                var ranges = new List<(double From, double To)>();
                if (msg["segments"] is JArray segs)
                {
                    foreach (var item in segs)
                    {
                        if (item is not JArray pair || pair.Count < 2) continue;
                        var a = Math.Max(0d, Math.Min(total, (double)pair[0]));
                        var b = Math.Max(0d, Math.Min(total, (double)pair[1]));
                        if (b - a < 0.01) continue;
                        if (ranges.Count > 0 && Math.Abs(ranges[ranges.Count - 1].To - a) < 0.001) ranges[ranges.Count - 1] = (ranges[ranges.Count - 1].From, b);
                        else ranges.Add((a, b));
                    }
                }
                else
                {
                    var mode = Text(msg, "mode").Trim().ToLowerInvariant();
                    var start = Math.Max(0d, Math.Min(total, Number(msg, "start", 0)));
                    var end = Math.Max(start, Math.Min(total, Number(msg, "end", 0)));
                    if (mode == "remove")
                    {
                        if (start > 0.01) ranges.Add((0, start));
                        if (end < total - 0.01) ranges.Add((end, total));
                    }
                    else if (end - start >= 0.01) ranges.Add((start, end));
                }
                if (ranges.Count == 0) throw new InvalidOperationException("Nothing is left to save.");

                var outDir = LibraryAudio.AudioDirectory;
                Directory.CreateDirectory(outDir);
                var baseName = Path.GetFileNameWithoutExtension(string.IsNullOrWhiteSpace(clip.Name) ? "sound" : clip.Name);
                foreach (var c in Path.GetInvalidFileNameChars()) baseName = baseName.Replace(c, '_');
                baseName = baseName.Trim();
                if (baseName.Length == 0) baseName = "sound";
                if (baseName.Length > 60) baseName = baseName.Substring(0, 60).Trim();
                destName = baseName + "-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".wav";
                destPath = Path.Combine(outDir, destName);

                void WriteRange(NAudio.Wave.WaveFileWriter writer, double from, double to)
                {
                    if (to <= from) return;
                    reader.CurrentTime = TimeSpan.FromSeconds(from);
                    var remaining = to - from;
                    var buffer = new float[reader.WaveFormat.SampleRate * reader.WaveFormat.Channels];
                    while (remaining > 0.0001)
                    {
                        var wanted = (int)Math.Min(buffer.Length, Math.Ceiling(remaining * reader.WaveFormat.SampleRate) * reader.WaveFormat.Channels);
                        if (wanted <= 0) break;
                        int read = reader.Read(buffer, 0, wanted);
                        if (read <= 0) break;
                        writer.WriteSamples(buffer, 0, read);
                        remaining -= (double)read / reader.WaveFormat.SampleRate / reader.WaveFormat.Channels;
                    }
                }

                using (var writer = new NAudio.Wave.WaveFileWriter(destPath, reader.WaveFormat))
                {
                    foreach (var r in ranges) WriteRange(writer, r.From, r.To);
                    newDuration = writer.TotalTime.TotalSeconds;
                }

                if (newDuration < 0.05)
                {
                    try { File.Delete(destPath); } catch { }
                    throw new InvalidOperationException("The result would be empty.");
                }
            }

            var oldFile = clip.File;
            clip.File = destName;
            clip.Duration = newDuration;
            var oldStillUsed = library.State.Boards.Any(b => b.Sounds.Any(c => c != clip && string.Equals(c.File, oldFile, StringComparison.OrdinalIgnoreCase)));
            if (!oldStillUsed && !string.Equals(oldFile, destName, StringComparison.OrdinalIgnoreCase))
            {
                try { File.Delete(src); } catch { }
            }

            Save();
            SendLibrary();
            Toast("Saved edited sound.");
        }
        catch (Exception ex) { Toast(ex.Message, "error"); }
    }

    private void DeleteSound(string id)
    {
        try
        {
            library.RemoveSound(id);
            Save();
            SendLibrary();
            Toast("Moved to the removed list");
        }
        catch (Exception ex) { Toast(ex.Message, "error"); }
    }

    private void StopAllPlayback()
    {
        var hadPreview = myinstantsPlayback != null || myinstantsSoundActive || myinstantsSoundUrl.Length > 0;
        myinstantsPlayback?.Cancel();
        try
        {
            library.Stop(PreviewId);
            library.StopAll();
        }
        catch (Exception ex) { Toast(ex.Message, "error"); }
        if (hadPreview)
        {
            myinstantsSoundUrl = "";
            myinstantsSoundActive = false;
            Post(new { type = "myinstants.preview", url = "", playing = false, loading = false });
        }
        _ = StopYouTubePlaybackAsync();
        SamplePlayback();
    }


    private object[] InstantPayload() => instantSounds.Select(sound => new
    {
        name = sound.Name,
        url = sound.AudioUrl,
        color = ColorOf(sound.Accent),
        saved = sound.IsSaved,
        saving = sound.IsSaving,
        playing = myinstantsSoundActive && sound.AudioUrl == myinstantsSoundUrl
    }).ToArray();

    private static string ColorOf(Brush brush) => brush is SolidColorBrush solid
        ? $"#{solid.Color.R:X2}{solid.Color.G:X2}{solid.Color.B:X2}"
        : "#8B7BFF";

    private async Task FetchInstants(bool reset)
    {
        if (closed || !ready || (!reset && (loadingMyinstants || !moreInstants))) return;
        if (reset)
        {
            myinstantsSearch?.Cancel();
            instantsVersion++;
            instantsPage = 1;
            instantSounds = new List<InstantSound>();
            Post(new { type = "myinstants", reset = true, loading = true, items = Array.Empty<object>(), status = "Finding sounds\u2026", more = false });
        }
        var version = instantsVersion;
        var source = myinstantsSearch = CancellationTokenSource.CreateLinkedTokenSource(instantsLifetime.Token);
        loadingMyinstants = true;
        if (!reset) Post(new { type = "myinstants", loading = true, loadingMore = true });
        try
        {
            var section = instantsSection;
            var query = instantQuery;
            var number = instantsPage;
            var token = source.Token;
            var request = Task.Run(() => MyinstantsCatalog.Browse(query, section, number, token), token);
            if (await Task.WhenAny(request, Task.Delay(25000, token)) != request)
            {
                source.Cancel();
                throw new TimeoutException("Myinstants is taking too long to respond. Check your connection and retry.");
            }
            var page = await request;
            if (closed || version != instantsVersion) return;

            var ids = new HashSet<string>(instantSounds.Select(s => s.AudioUrl));
            var fresh = new List<InstantSound>(page.Length);
            foreach (var sound in page)
            {
                if (!ids.Add(sound.AudioUrl)) continue;
                sound.IsSaved = library.Index.Contains(sound.AudioUrl, sound.Name);
                sound.IsSaving = addingInstants.Contains(sound.AudioUrl);
                fresh.Add(sound);
            }
            if (fresh.Count > 0) instantSounds = instantSounds.Concat(fresh).ToList();
            instantsPage++;
            moreInstants = fresh.Count > 0 && page.Length >= 20;
            Post(new
            {
                type = "myinstants",
                reset = false,
                loading = false,
                items = fresh.Select(sound => new
                {
                    name = sound.Name,
                    url = sound.AudioUrl,
                    color = ColorOf(sound.Accent),
                    saved = sound.IsSaved,
                    saving = sound.IsSaving,
                    playing = false
                }).ToArray(),
                total = instantSounds.Count,
                status = instantSounds.Count == 0 ? "No matching sounds" : instantSounds.Count + " sound" + (instantSounds.Count == 1 ? "" : "s"),
                more = moreInstants
            });
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!closed && version == instantsVersion)
            {
                moreInstants = false;
                Post(new { type = "myinstants", reset = false, loading = false, error = ex.Message, status = "Couldn\u2019t load sounds", more = false });
            }
        }
        finally
        {
            if (ReferenceEquals(myinstantsSearch, source)) myinstantsSearch = null;
            if (!closed && version == instantsVersion)
            {
                loadingMyinstants = false;
                Post(new { type = "myinstants", loading = false });
            }
            source.Dispose();
        }
    }

    private async Task TogglePreviewAsync(string url, string name)
    {
        if (!ready || !MyinstantsCatalog.IsMyinstants(url)) return;
        var waiting = myinstantsPlayback != null;
        myinstantsPlayback?.Cancel();
        if (myinstantsSoundUrl == url && (myinstantsSoundActive || waiting))
        {
            library.Stop(PreviewId);
            myinstantsSoundUrl = "";
            myinstantsSoundActive = false;
            Post(new { type = "myinstants.preview", url = "", playing = false });
            Toast("Stopped " + myinstantsSoundTitle, "info");
            SamplePlayback();
            return;
        }
        library.Stop(PreviewId);
        myinstantsSoundUrl = url;
        myinstantsSoundTitle = name.Length > 0 ? name : "Myinstants sound";
        var source = myinstantsPlayback = CancellationTokenSource.CreateLinkedTokenSource(instantsLifetime.Token);
        Post(new { type = "myinstants.preview", url, playing = false, loading = true, title = myinstantsSoundTitle });
        try
        {
            var token = source.Token;
            var path = await Task.Run(() => MyinstantsCatalog.Download(url, token), token);
            source.Token.ThrowIfCancellationRequested();
            if (closed) return;
            library.Index.Recognize(url, path);
            RefreshSavedInstants();
            library.Preview(path);
            myinstantsSoundActive = true;
            Post(new { type = "myinstants.preview", url, playing = true, loading = false, title = myinstantsSoundTitle });
            SamplePlayback();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!closed && ReferenceEquals(myinstantsPlayback, source))
            {
                myinstantsSoundUrl = "";
                Toast("Could not play sound: " + ex.Message, "error");
                Post(new { type = "myinstants.preview", url = "", playing = false, loading = false });
            }
        }
        finally
        {
            if (ReferenceEquals(myinstantsPlayback, source)) myinstantsPlayback = null;
            source.Dispose();
        }
    }

    private async Task AddInstantAsync(string url, string name)
    {
        if (!ready || !MyinstantsCatalog.IsMyinstants(url) || !addingInstants.Add(url)) return;
        var sound = instantSounds.FirstOrDefault(s => s.AudioUrl == url);
        if (sound != null) sound.IsSaving = true;
        Post(new { type = "myinstants.update", url, saving = true, saved = false });
        try
        {
            var token = instantsLifetime.Token;
            var path = await Task.Run(() => MyinstantsCatalog.Download(url, token), token);
            if (closed) return;
            if (!library.Index.Recognize(url, path))
            {
                await library.Import(library.Offline, path, name.Length > 0 ? name : null, url);
                if (closed) return;
                library.Save();
            }
            SendLibrary();
            Post(new { type = "myinstants.update", url, saving = false, saved = true });
            Toast("Saved \u201c" + (name.Length > 0 ? name : "sound") + "\u201d offline");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!closed) Toast("Could not save sound: " + ex.Message, "error");
            Post(new { type = "myinstants.update", url, saving = false, saved = false });
        }
        finally
        {
            addingInstants.Remove(url);
            if (sound != null) sound.IsSaving = false;
        }
    }

    private void RefreshSavedInstants()
    {
        foreach (var sound in instantSounds)
        {
            var saved = library.Index.Contains(sound.AudioUrl, sound.Name);
            var saving = addingInstants.Contains(sound.AudioUrl);
            if (sound.IsSaved == saved && sound.IsSaving == saving) continue;
            sound.IsSaved = saved;
            sound.IsSaving = saving;
            Post(new { type = "myinstants.update", url = sound.AudioUrl, saved, saving });
        }
    }

    private void UpdateMyinstantsPlayback(PlaybackPosition[] positions)
    {
        var playing = positions.Any(p => p.Id == PreviewId);
        if (playing == myinstantsSoundActive) return;
        myinstantsSoundActive = playing;
        if (!playing && myinstantsPlayback == null && myinstantsSoundUrl.Length > 0)
        {
            Post(new { type = "myinstants.preview", url = myinstantsSoundUrl, playing = false, title = myinstantsSoundTitle });
        }
        Post(new { type = "myinstants.playback", url = myinstantsSoundUrl, playing });
    }


    private static float ValidGain(float gain, float fallback) =>
        float.IsNaN(gain) || float.IsInfinity(gain) ? fallback : LibraryAudio.Clamp(gain, 0, 2);

    private bool HasInputDevice(string id, AudioDevice[]? devices = null)
    {
        var list = devices ?? audioDevices;
        return id.Length > 0 && list.Any(d => d.Input && !d.IsCable && d.Id == id);
    }

    private void SyncMicrophoneConnection(RoutingSettings settings, AudioDevice[]? devices = null)
    {
        microphoneConnected = HasInputDevice(settings.MicrophoneDevice, devices);
    }

    private bool MicAvailable => ready && library.State.Audio.MicrophoneDevice.Length > 0 && microphoneConnected;
    private bool EffectiveMicEnabled => MicAvailable && library.State.Audio.MicrophoneEnabled;
    private bool EffectiveHearMic => EffectiveMicEnabled && library.State.Audio.HearMicrophone;

    private void SelectInitialDevices(RoutingSettings settings)
    {
        var hasCable = audioDevices.Any(d => !d.Input && d.IsCable);
        cableMissing = !hasCable;
        if (string.IsNullOrEmpty(settings.BroadcastDevice)) settings.BroadcastDevice = audioDevices.FirstOrDefault(d => !d.Input && d.IsCable)?.Id ?? "";
        if (string.IsNullOrEmpty(settings.ListeningDevice) || !audioDevices.Any(d => !d.Input && !d.IsCable && d.Id == settings.ListeningDevice))
            settings.ListeningDevice = audioDevices.FirstOrDefault(d => !d.Input && !d.IsCable && d.IsDefault)?.Id ?? audioDevices.FirstOrDefault(d => !d.Input && !d.IsCable)?.Id ?? settings.ListeningDevice;
        SyncMicrophoneConnection(settings);
        if (settings.MicrophoneDevice.Length == 0)
        {
            settings.MicrophoneEnabled = false;
            settings.HearMicrophone = false;
        }
    }

    private RoutingSettings EffectiveRoutingSettings()
    {
        var s = library.State.Audio;
        return new RoutingSettings
        {
            BroadcastDevice = s.BroadcastDevice,
            ListeningDevice = s.ListeningDevice,
            MicrophoneDevice = MicAvailable ? s.MicrophoneDevice : "",
            ListeningVolume = s.ListeningVolume,
            MicrophoneVolume = s.MicrophoneVolume,
            MicrophoneEnabled = EffectiveMicEnabled,
            HearSounds = s.HearSounds,
            HearMicrophone = EffectiveHearMic,
            NoiseCancellation = s.NoiseCancellation,
            EchoCancellation = s.EchoCancellation
        };
    }

    private async Task InitializeRoutingAsync()
    {
        library.State.Audio ??= new RoutingSettings();
        var settings = library.State.Audio;
        settings.ListeningVolume = ValidGain(settings.ListeningVolume, 1f);
        settings.MicrophoneVolume = ValidGain(settings.MicrophoneVolume, 1);
        routingBusy = true;
        PushRoutingState();
        try
        {
            audioDevices = await Task.Run(AudioRouter.Devices);
            if (closed) return;
            SelectInitialDevices(settings);
            var effective = EffectiveRoutingSettings();
            var result = await Task.Run(() => AudioRouter.Configure(effective));
            if (closed) return;
            ApplyRoutingResult(result);
            AudioRouter.SetLevels(library.State.Volume, effective);
            QueueSave();
            PushDevices();
            PushRoutingState();
            if (!audioDevices.Any(d => !d.Input && d.IsCable)) await ShowCableWarningAsync();
        }
        catch (Exception ex)
        {
            if (!closed) Toast("Audio routing: " + ex.Message, "error");
        }
        finally
        {
            routingBusy = false;
            if (!closed) { PushDevices(); PushRoutingState(); }
        }
    }

    private async Task ShowCableWarningAsync()
    {
        cableMissing = true;
        PushRoutingState();
        HideYouTube();
        var appWebWasVisible = AppWeb?.Visibility == Visibility.Visible;
        if (AppWeb != null) AppWeb.Visibility = Visibility.Collapsed;
        try
        {
            var dialog = new ContentDialog()
            {
                Title = "VB-CABLE not detected",
                Content = "SOUNDAXA needs VB-CABLE to route audio. Install VB-CABLE, then restart the app.",
                PrimaryButtonText = "Download",
                CloseButtonText = "Exit"
            };
            var result = await dialog.ShowAsync(RootGrid);
            if (result == ContentDialogResult.Primary) OpenUrl(CableDownload);
            else
            {
                allowClose = true;
                try { TrayIcon?.Dispose(); } catch { }
                Close();
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
            Toast("VB-CABLE not detected. Install VB-CABLE and restart SOUNDAXA.", "error");
        }
        finally
        {
            if (!closed && appWebWasVisible && AppWeb != null) AppWeb.Visibility = Visibility.Visible;
        }
    }

    private void OpenUrl(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) { Toast("Could not open the link: " + ex.Message, "error"); }
    }

    private void ApplyRoutingResult(JObject result)
    {
        broadcastConnected = (bool?)result["broadcast"] == true;
        listeningConnected = (bool?)result["monitor"] == true;
        var settings = library.State.Audio;
        var micPresent = HasInputDevice(settings.MicrophoneDevice);
        var micEnabled = micPresent && settings.MicrophoneEnabled;
        var micOk = (bool?)result["microphone"] == true;
        microphoneConnected = micPresent;

        var message = (string?)result["message"];
        if (micEnabled && !micOk && string.IsNullOrEmpty(message)) message = "Microphone could not be opened.";
        routingNeedsReconnect = !string.IsNullOrEmpty(message);
        if (!string.IsNullOrEmpty(message)) Toast(message!, "error");
    }

    private string RoutingStatusText()
    {
        var settings = library.State.Audio;
        if (cableMissing) return "VB-CABLE not connected";
        if (settings.MicrophoneDevice.Length > 0 && !microphoneConnected) return "Microphone disconnected";
        if (routingBusy) return "Connecting audio\u2026";
        if (broadcastConnected) return "VB-CABLE connected";
        return "Broadcast unavailable";
    }

    private void PushDevices()
    {
        if (!ready) return;
        var settings = library.State.Audio;
        object Device(AudioDevice d) => new { id = d.Id, name = d.Name, driver = d.Driver, input = d.Input, isDefault = d.IsDefault, isCable = d.IsCable };
        Post(new
        {
            type = "devices",
            broadcast = audioDevices.Where(d => !d.Input && d.IsCable).Select(Device).ToArray(),
            listening = audioDevices.Where(d => !d.Input && !d.IsCable).Select(Device).ToArray(),
            microphones = audioDevices.Where(d => d.Input && !d.IsCable).Select(Device).ToArray(),
            selected = new { broadcast = settings.BroadcastDevice, listening = settings.ListeningDevice, microphone = settings.MicrophoneDevice },
            cableMissing,
            microphoneConnected,
            microphoneConfigured = settings.MicrophoneDevice.Length > 0
        });
    }

    private void PushRoutingState()
    {
        if (!ready) return;
        var settings = library.State.Audio;
        var micAvailable = MicAvailable;
        Post(new
        {
            type = "routing",
            busy = routingBusy,
            cableMissing,
            broadcastConnected,
            listeningConnected,
            microphoneConnected,
            microphoneConfigured = settings.MicrophoneDevice.Length > 0,
            microphoneAvailable = micAvailable,
            microphoneEnabled = settings.MicrophoneEnabled,
            hearSounds = settings.HearSounds,
            hearMicrophone = settings.HearMicrophone,
            noiseCancellation = settings.NoiseCancellation,
            echoCancellation = settings.EchoCancellation,
            microphoneVolume = settings.MicrophoneVolume,
            listeningVolume = settings.ListeningVolume,
            status = RoutingStatusText(),
            danger = cableMissing || (settings.MicrophoneDevice.Length > 0 && !micAvailable),
            reconnect = routingNeedsReconnect
        });
    }

    private async Task ReconnectRouting(bool force = false)
    {
        routingBusy = true;
        PushRoutingState();
        try
        {
            var settings = library.State.Audio;
            if (settings.MicrophoneDevice.Length > 0 && !microphoneConnected)
            {
                try { audioDevices = await Task.Run(AudioRouter.Devices); }
                catch { }
                SyncMicrophoneConnection(settings);
            }
            var reconnect = force || routingNeedsReconnect;
            if (reconnect) webCapturePid = 0;
            var effective = EffectiveRoutingSettings();
            var result = await Task.Run(() => AudioRouter.Configure(effective, reconnect));
            if (closed) return;
            ApplyRoutingResult(result);
            cableMissing = !audioDevices.Any(d => !d.Input && d.IsCable);
            AudioRouter.SetLevels(library.State.Volume, effective);
            await EnsureWebCapture();
            QueueSave();
        }
        catch (Exception ex)
        {
            if (!closed) Toast("Audio routing: " + ex.Message, "error");
        }
        finally
        {
            routingBusy = false;
            if (!closed) { PushDevices(); PushRoutingState(); }
        }
    }

    private async Task RefreshDevicesAsync()
    {
        try
        {
            audioDevices = await Task.Run(AudioRouter.Devices);
            var settings = library.State.Audio;
            SyncMicrophoneConnection(settings);
            cableMissing = !audioDevices.Any(d => !d.Input && d.IsCable);
            PushDevices();
            PushRoutingState();
        }
        catch (Exception ex) { Toast("Could not read audio devices: " + ex.Message, "error"); }
    }

    private async Task SetRoutingTogglesAsync(JObject msg)
    {
        if (!ready) return;
        var settings = library.State.Audio;
        var changed = false;
        var reconnect = false;
        if (msg["microphoneEnabled"] != null)
        {
            if (!MicAvailable) { PushRoutingState(); return; }
            settings.MicrophoneEnabled = Flag(msg, "microphoneEnabled");
            if (!settings.MicrophoneEnabled) settings.HearMicrophone = false;
            changed = reconnect = true;
        }
        if (msg["hearSounds"] != null) { settings.HearSounds = Flag(msg, "hearSounds"); changed = reconnect = true; }
        if (msg["hearMicrophone"] != null)
        {
            if (!MicAvailable || !settings.MicrophoneEnabled) { PushRoutingState(); return; }
            settings.HearMicrophone = Flag(msg, "hearMicrophone");
            changed = reconnect = true;
        }
        if (msg["listeningVolume"] != null)
        {
            settings.ListeningVolume = ValidGain((float)Number(msg, "listeningVolume", settings.ListeningVolume), 1);
            changed = true;
        }
        if (msg["microphoneVolume"] != null)
        {
            settings.MicrophoneVolume = ValidGain((float)Number(msg, "microphoneVolume", settings.MicrophoneVolume), 1);
            changed = true;
        }
        if (!changed) return;
        AudioRouter.SetLevels(library.State.Volume, EffectiveRoutingSettings());
        if (reconnect) await ReconnectRouting();
        QueueSave();
        if (reconnect) PushRoutingState();
    }

    private async Task ApplyRoutingAsync(JObject msg)
    {
        if (!ready) return;
        var settings = library.State.Audio;
        settings.BroadcastDevice = Text(msg, "broadcast");
        settings.ListeningDevice = Text(msg, "listening");
        settings.MicrophoneDevice = Text(msg, "microphone");
        settings.ListeningVolume = ValidGain((float)Number(msg, "listeningVolume", settings.ListeningVolume), 1);
        settings.MicrophoneVolume = ValidGain((float)Number(msg, "microphoneVolume", settings.MicrophoneVolume), 1);
        settings.MicrophoneEnabled = Flag(msg, "microphoneEnabled");
        settings.HearSounds = Flag(msg, "hearSounds");
        settings.HearMicrophone = Flag(msg, "hearMicrophone");
        settings.NoiseCancellation = Flag(msg, "noiseCancellation");
        settings.EchoCancellation = Flag(msg, "echoCancellation");
        if (settings.MicrophoneEnabled && settings.EchoCancellation && settings.ListeningDevice.Length == 0)
        {
            Toast("Select a listening device for echo cancellation, or turn echo cancellation off.", "error");
            return;
        }
        SyncMicrophoneConnection(settings);
        AudioRouter.SetLevels(library.State.Volume, EffectiveRoutingSettings());
        QueueSave();
        await ReconnectRouting(true);
        PushDevices();
        PushRoutingState();
    }

    private void RouterFailed(string message) => Dispatcher.BeginInvoke(new Action(() =>
    {
        if (message.IndexOf("cable", StringComparison.OrdinalIgnoreCase) >= 0 || message.IndexOf("broadcast", StringComparison.OrdinalIgnoreCase) >= 0)
            cableMissing = !audioDevices.Any(d => !d.Input && d.IsCable);
        Toast(message, "error");
        PushRoutingState();
    }));

    private void UpdateRoutingMeters()
    {
        if (routingBusy) return;
        meterTick++;
        try
        {
            if (AudioRouter.IsRunning)
            {
                var status = AudioRouter.Status();
                var peaks = (status["peaks"] as JArray)?.Select(p => (double)p).ToArray();
                if (peaks?.Length == 3) Post(new
                {
                    type = "routing.meter",
                    broadcast = Math.Min(2, peaks[0]),
                    listening = Math.Min(2, peaks[1]),
                    microphone = Math.Min(2, peaks[2])
                });
                foreach (var fault in status["faults"] as JArray ?? new JArray())
                {
                    var text = (string)fault!;
                    routingNeedsReconnect = true;
                    if (text.StartsWith("Broadcast")) broadcastConnected = false;
                    if (text.StartsWith("Listening")) listeningConnected = false;
                    Toast(text, "error");
                    PushRoutingState();
                }
            }
            if ((cableMissing || library.State.Audio.MicrophoneDevice.Length > 0 || routingNeedsReconnect) && meterTick % 40 == 0) _ = TryRecoverDevices();
        }
        catch (Exception ex) { Debug.WriteLine(ex); }
    }

    private async Task TryRecoverDevices()
    {
        if (routingBusy || closed) return;
        var settings = library.State.Audio;
        var micConfigured = settings.MicrophoneDevice.Length > 0;
        var needCable = cableMissing;
        var needReconnect = routingNeedsReconnect;
        if (!needCable && !micConfigured && !needReconnect) return;
        try
        {
            var devices = await Task.Run(AudioRouter.Devices);
            if (closed) return;
            var cableOk = devices.Any(d => !d.Input && d.IsCable);
            var micOk = HasInputDevice(settings.MicrophoneDevice, devices);
            if (needCable && !cableOk && micConfigured && !micOk) return;
            var wasCableMissing = cableMissing;
            var wasMicConnected = microphoneConnected;
            audioDevices = devices;
            cableMissing = !cableOk;
            if (!needReconnect && wasCableMissing == cableMissing && wasMicConnected == micOk) return;
            microphoneConnected = micOk;
            if (needReconnect || wasCableMissing != cableMissing || wasMicConnected != micOk)
                await ReconnectRouting(true);
            else
            {
                PushDevices();
                PushRoutingState();
            }
        }
        catch (Exception ex) { Debug.WriteLine(ex); }
    }


    private async Task ShowYouTubeAsync(double x, double y, double width, double height)
    {
        showingYouTube = true;
        youTubeOccluded = false;
        PositionYouTube(x, y, width, height);
        await EnsureYouTubeAsync();
        UpdateYouTubeVisibility();
    }

    private void HideYouTube()
    {
        showingYouTube = false;
        if (YouTubeWeb != null) YouTubeWeb.Visibility = Visibility.Collapsed;
    }

    private void UpdateYouTubeVisibility()
    {
        if (YouTubeWeb == null) return;
        var want = (warmingYouTube || (showingYouTube && !youTubeOccluded)) && (webReady || webInitializing);
        var next = want ? Visibility.Visible : Visibility.Collapsed;
        YouTubeWeb.Visibility = next;
        if (want) BringYouTubeToFront();
    }

    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);

    private void BringYouTubeToFront()
    {
        try
        {
            var h = YouTubeWeb?.Handle ?? IntPtr.Zero;
            if (h == IntPtr.Zero) return;
            const uint SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2, SWP_NOACTIVATE = 0x10;
            SetWindowPos(h, IntPtr.Zero , 0, 0, 0, 0, SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE);
        }
        catch (Exception ex) { Debug.WriteLine(ex); }
    }

    private void PositionYouTube(double x, double y, double width, double height)
    {
        if (YouTubeWeb == null) return;
        Canvas.SetLeft(YouTubeWeb, Math.Max(0, x));
        Canvas.SetTop(YouTubeWeb, Math.Max(0, y));
        YouTubeWeb.Width = Math.Max(1, width);
        YouTubeWeb.Height = Math.Max(1, height);
    }

    private async Task EnsureYouTubeAsync()
    {
        if (webReady || YouTubeWeb == null) return;
        if (webInitAttempted && YouTubeWeb.CoreWebView2 == null) return;
        webInitAttempted = true;
        try
        {
            string? version = null;
            try { version = CoreWebView2Environment.GetAvailableBrowserVersionString(); } catch { version = null; }
            if (string.IsNullOrWhiteSpace(version))
            {
                await ShowWebView2WarningAsync();
                return;
            }

            if (YouTubeWeb.CoreWebView2 == null)
            {
                youTubeUserData = CreateWebViewUserData();
                var opts = new CoreWebView2EnvironmentOptions();
                var env = await CoreWebView2Environment.CreateAsync(null, youTubeUserData, opts);
                YouTubeWeb.DefaultBackgroundColor = System.Drawing.Color.FromArgb(11, 13, 18);
                webInitializing = true;
                UpdateYouTubeVisibility();
                var init = YouTubeWeb.EnsureCoreWebView2Async(env);
                var finished = await Task.WhenAny(init, Task.Delay(TimeSpan.FromSeconds(20)));
                if (finished != init)
                {
                    webInitializing = false;
                    UpdateYouTubeVisibility();
                    webInitAttempted = false;
                    Post(new { type = "youtube.status", text = "YouTube is taking too long to start. Switch tabs and come back to retry.", visible = true });
                    return;
                }
                await init;
            }

            var core = YouTubeWeb.CoreWebView2;
            if (core == null) throw new InvalidOperationException("WebView2 failed to initialize.");
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.AreBrowserAcceleratorKeysEnabled = false;
            core.Settings.IsZoomControlEnabled = false;
            core.Settings.IsPinchZoomEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.IsMuted = false;

            void SyncYouTubePlaybackState()
            {
                var playing = core.IsDocumentPlayingAudio;
                if (playing) _ = EnsureWebCapture();
                if (youtubePlaying == playing) return;
                youtubePlaying = playing;
                if (ready && !closed) Dispatcher.BeginInvoke(new Action(() => Post(new { type = "youtube.state", playing })));
            }
            core.ContainsFullScreenElementChanged += (_, _) => SyncYouTubePlaybackState();
            core.IsDocumentPlayingAudioChanged += (_, _) => SyncYouTubePlaybackState();
            core.NavigationCompleted += (_, _) => Dispatcher.BeginInvoke(new Action(SyncYouTubePlaybackState));
            SyncYouTubePlaybackState();

            webReady = true;
            webInitializing = false;
            Post(new { type = "youtube.status", text = "", visible = false });
            if (YouTubeWeb.Source == null || YouTubeWeb.Source.ToString() == "about:blank") YouTubeWeb.Source = new Uri("https://www.youtube.com");
            UpdateYouTubeVisibility();
            _ = Dispatcher.InvokeAsync(async () =>
            {
                try { await EnsureWebCapture(); }
                catch (Exception ex) { Debug.WriteLine(ex); }
            });
        }
        catch (WebView2RuntimeNotFoundException)
        {
            await ShowWebView2WarningAsync();
        }
        catch (Exception ex)
        {
            if (YouTubeWeb?.CoreWebView2 != null)
            {
                webReady = true;
                if (YouTubeWeb.Source == null || YouTubeWeb.Source.ToString() == "about:blank") YouTubeWeb.Source = new Uri("https://www.youtube.com");
                UpdateYouTubeVisibility();
                return;
            }
            Debug.WriteLine(ex);
            webInitializing = false;
            UpdateYouTubeVisibility();
            webInitAttempted = false;
            Post(new { type = "youtube.status", text = "YouTube could not start: " + ex.Message, visible = true });
        }
    }

    private async Task StopYouTubePlaybackAsync()
    {
        try
        {
            var core = YouTubeWeb?.CoreWebView2;
            if (core == null) return;
            const string script = @"(() => {
  try {
    const player = document.getElementById('movie_player');
    if (player && typeof player.pauseVideo === 'function') { try { player.pauseVideo(); } catch {} }
    document.querySelectorAll('video,audio').forEach(m => { try { if (!m.paused) m.pause(); } catch {} });
  } catch {}
})();";
            await core.ExecuteScriptAsync(script);
            youtubePlaying = false;
            Post(new { type = "youtube.state", playing = false });
            SamplePlayback();
        }
        catch (Exception ex) { Debug.WriteLine(ex); }
    }

    private void NavigateYouTube(string text)
    {
        if (YouTubeWeb?.CoreWebView2 == null) { webInitAttempted = false; _ = EnsureYouTubeAsync(); return; }
        if (Uri.TryCreate(text, UriKind.Absolute, out var uri) && (uri.Scheme == "http" || uri.Scheme == "https"))
            YouTubeWeb.CoreWebView2.Navigate(uri.AbsoluteUri);
        else
            YouTubeWeb.CoreWebView2.Navigate("https://www.youtube.com/results?search_query=" + Uri.EscapeDataString(text));
    }

    private void ReloadYouTube()
    {
        if (YouTubeWeb?.CoreWebView2 != null) { YouTubeWeb.CoreWebView2.Reload(); return; }
        webInitAttempted = false;
        _ = EnsureYouTubeAsync();
    }

    private async Task EnsureWebCapture()
    {
        try
        {
            var core = YouTubeWeb?.CoreWebView2;
            Dbg.Log("web", $"EnsureWebCapture core={(core != null)} running={AudioRouter.IsRunning} webCapturePid={webCapturePid}");
            if (core == null || !AudioRouter.IsRunning) return;
            var pid = core.BrowserProcessId;
            if (pid == 0 || pid == webCapturePid) return;
            var result = await Task.Run(() => AudioRouter.SetWebCapture(pid));
            if ((bool?)result["ok"] == true)
            {
                webCapturePid = pid;
                Debug.WriteLine($"WebView2 process-loopback capture active for PID {pid}");
            }
            else
            {
                webCapturePid = 0;
                var err = (string?)result["error"] ?? "unknown error";
                Debug.WriteLine("WebView2 capture failed: " + err);
                Toast("YouTube capture unavailable: " + err, "error");
            }
        }
        catch (Exception ex) { webCapturePid = 0; Debug.WriteLine(ex); }
    }

    private static string CreateWebViewUserData()
    {
        var root = Path.Combine(Path.GetTempPath(), "SOUNDAXA", "WebView2");
        Directory.CreateDirectory(root);
        foreach (var dir in Directory.EnumerateDirectories(root))
        {
            try { Directory.Delete(dir, true); } catch { }
        }
        var path = Path.Combine(root, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private void CleanupWebViewUserData()
    {
        var path = youTubeUserData;
        youTubeUserData = null;
        if (string.IsNullOrWhiteSpace(path)) return;
        try { if (Directory.Exists(path)) Directory.Delete(path, true); } catch { }
    }


    private void BeginWindowDrag()
    {
        try
        {
            var handle = new WindowInteropHelper(this).Handle;
            ReleaseCapture();
            SendMessage(handle, WM_NCLBUTTONDOWN, (IntPtr)HTCAPTION, IntPtr.Zero);
        }
        catch (Exception ex) { Debug.WriteLine(ex); }
    }

    private void ToggleMaximize()
    {
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        PostWindowState();
    }

    private void PostWindowState() => Post(new { type = "window.state", maximized = WindowState == WindowState.Maximized });

    private void Window_StateChanged(object? sender, EventArgs e)
    {
        if (WindowState == WindowState.Minimized) ShowInTaskbar = true;
        PostWindowState();
    }

    private void ShowFromTray()
    {
        Show();
        ShowInTaskbar = true;
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        Topmost = true; Topmost = false; Focus();
        Dispatcher.BeginInvoke(new Action(PostWindowState));
    }

    private void TrayOpen_Click(object sender, RoutedEventArgs e) => ShowFromTray();
    private void TrayStopAll_Click(object sender, RoutedEventArgs e) { if (ready) StopAllPlayback(); }
    private async void TrayReconnect_Click(object sender, RoutedEventArgs e)
    {
        if (!ready || closed || !routingInitialized || routingBusy) return;
        // Re-read the devices first, so a newly installed or re-enabled cable is picked up.
        await RefreshDevicesAsync();
        if (!closed && !routingBusy) await ReconnectRouting(true);
    }

    private void TrayRestart_Click(object sender, RoutedEventArgs e)
    {
        ((App)Application.Current).RestartOnExit = true;
        TrayExit_Click(sender, e);
    }

    private void TrayExit_Click(object sender, RoutedEventArgs e)
    {
        allowClose = true;
        try { TrayIcon?.Dispose(); } catch { }
        Close();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var src = (HwndSource?)PresentationSource.FromVisual(this);
        src?.AddHook(WndProc);
        ApplyDwmStyle(new WindowInteropHelper(this).Handle);
        SetCloaked(true);
        revealTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
        revealTimer.Tick += (_, _) => RevealWindow();
        revealTimer.Start();
        RegisterGlobalHotkeys();
    }

    private static void ApplyDwmStyle(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        var dark = 1;
        var round = 2;
        try
        {
            DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int));
            DwmSetWindowAttribute(hwnd, 33, ref round, sizeof(int));
            ApplyBorderColor(hwnd, true);
        }
        catch (Exception ex) { Debug.WriteLine(ex); }
    }

    // DWMWA_BORDER_COLOR: the accent while active, the system default otherwise (Windows 11 only).
    private static void ApplyBorderColor(IntPtr hwnd, bool active)
    {
        var color = unchecked((int)0xFFFFFFFF);
        try
        {
            if (active)
            {
                using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\DWM");
                if (key?.GetValue("AccentColor") is int accent) color = accent & 0x00FFFFFF;
            }
            DwmSetWindowAttribute(hwnd, 34, ref color, sizeof(int));
        }
        catch (Exception ex) { Debug.WriteLine(ex); }
    }

    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_HOTKEY)
        {
            var id = wParam.ToInt32();
            if (hotkeyIds.TryGetValue(id, out var soundId))
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (!ready || closed) return;
                    try
                    {
                        library.Toggle(soundId);
                        RefreshSavedInstants();
                    }
                    catch (Exception ex) { Toast(ex.Message, "error"); }
                }));
                handled = true;
            }
            return IntPtr.Zero;
        }

        const int WM_ACTIVATE = 0x6, WM_SETTINGCHANGE = 0x1A, WM_DWMCOLORIZATIONCOLORCHANGED = 0x320;
        if (msg == WM_ACTIVATE) ApplyBorderColor(hwnd, (wParam.ToInt64() & 0xFFFF) != 0);
        else if (msg is WM_SETTINGCHANGE or WM_DWMCOLORIZATIONCOLORCHANGED) ApplyBorderColor(hwnd, IsActive);

        if (msg != WM_GETMINMAXINFO) return IntPtr.Zero;
        var monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
        var monitorInfo = new MONITORINFO { cbSize = Marshal.SizeOf(typeof(MONITORINFO)) };
        if (monitor == IntPtr.Zero || !GetMonitorInfo(monitor, ref monitorInfo)) return IntPtr.Zero;
        var mmi = Marshal.PtrToStructure<MINMAXINFO>(lParam);
        mmi.ptMaxPosition.x = monitorInfo.rcWork.left - monitorInfo.rcMonitor.left;
        mmi.ptMaxPosition.y = monitorInfo.rcWork.top - monitorInfo.rcMonitor.top;
        mmi.ptMaxSize.x = monitorInfo.rcWork.right - monitorInfo.rcWork.left;
        mmi.ptMaxSize.y = monitorInfo.rcWork.bottom - monitorInfo.rcWork.top;
        Marshal.StructureToPtr(mmi, lParam, true);
        return IntPtr.Zero;
    }

    private void RegisterGlobalHotkeys()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        if (IsActive) { UnregisterGlobalHotkeys(); return; }
        if (globalHotkeysRegistered) UnregisterGlobalHotkeys();

        hotkeyIds.Clear();
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var sound in library.Offline.Sounds)
        {
            var hk = LibraryAudio.NormalizeHotkey(sound.Hotkey);
            if (hk.Length == 0 || !used.Add(hk)) continue;
            if (!TryParseHotkey(hk, out var mods, out var vk)) continue;
            var id = nextHotkeyId++;
            if (RegisterHotKey(hwnd, id, mods, vk))
                hotkeyIds[id] = sound.Id;
        }
        globalHotkeysRegistered = hotkeyIds.Count > 0;
    }

    private void UnregisterGlobalHotkeys()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) { hotkeyIds.Clear(); globalHotkeysRegistered = false; return; }
        foreach (var id in hotkeyIds.Keys.ToArray())
        {
            try { UnregisterHotKey(hwnd, id); } catch { }
        }
        hotkeyIds.Clear();
        globalHotkeysRegistered = false;
    }

    private static bool TryParseHotkey(string text, out uint modifiers, out uint vk)
    {
        modifiers = 0;
        vk = 0;
        var raw = (text ?? string.Empty).Trim();
        if (raw.Length == 0) return false;

        var rest = raw;
        bool matched;
        do
        {
            matched = false;
            foreach (var kv in new[] {
                new KeyValuePair<string,uint>("CTRL+", MOD_CONTROL),
                new KeyValuePair<string,uint>("CONTROL+", MOD_CONTROL),
                new KeyValuePair<string,uint>("ALT+", MOD_ALT),
                new KeyValuePair<string,uint>("SHIFT+", MOD_SHIFT),
                new KeyValuePair<string,uint>("WIN+", MOD_WIN),
                new KeyValuePair<string,uint>("META+", MOD_WIN),
                new KeyValuePair<string,uint>("CMD+", MOD_WIN),
                new KeyValuePair<string,uint>("SUPER+", MOD_WIN),
            })
            {
                if (rest.Length > kv.Key.Length && rest.StartsWith(kv.Key, StringComparison.OrdinalIgnoreCase))
                {
                    modifiers |= kv.Value;
                    rest = rest.Substring(kv.Key.Length);
                    matched = true;
                    break;
                }
            }
        } while (matched);

        var key = rest.Trim();
        if (key.Length == 0) return false;
        var up = key.ToUpperInvariant();

        if (up.Length == 1 && up[0] >= 'A' && up[0] <= 'Z') { vk = (uint)up[0]; return true; }
        if (up.Length == 1 && up[0] >= '0' && up[0] <= '9') { vk = (uint)up[0]; return true; }
        if (up.StartsWith("NUM") && up.Length == 4 && up[3] >= '0' && up[3] <= '9') { vk = 0x60u + (uint)(up[3] - '0'); return true; }
        if (up == "NUM+" || up == "NUMADD") { vk = VK_ADD; return true; }
        if (up == "NUM-" || up == "NUMSUBTRACT") { vk = VK_SUBTRACT; return true; }
        if (up == "NUM*" || up == "NUMMULTIPLY") { vk = VK_MULTIPLY; return true; }
        if (up == "NUM/" || up == "NUMDIVIDE") { vk = VK_DIVIDE; return true; }
        if (up == "NUM." || up == "NUMDECIMAL") { vk = VK_DECIMAL; return true; }
        if (up == "NUMENTER") { vk = VK_RETURN; return true; } // no distinct numpad-enter VK via RegisterHotKey

        if (up.Length >= 2 && up[0] == 'F' && int.TryParse(up.Substring(1), out var fn) && fn >= 1 && fn <= 24)
        { vk = (uint)(0x70 + (fn - 1)); return true; }

        var named = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase)
        {
            ["SPACE"] = 0x20, ["UP"] = 0x26, ["DOWN"] = 0x28, ["LEFT"] = 0x25, ["RIGHT"] = 0x27,
            ["HOME"] = 0x24, ["END"] = 0x23, ["PAGEUP"] = 0x21, ["PAGEDOWN"] = 0x22,
            ["INSERT"] = 0x2D, ["DELETE"] = 0x2E, ["BACKSPACE"] = 0x08, ["PAUSE"] = 0x13,
            ["SCROLLLOCK"] = 0x91, ["PRINTSCREEN"] = 0x2C, ["MENU"] = 0x5D,
        };
        if (named.TryGetValue(up, out vk)) return true;

        if (key.Length == 1)
        {
            // Best-effort for punctuation/symbol keys
            short mapped = VkKeyScan(key[0]);
            if (mapped != -1)
            {
                vk = (uint)(mapped & 0xFF);
                return vk != 0;
            }
        }
        return false;
    }

    private const int WM_GETMINMAXINFO = 0x24;
    private const uint MONITOR_DEFAULTTONEAREST = 2;
    [StructLayout(LayoutKind.Sequential)] private struct NativePoint { public int x, y; }
    [StructLayout(LayoutKind.Sequential)] private struct NativeRect { public int left, top, right, bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct MINMAXINFO { public NativePoint ptReserved, ptMaxSize, ptMaxPosition, ptMinTrackSize, ptMaxTrackSize; }
    [StructLayout(LayoutKind.Sequential)] private struct MONITORINFO { public int cbSize; public NativeRect rcMonitor, rcWork; public int dwFlags; }
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);

    private const int WM_NCLBUTTONDOWN = 0xA1;
    private const int HTCAPTION = 0x2;
    private const int WM_HOTKEY = 0x0312;
    private const uint MOD_ALT = 0x0001;
    private const uint MOD_CONTROL = 0x0002;
    private const uint MOD_SHIFT = 0x0004;
    private const uint MOD_WIN = 0x0008;
    private const uint MOD_NOREPEAT = 0x4000;
    private const uint VK_ADD = 0x6B;
    private const uint VK_SUBTRACT = 0x6D;
    private const uint VK_MULTIPLY = 0x6A;
    private const uint VK_DIVIDE = 0x6F;
    private const uint VK_DECIMAL = 0x6E;
    private const uint VK_RETURN = 0x0D;

    [DllImport("user32.dll")] private static extern bool ReleaseCapture();
    [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
    [DllImport("user32.dll")] private static extern short VkKeyScan(char ch);

    private static string Text(JObject message, string key) => (string?)message[key] ?? "";
    private static double Number(JObject message, string key, double fallback = 0) => message[key] == null ? fallback : (double)message[key]!;
    private static bool Flag(JObject message, string key, bool fallback = false) => message[key] == null ? fallback : (bool)message[key]!;
}

public sealed class InstantSound : INotifyPropertyChanged
{
    public string Name { get; set; } = "";
    public string AudioUrl { get; set; } = "";
    public Brush Accent { get; set; } = new SolidColorBrush(Color.FromRgb(240, 240, 240));
    public Brush ActiveBrush { get; } = PlayingBrush();
    private static Brush PlayingBrush() { var brush = new SolidColorBrush(Color.FromRgb(38, 38, 38)); brush.Freeze(); return brush; }
    private bool saved, saving, playing;
    private double progress;
    public bool IsSaved { get => saved; set { saved = value; Changed(nameof(IsSaved)); Changed(nameof(CanAdd)); Changed(nameof(AddGlyph)); Changed(nameof(AddHint)); } }
    public bool IsSaving { get => saving; set { saving = value; Changed(nameof(CanAdd)); Changed(nameof(AddGlyph)); Changed(nameof(AddHint)); } }
    public bool IsPlaying { get => playing; set { if (playing == value) return; playing = value; Changed(nameof(IsPlaying)); Changed(nameof(PlayGlyph)); } }
    public double Progress { get => progress; set { if (Math.Abs(progress - value) < .0000001) return; progress = value; Changed(nameof(Progress)); } }
    public string PlayGlyph => playing ? "\uE71A" : "\uE768";
    public string AddGlyph => saving ? "\uE895" : saved ? "\uE73E" : "\uE896";
    public string AddHint => saving ? "Downloading\u2026" : saved ? "Saved in offline library" : "Download to offline library";
    public bool CanAdd => !saved && !saving;
    public event PropertyChangedEventHandler? PropertyChanged;
    private void Changed(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

internal static class MyinstantsCatalog
{
    private const string Home = "https://www.myinstants.com/";
    private static readonly HttpClient http = new(new HttpClientHandler { AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate }) { Timeout = TimeSpan.FromSeconds(30) };
    public static bool IsMyinstants(string url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == "https" && (uri.Host == "www.myinstants.com" || uri.Host == "myinstants.com");
    public static async Task<InstantSound[]> Browse(string query, int section, int page, CancellationToken token)
    {
        var route = query.Length > 0 ? "en/search/?name=" + Uri.EscapeDataString(query) + "&" : section == 1 ? "en/best_of_all_time/?" : section == 2 ? "en/recent/?" : "en/index/pk/?";
        using var request = new HttpRequestMessage(HttpMethod.Get, Home + route + "page=" + page);
        request.Headers.UserAgent.ParseAdd("SOUNDAXA/1.0");
        using var response = await http.SendAsync(request, token);
        if (page > 1 && response.StatusCode == HttpStatusCode.NotFound) return Array.Empty<InstantSound>();
        response.EnsureSuccessStatusCode(); token.ThrowIfCancellationRequested();
        var html = await response.Content.ReadAsStringAsync(); token.ThrowIfCancellationRequested();
        return Parse(html, page > 1);
    }
    internal static InstantSound[] Parse(string html, bool allowEmpty = false)
    {
        var sounds = new List<InstantSound>(); var ids = new HashSet<string>();
        foreach (Match entry in Regex.Matches(html, "<div\\s+class=[\"']instant[\"'][^>]*>([\\s\\S]*?)(?=<div\\s+class=[\"']instant[\"']|$)", RegexOptions.IgnoreCase))
        {
            var body = WebUtility.HtmlDecode(entry.Groups[1].Value);
            var audio = Regex.Match(body, "\\bplay\\(\\s*['\"]([^'\"]+)");
            var title = Regex.Match(body, "<a[^>]*class=[\"'][^\"']*instant-link[^\"']*[\"'][^>]*>([\\s\\S]*?)</a>", RegexOptions.IgnoreCase);
            if (!audio.Success || !title.Success || !Uri.TryCreate(new Uri(Home), audio.Groups[1].Value, out var uri) || !IsMyinstants(uri.AbsoluteUri)
                || !uri.AbsolutePath.StartsWith("/media/sounds/", StringComparison.Ordinal) || !uri.AbsolutePath.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase) || !ids.Add(uri.AbsoluteUri)) continue;
            var name = Regex.Replace(Regex.Replace(title.Groups[1].Value, "<[^>]+>", ""), "\\s+", " ").Trim();
            var color = Regex.Match(body, "background-color:\\s*(#[A-Fa-f0-9]{6})");
            var tone = color.Success ? (Color)ColorConverter.ConvertFromString(color.Groups[1].Value) : Color.FromRgb(136, 229, 192);
            var brush = new SolidColorBrush(Color.FromRgb((byte)(tone.R * .55 + 115), (byte)(tone.G * .55 + 115), (byte)(tone.B * .55 + 115))); brush.Freeze();
            sounds.Add(new InstantSound { Name = name.Length == 0 ? "Myinstants sound" : name, AudioUrl = uri.AbsoluteUri, Accent = brush });
        }
        if (!allowEmpty && sounds.Count == 0 && !html.Contains("instants_container") && !Regex.IsMatch(html, "no (results|sounds|instants)|nothing found|couldn't find", RegexOptions.IgnoreCase))
            throw new IOException("Myinstants returned no readable sounds. Please try again later.");
        return sounds.ToArray();
    }
    public static async Task<string> Download(string url, CancellationToken token)
    {
        if (!IsMyinstants(url)) throw new IOException("Invalid Myinstants audio URL.");
        var cache = Path.Combine(LibraryAudio.DataDirectory, "MyinstantsAudio"); Directory.CreateDirectory(cache);
        string filename;
        using (var sha = SHA256.Create()) filename = BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(url))).Replace("-", "") + ".mp3";
        var path = Path.Combine(cache, filename); if (File.Exists(path)) return path;
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".partial.mp3";
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url); request.Headers.Referrer = new Uri(Home);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token); response.EnsureSuccessStatusCode();
            if (!IsMyinstants(response.RequestMessage.RequestUri.AbsoluteUri)) throw new IOException("The sound redirected outside Myinstants.");
            using (var input = await response.Content.ReadAsStreamAsync())
            using (var file = File.Create(temporary))
            {
                var block = new byte[81920]; int count;
                while ((count = await input.ReadAsync(block, 0, block.Length, token)) > 0)
                {
                    if (file.Length + count > 20 * 1024 * 1024) throw new IOException("This sound is larger than 20 MB.");
                    await file.WriteAsync(block, 0, count, token);
                }
            }
            token.ThrowIfCancellationRequested();
            using (var reader = new NAudio.Wave.AudioFileReader(temporary))
            {
                var sample = new float[reader.WaveFormat.Channels * 1024];
                if (reader.Read(sample, 0, sample.Length) == 0) throw new IOException("The sound contains no playable audio.");
            }
            if (!File.Exists(path)) { try { File.Move(temporary, path); } catch (IOException) when (File.Exists(path)) { } }
            return path;
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}


public enum ContentDialogResult { None, Primary, Secondary }

public class ContentDialog
{
    public string Title { get; set; } = string.Empty;
    public object? Content { get; set; }
    public string PrimaryButtonText { get; set; } = string.Empty;
    public string SecondaryButtonText { get; set; } = string.Empty;
    public string CloseButtonText { get; set; } = "Close";

    public Task<ContentDialogResult> ShowAsync(Panel hostContainer)
    {
        var tcs = new TaskCompletionSource<ContentDialogResult>();
        var closing = false;

        var backdrop = new Grid { Background = new SolidColorBrush(Color.FromArgb(150, 0, 0, 0)), Opacity = 0, Focusable = true };
        var scale = new ScaleTransform(0.94, 0.94);
        var slide = new TranslateTransform(0, 16);
        var card = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(43, 43, 43)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(65, 65, 65)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            MaxWidth = 450,
            MinWidth = 320,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Opacity = 0,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new TransformGroup { Children = { scale, slide } },
            Effect = new DropShadowEffect { BlurRadius = 24, ShadowDepth = 8, Opacity = 0.4 }
        };

        var mainStack = new StackPanel();
        var contentArea = new StackPanel { Margin = new Thickness(24, 24, 24, 20) };
        if (!string.IsNullOrEmpty(Title))
            contentArea.Children.Add(new TextBlock
            {
                Text = Title,
                FontSize = 20,
                FontWeight = FontWeights.SemiBold,
                Foreground = Brushes.White,
                Margin = new Thickness(0, 0, 0, 12),
                TextWrapping = TextWrapping.Wrap
            });
        if (Content is string text)
            contentArea.Children.Add(new TextBlock
            {
                Text = text,
                FontSize = 14,
                Foreground = new SolidColorBrush(Color.FromRgb(220, 220, 220)),
                TextWrapping = TextWrapping.Wrap
            });
        else if (Content is UIElement element)
            contentArea.Children.Add(element);
        mainStack.Children.Add(contentArea);

        var footer = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(32, 32, 32)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(55, 55, 55)),
            BorderThickness = new Thickness(0, 1, 0, 0),
            CornerRadius = new CornerRadius(0, 0, 8, 8),
            Padding = new Thickness(24, 16, 24, 16)
        };
        var buttons = new System.Windows.Controls.Primitives.UniformGrid { Rows = 1 };

        void Close(ContentDialogResult result)
        {
            if (closing) return;
            closing = true;
            backdrop.IsHitTestVisible = false;
            Animate(backdrop, card, scale, slide, show: false, onDone: () =>
            {
                hostContainer.Children.Remove(backdrop);
                tcs.TrySetResult(result);
            });
        }

        Button? primary = null;
        if (!string.IsNullOrEmpty(PrimaryButtonText)) buttons.Children.Add(primary = CreateButton(PrimaryButtonText, true, () => Close(ContentDialogResult.Primary)));
        if (!string.IsNullOrEmpty(SecondaryButtonText)) buttons.Children.Add(CreateButton(SecondaryButtonText, false, () => Close(ContentDialogResult.Secondary)));
        if (!string.IsNullOrEmpty(CloseButtonText)) buttons.Children.Add(CreateButton(CloseButtonText, false, () => Close(ContentDialogResult.None)));

        backdrop.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { Close(ContentDialogResult.None); e.Handled = true; }
        };

        footer.Child = buttons;
        mainStack.Children.Add(footer);
        card.Child = mainStack;
        backdrop.Children.Add(card);

        if (hostContainer is Grid grid)
        {
            if (grid.RowDefinitions.Count > 0) Grid.SetRowSpan(backdrop, grid.RowDefinitions.Count);
            if (grid.ColumnDefinitions.Count > 0) Grid.SetColumnSpan(backdrop, grid.ColumnDefinitions.Count);
        }
        Panel.SetZIndex(backdrop, int.MaxValue);
        hostContainer.Children.Add(backdrop);
        Animate(backdrop, card, scale, slide, show: true);
        (primary ?? (UIElement)backdrop).Focus();

        return tcs.Task;
    }

    private static void Animate(UIElement backdrop, UIElement card, ScaleTransform scale, TranslateTransform slide, bool show, Action? onDone = null)
    {
        var duration = TimeSpan.FromMilliseconds(show ? 260 : 150);
        IEasingFunction move = show ? new CubicEase { EasingMode = EasingMode.EaseOut } : new CubicEase { EasingMode = EasingMode.EaseIn };
        IEasingFunction pop = show ? (IEasingFunction)new BackEase { Amplitude = 0.4, EasingMode = EasingMode.EaseOut } : move;

        var fade = new DoubleAnimation(show ? 1 : 0, TimeSpan.FromMilliseconds(show ? 180 : 150)) { EasingFunction = move };
        if (onDone != null) fade.Completed += (_, _) => onDone();
        backdrop.BeginAnimation(UIElement.OpacityProperty, fade);
        card.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(show ? 1 : 0, TimeSpan.FromMilliseconds(show ? 200 : 120)) { EasingFunction = move });
        var s = new DoubleAnimation(show ? 1 : 0.96, duration) { EasingFunction = pop };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, s);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, s);
        slide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(show ? 0 : 10, duration) { EasingFunction = move });
    }

    private static Color Lighten(Color c, double amount) => Color.FromRgb(
        (byte)(c.R + (255 - c.R) * amount), (byte)(c.G + (255 - c.G) * amount), (byte)(c.B + (255 - c.B) * amount));

    private static Button CreateButton(string text, bool isPrimary, Action onClick)
    {
        var rest = isPrimary ? Color.FromRgb(111, 214, 163) : Color.FromRgb(55, 55, 55);
        var hover = Lighten(rest, isPrimary ? 0.18 : 0.12);
        var press = isPrimary ? Color.FromRgb(90, 180, 136) : Color.FromRgb(44, 44, 44);
        var brush = new SolidColorBrush(rest);
        var scale = new ScaleTransform(1, 1);

        var btn = new Button
        {
            Content = text,
            Height = 32,
            Margin = new Thickness(4, 0, 4, 0),
            Foreground = isPrimary ? Brushes.Black : Brushes.White,
            Background = brush,
            BorderThickness = new Thickness(0),
            Cursor = Cursors.Hand,
            IsDefault = isPrimary,
            FocusVisualStyle = null,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = scale
        };

        var template = new ControlTemplate(typeof(Button));
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(4));
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        presenter.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        border.AppendChild(presenter);
        template.VisualTree = border;
        btn.Template = template;

        void Tint(Color to, int ms) => brush.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(to, TimeSpan.FromMilliseconds(ms)));
        void Squash(double to, int ms)
        {
            var a = new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, a);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, a);
        }

        btn.MouseEnter += (_, _) => Tint(hover, 120);
        btn.MouseLeave += (_, _) => { Tint(rest, 180); Squash(1, 120); };
        btn.PreviewMouseLeftButtonDown += (_, _) => { Tint(press, 70); Squash(0.96, 80); };
        btn.PreviewMouseLeftButtonUp += (_, _) => { Tint(hover, 120); Squash(1, 140); };
        btn.Click += (_, _) => onClick();
        return btn;
    }
}