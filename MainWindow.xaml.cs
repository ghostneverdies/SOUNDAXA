using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using FluentWindow = Wpf.Ui.Controls.FluentWindow;

namespace SOUNDAXA;

public partial class MainWindow : FluentWindow
{
    private readonly LibraryAudio library = new();
    private readonly SmoothScroll scrolling = new();
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly DispatcherTimer timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(100) };
    private readonly DispatcherTimer saveTimer = new() { Interval = TimeSpan.FromMilliseconds(450) };
    private List<SoundPad> visiblePads = new();
    private List<SoundPad> playingPads = new();
    private bool ready, closed, importing, showingYouTube, showingMyinstants, allowClose;
    private float previousVolume = 1;
    private double lastFrame = -1;

    private string dialogMode = "", dialogId = "";
    private IInputElement? previousFocus;

    private AudioDevice[] audioDevices = Array.Empty<AudioDevice>();
    private bool routingBusy, routingControls, broadcastConnected, listeningConnected, routingNeedsReconnect;
    private int meterTick;
    private RoutingWindow? routingWindow;
    private const string CableDownload = "https://download.vb-audio.com/Download_CABLE/VBCABLE_Driver_Pack45.zip";

    private bool loadingMyinstants, myinstantsSoundActive, moreInstants, resettingInstants;
    private CancellationTokenSource? myinstantsPlayback, myinstantsSearch;
    private readonly CancellationTokenSource instantsLifetime = new();
    private readonly HashSet<string> addingInstants = new();
    private List<InstantSound> instantSounds = new();
    private int instantsPage = 1, instantsVersion;
    private string instantQuery = "", myinstantsSoundUrl = "", myinstantsSoundTitle = "";
    private readonly PlaybackCursor instantCursor = new();
    private double instantDuration;

    private bool webReady;
    private bool webInitAttempted;

    public MainWindow()
    {
        Wpf.Ui.Appearance.ApplicationThemeManager.Apply(Wpf.Ui.Appearance.ApplicationTheme.Dark, Wpf.Ui.Controls.WindowBackdropType.None, false);
        InitializeComponent();
        PreviewMouseWheel += scrolling.Wheel;
        PreviewMouseDown += (_, _) => scrolling.Reset();
        timer.Tick += (_, _) => SamplePlayback();
        saveTimer.Tick += (_, _) => { saveTimer.Stop(); Save(); };
        library.PlaybackError += message => Dispatcher.BeginInvoke(new Action(() => ShowNotice(message)));
        AudioRouter.Failed += RouterFailed;
        Closing += (_, e) =>
        {
            if (allowClose) return;
            e.Cancel = true;
            ShowInTaskbar = false;
            Hide();
        };
        Closed += (_, _) =>
        {
            closed = true; ready = false; timer.Stop(); saveTimer.Stop();
            CompositionTarget.Rendering -= RenderFrame; scrolling.Reset();
            DisposeMyinstants();
            try { library.Dispose(); } catch (Exception ex) { Debug.WriteLine(ex); }
            AudioRouter.Failed -= RouterFailed;
            AudioRouter.Shutdown();
            try { YouTubeWeb?.Dispose(); } catch { }
            try { TrayIcon?.Dispose(); } catch { }
        };
    }

    protected override void SetWindowChrome()
    {
        System.Windows.Shell.WindowChrome.SetWindowChrome(this, new System.Windows.Shell.WindowChrome
        {
            CaptionHeight = 0,
            GlassFrameThickness = new Thickness(0),
            ResizeBorderThickness = new Thickness(6),
            UseAeroCaptionButtons = false
        });
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        if (ready) return;
        ApplyMaximized16By9();
        try
        {
            library.Load(); ready = true;
            MasterVolume.Value = library.State.Volume * 100;
            LoopAll.IsChecked = library.State.LoopAll;
            RefreshLibrary(); timer.Start();
            CompositionTarget.Rendering += RenderFrame;
            if (library.RecoveryNotice != null) ShowNotice(library.RecoveryNotice);
            await InitializeRouting();
            _ = EnsureWebView();
        }
        catch (Exception ex)
        {
            OpenDialog("exit", "", "SOUNDAXA could not start", ex.Message, "");
            NameField.Visibility = DialogCancel.Visibility = Visibility.Collapsed;
            DialogSave.Content = "Exit"; DialogSave.Focus();
        }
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

    private void RefreshLibrary()
    {
        if (!ready) return;
        RefreshPads();
        if (instantSounds.Count > 0) RefreshSavedInstants();
    }

    private void RefreshPads()
    {
        if (!ready) return;
        var query = SearchBox.Text.Trim();
        visiblePads = new List<SoundPad>();
        for (var b = 0; b < library.State.Boards.Count; b++)
        {
            var board = library.State.Boards[b];
            foreach (var clip in board.Sounds)
            {
                if (clip.Name.IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0) continue;
                visiblePads.Add(new SoundPad(clip, board, b, visiblePads.Count, library.State.Compact, library.State.LoopAll));
            }
        }
        Pads.ItemsSource = visiblePads;
        CompactDivider.Visibility = visiblePads.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        var split = (visiblePads.Count + 1) / 2;
        LeftPads.ItemsSource = visiblePads.Take(split).ToList();
        RightPads.ItemsSource = visiblePads.Skip(split).ToList();
        ApplyDensity();
        SoundCount.Text = $"{visiblePads.Count} sound{(visiblePads.Count == 1 ? "" : "s")}";
        EmptyState.Visibility = visiblePads.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyTitle.Text = query.Length == 0 ? "No sounds" : "No matching sounds";
        EmptyAdd.Visibility = query.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        SamplePlayback();
    }

    private void SamplePlayback()
    {
        if (!ready || closed) return;
        var snapshot = library.Playback().ToDictionary(p => p.Id);
        snapshot.TryGetValue("myinstants-preview", out var instantPlayback); UpdateMyinstantsPlayback(instantPlayback);
        var now = clock.Elapsed.TotalSeconds;
        foreach (var pad in visiblePads) { snapshot.TryGetValue(pad.Id, out var position); pad.Sample(position, now); }
        playingPads = visiblePads.Where(p => p.IsPlaying).ToList();
        StopAllButton.IsEnabled = snapshot.Count > 0 || myinstantsPlayback != null;
        UpdateRoutingMeters();
    }

    private void RenderFrame(object? sender, EventArgs e)
    {
        if (!ready || closed || WindowState == WindowState.Minimized) return;
        var time = ((RenderingEventArgs)e).RenderingTime.TotalSeconds;
        if (time == lastFrame) return;
        lastFrame = time;
        var now = clock.Elapsed.TotalSeconds;
        if (!showingYouTube && !showingMyinstants) { foreach (var pad in playingPads) pad.Animate(now); }
        else if (showingMyinstants) RenderInstantProgress();
    }

    private void Pad_Click(object sender, RoutedEventArgs e)
    {
        if (!ready) return;
        try { library.Toggle((string)((Button)sender).Tag); SamplePlayback(); }
        catch (Exception ex) { ShowNotice(ex.Message); }
    }
    private void Search_Changed(object sender, TextChangedEventArgs e) { scrolling.Reset(); PadScroll?.ScrollToTop(); RefreshPads(); }
    private void Pads_SizeChanged(object sender, SizeChangedEventArgs e) => ResizePads();
    private void ResizePads()
    {
        if (!ready || library.State.Compact || PadScroll.ActualWidth < 100) return;
        var available = Math.Max(100, PadScroll.ActualWidth - 16);
        const int minimum = 140;
        var columns = Math.Max(1, (int)(available / (minimum + 10)));
        var width = Math.Floor(available / columns) - 10;
        foreach (var pad in visiblePads) pad.Resize(width);
    }
    private void Toolbar_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (ToolbarControls == null) return;
        var narrow = e.NewSize.Width < 870;
        Grid.SetRow(ToolbarControls, narrow ? 1 : 0);
        Grid.SetColumn(ToolbarControls, narrow ? 0 : 1);
        Grid.SetColumnSpan(ToolbarControls, narrow ? 2 : 1);
        ToolbarControls.HorizontalAlignment = narrow ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        ToolbarControls.Margin = narrow ? new Thickness(0, 14, 0, 0) : new Thickness(0);
    }
    private void Density_Click(object sender, RoutedEventArgs e) { library.State.Compact = !library.State.Compact; ApplyDensity(); QueueSave(); }
    private void ApplyDensity()
    {
        CompactLists.Visibility = library.State.Compact ? Visibility.Visible : Visibility.Collapsed;
        Pads.Visibility = library.State.Compact ? Visibility.Collapsed : Visibility.Visible;
        DensityIcon.Text = library.State.Compact ? "\uE80A" : "\uE8FD";
        ResizePads(); scrolling.Reset(); PadScroll.ScrollToTop();
        AnimatePage(library.State.Compact ? CompactLists : Pads, 10);
    }
    private void Volume_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (MasterLabel == null) return;
        MasterLabel.Text = $"{Math.Round(e.NewValue)}%";
        VolumeIcon.Text = e.NewValue == 0 ? "\uE74F" : "\uE767";
        if (!ready) return;
        library.State.Volume = (float)e.NewValue / 100;
        AudioRouter.SetLevels(library.State.Volume, library.State.Audio);
        QueueSave();
    }
    private void Mute_Click(object sender, RoutedEventArgs e)
    {
        if (MasterVolume.Value > 0) { previousVolume = (float)MasterVolume.Value / 100; MasterVolume.Value = 0; }
        else MasterVolume.Value = previousVolume * 100;
    }
    private void StopAll_Click(object sender, RoutedEventArgs e) { myinstantsPlayback?.Cancel(); library.StopAll(); SamplePlayback(); }

    private void Window_StateChanged(object? sender, EventArgs e)
    {
        if (WindowState == WindowState.Minimized && !allowClose)
        {
            ShowInTaskbar = false;
            Hide();
        }
    }
    private void ShowFromTray()
    {
        Show();
        ShowInTaskbar = true;
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        Topmost = true; Topmost = false; Focus();
    }
    private void TrayOpen_Click(object sender, RoutedEventArgs e) => ShowFromTray();
    private void TrayStopAll_Click(object sender, RoutedEventArgs e) { if (!ready) return; myinstantsPlayback?.Cancel(); library.StopAll(); SamplePlayback(); }
    private void TrayExit_Click(object sender, RoutedEventArgs e)
    {
        allowClose = true;
        try { TrayIcon?.Dispose(); } catch { }
        Close();
    }
    private void Dismiss_Click(object sender, RoutedEventArgs e) => Notice.Visibility = Visibility.Collapsed;
    private void ShowNotice(string message) { if (closed) return; NoticeText.Text = message; Notice.Visibility = Visibility.Visible; AnimatePage(Notice, 8); }
    private void Save() { if (!ready) return; try { library.Save(); } catch (Exception ex) { ShowNotice("Could not save: " + ex.Message); } }
    private void QueueSave() { saveTimer.Stop(); saveTimer.Start(); }
    private static void AnimatePage(FrameworkElement element, double distance)
    {
        if (!SystemParameters.ClientAreaAnimation) return;
        var transform = new TranslateTransform(); element.RenderTransform = transform;
        var time = new Duration(TimeSpan.FromMilliseconds(240));
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        element.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, time) { EasingFunction = ease });
        transform.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(distance, 0, time) { EasingFunction = ease });
    }

    private async void Import_Click(object sender, RoutedEventArgs e)
    {
        if (!ready || importing) return;
        var picker = new OpenFileDialog { Title = "Add sounds", Multiselect = true, CheckFileExists = true, Filter = "Audio files|*.wav;*.mp3;*.m4a;*.aac;*.wma;*.aiff;*.aif;*.flac" };
        if (picker.ShowDialog(this) == true) await ImportFiles(picker.FileNames);
    }
    private async Task ImportFiles(string[] files)
    {
        if (!ready || importing) return;
        importing = true; AddSounds.IsEnabled = EmptyAdd.IsEnabled = false;
        var errors = new List<string>();
        try
        {
            var board = library.Offline;
            for (var i = 0; i < files.Length; i++)
            {
                if (closed) return;
                SoundCount.Text = $"Importing {i + 1} of {files.Length}…";
                try { await library.Import(board, files[i]); }
                catch (Exception ex) { errors.Add(Path.GetFileName(files[i]) + ": " + ex.Message); }
                if (!closed) Save();
            }
        }
        catch (Exception ex) { errors.Add(ex.Message); }
        finally
        {
            importing = false;
            if (!closed) { AddSounds.IsEnabled = EmptyAdd.IsEnabled = true; RefreshLibrary(); if (errors.Count > 0) ShowNotice(string.Join("\n", errors.Take(5))); }
        }
    }
    private async void Window_Drop(object sender, DragEventArgs e)
    {
        if (showingYouTube || showingMyinstants || DialogOverlay.Visibility == Visibility.Visible || importing) return;
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files) await ImportFiles(files.Where(File.Exists).ToArray());
    }
    private void Window_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = !showingYouTube && !showingMyinstants && !importing && DialogOverlay.Visibility != Visibility.Visible && e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void Tab_Click(object sender, RoutedEventArgs e)
    {
        var previous = showingMyinstants ? MyinstantsPanel : showingYouTube ? YouTubePanel : SoundboardPanel;
        showingYouTube = ReferenceEquals(sender, YouTubeTab);
        showingMyinstants = ReferenceEquals(sender, MyinstantsTab);
        SoundsTab.IsChecked = !showingYouTube && !showingMyinstants;
        YouTubeTab.IsChecked = showingYouTube; MyinstantsTab.IsChecked = showingMyinstants;
        SoundboardPanel.Visibility = SoundsTab.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        YouTubePanel.Visibility = showingYouTube ? Visibility.Visible : Visibility.Collapsed;
        MyinstantsPanel.Visibility = showingMyinstants ? Visibility.Visible : Visibility.Collapsed;
        scrolling.Reset(); MyinstantsScroll.ScrollToTop(); PadScroll.ScrollToTop();
        var panel = showingMyinstants ? MyinstantsPanel : showingYouTube ? YouTubePanel : SoundboardPanel;
        if (!ReferenceEquals(previous, panel)) { Notice.Visibility = Visibility.Collapsed; AnimatePage(panel, 20); }
        if (showingMyinstants) await LoadMyinstants();
        if (showingYouTube) await EnsureWebView();
    }

    private void SoundSettings_Click(object sender, RoutedEventArgs e)
    {
        var clip = library.Sound((string)((Button)sender).Tag);
        OpenDialog("sound", clip.Id, "Sound settings", "", clip.Name);
        ClipVolume.Value = clip.Volume * 100; ClipLoop.IsChecked = clip.Loop;
    }
    private void OpenDialog(string mode, string id, string title, string description, string name)
    {
        previousFocus = Keyboard.FocusedElement;
        dialogMode = mode; dialogId = id;
        DialogTitle.Text = title; DialogDescription.Text = description; DialogDescription.Visibility = description.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        NameInput.Text = name; DialogError.Text = "";
        NameField.Visibility = Visibility.Visible;
        SoundFields.Visibility = mode == "sound" ? Visibility.Visible : Visibility.Collapsed;
        DialogDelete.Visibility = mode == "sound" ? Visibility.Visible : Visibility.Collapsed;
        DialogDelete.IsEnabled = true;
        DialogSave.Content = "Save";
        DialogCancel.Visibility = Visibility.Visible;
        DialogCancel.Content = "Cancel";
        DialogOverlay.Visibility = Visibility.Visible;
        SoundboardPanel.IsEnabled = YouTubePanel.IsEnabled = MyinstantsPanel.IsEnabled = SoundsTab.IsEnabled = YouTubeTab.IsEnabled = MyinstantsTab.IsEnabled = false;
        KeyboardNavigation.SetTabNavigation(DialogOverlay, KeyboardNavigationMode.Cycle);
        AnimatePage(DialogOverlay, 0);
        NameInput.Focus(); NameInput.SelectAll();
    }
    private void CloseDialog()
    {
        if (dialogMode == "exit") { Close(); return; }
        DialogOverlay.Visibility = Visibility.Collapsed;
        SoundboardPanel.IsEnabled = YouTubePanel.IsEnabled = MyinstantsPanel.IsEnabled = SoundsTab.IsEnabled = YouTubeTab.IsEnabled = MyinstantsTab.IsEnabled = true;
        dialogMode = "";
        if (previousFocus != null) Keyboard.Focus(previousFocus);
    }
    private void DialogCancel_Click(object sender, RoutedEventArgs e) { if (dialogMode == "cable") DownloadCable(); CloseDialog(); }
    private void DialogSave_Click(object sender, RoutedEventArgs e)
    {
        if (dialogMode == "exit") { Close(); return; }
        if (dialogMode == "cable") { CloseDialog(); return; }
        try
        {
            var name = NameInput.Text.Trim();
            if (!dialogMode.StartsWith("delete") && (name.Length == 0 || name.Length > 80)) throw new InvalidOperationException("Use a name between 1 and 80 characters.");
            switch (dialogMode)
            {
                case "sound":
                    var sound = library.Sound(dialogId); sound.Name = name; sound.Volume = (float)ClipVolume.Value / 100; sound.Loop = ClipLoop.IsChecked == true; library.RefreshVolume(); break;
                case "deleteSound": library.RemoveSound(dialogId); break;
            }
            library.Save(); CloseDialog(); RefreshLibrary();
        }
        catch (Exception ex) { DialogError.Text = ex.Message; }
    }
    private void DialogDelete_Click(object sender, RoutedEventArgs e)
    {
        dialogMode = "deleteSound";
        DialogTitle.Text = "Delete this sound?";
        DialogDescription.Text = "This removes the pad from your offline library."; DialogDescription.Visibility = Visibility.Visible;
        NameField.Visibility = SoundFields.Visibility = DialogDelete.Visibility = Visibility.Collapsed;
        DialogSave.Content = "Delete"; DialogError.Text = ""; DialogSave.Focus();
    }
    private void Dialog_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { CloseDialog(); e.Handled = true; }
        else if (e.Key == Key.Enter && !dialogMode.StartsWith("delete")) { DialogSave_Click(this, e); e.Handled = true; }
    }
    private void ClipVolume_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (ClipVolumeLabel != null) ClipVolumeLabel.Text = $"{Math.Round(e.NewValue)}%";
    }

    private bool changingLoop;
    private async void Preferences_Click(object sender, RoutedEventArgs e)
    {
        if (!ready || changingLoop) return;
        changingLoop = true; scrolling.Reset();
        var focus = Keyboard.FocusedElement;
        LoopLoading.Visibility = Visibility.Visible; LoopLoading.Focus();
        var minimum = Task.Delay(1500);
        try
        {
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Render);
            await Task.Delay(32);
            if (closed) return;
            library.State.LoopAll = LoopAll.IsChecked == true;
            foreach (var pad in visiblePads) pad.SetLoopAll(library.State.LoopAll);
            SamplePlayback(); QueueSave();
            await minimum;
            if (!closed) await Dispatcher.InvokeAsync(() => SoundboardPanel.UpdateLayout(), DispatcherPriority.ContextIdle);
        }
        catch (Exception ex) { if (!closed) ShowNotice(ex.Message); }
        finally
        {
            if (!closed)
            {
                LoopLoading.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(150)));
                await Task.Delay(150);
                if (!closed) { LoopLoading.Visibility = Visibility.Collapsed; if (focus != null) Keyboard.Focus(focus); }
            }
            changingLoop = false;
        }
    }
    private async Task InitializeRouting()
    {
        library.State.Audio ??= new RoutingSettings();
        var settings = library.State.Audio;
        settings.ListeningVolume = ValidGain(settings.ListeningVolume, 1f);
        settings.MicrophoneVolume = ValidGain(settings.MicrophoneVolume, 1);
        routingBusy = true; SetRoutingControls();
        try
        {
            audioDevices = await Task.Run(AudioRouter.Devices);
            if (closed) return;
            SelectInitialDevices(settings);
            var result = await Task.Run(() => AudioRouter.Configure(settings));
            if (closed) return;
            ApplyRoutingResult(result);
            AudioRouter.SetLevels(library.State.Volume, settings);
            QueueSave();
            if (!audioDevices.Any(d => !d.Input && d.IsCable)) ShowCableWarning();
        }
        catch (Exception ex) { if (!closed) ShowNotice("Audio routing: " + ex.Message); }
        finally { routingBusy = false; if (!closed) SetRoutingControls(); }
    }
    private static float ValidGain(float gain, float fallback) => float.IsNaN(gain) || float.IsInfinity(gain) ? fallback : LibraryAudio.Clamp(gain, 0, 2);
    private void SelectInitialDevices(RoutingSettings settings)
    {
        if (string.IsNullOrEmpty(settings.BroadcastDevice)) settings.BroadcastDevice = audioDevices.FirstOrDefault(d => !d.Input && d.IsCable)?.Id ?? "";
        if (string.IsNullOrEmpty(settings.ListeningDevice) || !audioDevices.Any(d => !d.Input && !d.IsCable && d.Id == settings.ListeningDevice))
            settings.ListeningDevice = audioDevices.FirstOrDefault(d => !d.Input && !d.IsCable && d.IsDefault)?.Id ?? audioDevices.FirstOrDefault(d => !d.Input && !d.IsCable)?.Id ?? settings.ListeningDevice;
        if (string.IsNullOrEmpty(settings.MicrophoneDevice) || !audioDevices.Any(d => d.Input && !d.IsCable && d.Id == settings.MicrophoneDevice))
            settings.MicrophoneDevice = audioDevices.FirstOrDefault(d => d.Input && !d.IsCable && d.IsDefault)?.Id ?? audioDevices.FirstOrDefault(d => d.Input && !d.IsCable)?.Id ?? "";
    }
    private void ShowCableWarning()
    {
        OpenDialog("cable", "", "VB-CABLE is not installed", "Broadcasting needs VB-CABLE. You can still listen to sounds locally.", "");
        NameField.Visibility = Visibility.Collapsed;
        DialogSave.Content = "OK"; DialogCancel.Content = "Download"; DialogSave.Focus();
    }
    private void DownloadCable()
    {
        try { Process.Start(new ProcessStartInfo(CableDownload) { UseShellExecute = true }); }
        catch (Exception ex) { ShowNotice("Could not open the download: " + ex.Message); }
    }
    private void ApplyRoutingResult(JObject result)
    {
        broadcastConnected = (bool?)result["broadcast"] == true;
        listeningConnected = (bool?)result["monitor"] == true;
        if (library.State.Audio.MicrophoneEnabled && (bool?)result["microphone"] != true) library.State.Audio.MicrophoneEnabled = false;
        var message = (string?)result["message"];
        routingNeedsReconnect = !string.IsNullOrEmpty(message);
        if (!string.IsNullOrEmpty(message)) ShowNotice(message!);
    }
    private void SetRoutingControls()
    {
        if (!ready) return;
        routingControls = true;
        var settings = library.State.Audio;
        ListeningVolume.Value = settings.ListeningVolume * 100;
        MicrophoneToggle.IsChecked = settings.MicrophoneEnabled;
        HearSoundsToggle.IsChecked = settings.HearSounds;
        HearMicToggle.IsChecked = settings.HearMicrophone;
        HearMicToggle.IsEnabled = settings.MicrophoneEnabled && !routingBusy;
        MicrophoneToggle.IsEnabled = HearSoundsToggle.IsEnabled = AudioSettingsButton.IsEnabled = !routingBusy;
        RoutingStatus.Text = routingBusy ? "Connecting audio…" : broadcastConnected ? "VB-CABLE connected" : "Broadcast unavailable";
        routingControls = false;
    }
    private async void RoutingToggle_Click(object sender, RoutedEventArgs e)
    {
        if (!ready || routingBusy || routingControls) return;
        var settings = library.State.Audio;
        settings.MicrophoneEnabled = MicrophoneToggle.IsChecked == true;
        if (settings.MicrophoneEnabled && settings.MicrophoneDevice.Length == 0) { settings.MicrophoneEnabled = false; ShowNotice("No microphone is selected. Choose one in Audio settings."); }
        settings.HearSounds = HearSoundsToggle.IsChecked == true;
        settings.HearMicrophone = HearMicToggle.IsChecked == true;
        AudioRouter.SetLevels(library.State.Volume, settings);
        await ReconnectRouting();
    }
    private async Task ReconnectRouting(bool force = false)
    {
        routingBusy = true; SetRoutingControls();
        try
        {
            var settings = library.State.Audio;
            var reconnect = force || routingNeedsReconnect;
            var result = await Task.Run(() => AudioRouter.Configure(settings, reconnect));
            if (closed) return;
            ApplyRoutingResult(result); AudioRouter.SetLevels(library.State.Volume, settings); QueueSave();
        }
        catch (Exception ex) { if (!closed) ShowNotice("Audio routing: " + ex.Message); }
        finally { routingBusy = false; if (!closed) SetRoutingControls(); }
    }
    private void Listening_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (ListeningLabel != null) ListeningLabel.Text = $"{Math.Round(e.NewValue)}%";
        if (!ready || routingControls) return;
        library.State.Audio.ListeningVolume = (float)e.NewValue / 100;
        AudioRouter.SetLevels(library.State.Volume, library.State.Audio); QueueSave();
    }
    private void RouterFailed(string message) => Dispatcher.BeginInvoke(new Action(() => ShowNotice(message)));
    private void UpdateRoutingMeters()
    {
        if (routingBusy || !AudioRouter.IsRunning || ++meterTick % 2 != 0) return;
        try
        {
            var status = AudioRouter.Status();
            var peaks = (status["peaks"] as JArray)?.Select(p => (double)p).ToArray();
            if (peaks?.Length == 3) routingWindow?.SetMeters(peaks[2]);
            foreach (var fault in status["faults"] as JArray ?? new JArray())
            {
                var text = (string)fault!;
                routingNeedsReconnect = true;
                if (text.StartsWith("Broadcast")) broadcastConnected = false;
                if (text.StartsWith("Listening")) listeningConnected = false;
                if (text.StartsWith("Microphone")) { library.State.Audio.MicrophoneEnabled = false; AudioRouter.SetLevels(library.State.Volume, library.State.Audio); }
                ShowNotice(text); SetRoutingControls();
            }
        }
        catch (Exception ex) { ShowNotice(ex.Message); }
    }

    private void AudioSettings_Click(object sender, RoutedEventArgs e)
    {
        if (!ready || routingBusy || routingWindow != null) return;
        try
        {
            routingWindow = RoutingWindow.Create(this, library.State.Audio, () => audioDevices, async () =>
            {
                audioDevices = await Task.Run(AudioRouter.Devices);
                return audioDevices;
            });
            routingWindow.ApplyRequested += async updated =>
            {
                library.State.Audio = updated;
                AudioRouter.SetLevels(library.State.Volume, updated);
                await ReconnectRouting(true);
            };
            routingWindow.Closed += (_, _) => routingWindow = null;
            routingWindow.Show();
        }
        catch (Exception ex) { routingWindow = null; ShowNotice(ex.Message); }
    }
    private async Task EnsureWebView()
    {
        if (webReady || YouTubeWeb == null) return;
        if (webInitAttempted && YouTubeWeb.CoreWebView2 == null) return;
        webInitAttempted = true;
        try
        {
            YouTubeWebStatus.Text = "Loading YouTube...";
            YouTubeWebStatus.Visibility = Visibility.Visible;

            string? version = null;
            try { version = CoreWebView2Environment.GetAvailableBrowserVersionString(); } catch { version = null; }
            if (string.IsNullOrWhiteSpace(version))
            {
                ShowWebView2Missing("Microsoft Edge WebView2 Runtime is not installed, so YouTube cannot be played. Install WebView2 Runtime and restart SOUNDAXA.");
                return;
            }

            if (YouTubeWeb.CoreWebView2 == null)
            {
                var userData = Path.Combine(LibraryAudio.DataDirectory, "WebView2");
                Directory.CreateDirectory(userData);
                var env = await CoreWebView2Environment.CreateAsync(null, userData);
                await YouTubeWeb.EnsureCoreWebView2Async(env);
            }

            var core = YouTubeWeb.CoreWebView2;
            if (core == null) throw new InvalidOperationException("WebView2 failed to initialize.");
            core.Settings.AreDefaultContextMenusEnabled = true;
            core.Settings.IsStatusBarEnabled = false;
            core.NavigationStarting += (_, args) =>
            {
                if (YouTubeWebStatus != null) { YouTubeWebStatus.Text = "Loading..."; YouTubeWebStatus.Visibility = Visibility.Visible; }
            };

            webReady = true;
            if (WebView2InfoBar != null) WebView2InfoBar.IsOpen = false;
            YouTubeWebStatus.Visibility = Visibility.Collapsed;
            if (YouTubeWeb.Source == null || YouTubeWeb.Source.ToString() == "about:blank") YouTubeWeb.Source = new Uri("https://www.youtube.com");
        }
        catch (WebView2RuntimeNotFoundException)
        {
            ShowWebView2Missing("Microsoft Edge WebView2 Runtime is not installed, so YouTube cannot be played. Install WebView2 Runtime and restart SOUNDAXA.");
        }
        catch (Exception ex)
        {
            if (YouTubeWeb.CoreWebView2 != null)
            {
                webReady = true;
                if (WebView2InfoBar != null) WebView2InfoBar.IsOpen = false;
                YouTubeWebStatus.Visibility = Visibility.Collapsed;
                if (YouTubeWeb.Source == null || YouTubeWeb.Source.ToString() == "about:blank") YouTubeWeb.Source = new Uri("https://www.youtube.com");
                return;
            }
            var msg = ex.Message ?? "WebView2 initialization failed.";
            var missing = msg.IndexOf("WebView2 Runtime", StringComparison.OrdinalIgnoreCase) >= 0
                          || msg.IndexOf("runtime", StringComparison.OrdinalIgnoreCase) >= 0 && msg.IndexOf("not found", StringComparison.OrdinalIgnoreCase) >= 0;
            if (missing)
            {
                ShowWebView2Missing("Microsoft Edge WebView2 Runtime is not installed, so YouTube cannot be played. Install WebView2 Runtime and restart SOUNDAXA.");
                return;
            }
            YouTubeWebStatus.Text = "WebView2 unavailable: " + msg;
            YouTubeWebStatus.Visibility = Visibility.Visible;
        }
    }

    private void ShowWebView2Missing(string message)
    {
        webReady = false;
        webInitAttempted = false;
        if (WebView2InfoBar != null)
        {
            WebView2InfoBar.Message = message;
            WebView2InfoBar.IsOpen = true;
            WebView2InfoBar.IsClosable = false;
        }
        if (YouTubeWebStatus != null)
        {
            YouTubeWebStatus.Text = "WebView2 Runtime is required for YouTube.";
            YouTubeWebStatus.Visibility = Visibility.Visible;
        }
        if (YouTubeWeb != null) YouTubeWeb.Visibility = Visibility.Collapsed;
    }
    private void YouTubeWeb_NavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        if (YouTubeWebStatus != null) YouTubeWebStatus.Visibility = e.IsSuccess ? Visibility.Collapsed : Visibility.Visible;
        if (!e.IsSuccess && YouTubeWebStatus != null) YouTubeWebStatus.Text = "Navigation failed.";
    }
    private void NavigateYouTube(string text)
    {
        if (YouTubeWeb?.CoreWebView2 == null) { _ = EnsureWebView(); return; }
        if (Uri.TryCreate(text, UriKind.Absolute, out var uri) && (uri.Scheme == "http" || uri.Scheme == "https"))
            YouTubeWeb.CoreWebView2.Navigate(uri.AbsoluteUri);
        else
            YouTubeWeb.CoreWebView2.Navigate("https://www.youtube.com/results?search_query=" + Uri.EscapeDataString(text));
    }
    private void YouTubeBack_Click(object sender, RoutedEventArgs e) { if (YouTubeWeb?.CoreWebView2?.CanGoBack == true) YouTubeWeb.CoreWebView2.GoBack(); }
    private void YouTubeHome_Click(object sender, RoutedEventArgs e) => NavigateYouTube("https://www.youtube.com");
    private void YouTubeReload_Click(object sender, RoutedEventArgs e)
    {
        if (YouTubeWeb?.CoreWebView2 != null) { YouTubeWeb.CoreWebView2.Reload(); return; }
        webInitAttempted = false;
        if (YouTubeWeb != null) YouTubeWeb.Visibility = Visibility.Visible;
        _ = EnsureWebView();
    }

    private async Task LoadMyinstants() { if (!closed && instantSounds.Count == 0 && !loadingMyinstants) await FetchInstants(true); }
    private async Task FetchInstants(bool reset)
    {
        if (closed || !ready || (!reset && (loadingMyinstants || !moreInstants))) return;
        if (reset)
        {
            myinstantsSearch?.Cancel(); instantsVersion++; instantsPage = 1;
            instantQuery = MyinstantsQuery.Text.Trim(); instantSounds.Clear(); MyinstantsResults.ItemsSource = null;
            scrolling.Reset(); MyinstantsScroll.ScrollToTop();
        }
        var version = instantsVersion;
        var source = myinstantsSearch = CancellationTokenSource.CreateLinkedTokenSource(instantsLifetime.Token);
        loadingMyinstants = true; MyinstantsLoading.Visibility = Visibility.Visible;
        MyinstantsEmpty.Visibility = instantSounds.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        MyinstantsEmptyTitle.Text = "Finding sounds…"; MyinstantsEmptyDetail.Visibility = Visibility.Collapsed;
        MyinstantsStatus.Text = "Fetching sounds…";
        try
        {
            var section = MyinstantsSection.SelectedIndex; var query = instantQuery; var number = instantsPage; var token = source.Token;
            var request = Task.Run(() => MyinstantsCatalog.Browse(query, section, number, token));
            if (await Task.WhenAny(request, Task.Delay(25000, token)) != request) { source.Cancel(); throw new TimeoutException("Myinstants is taking too long to respond. Check your connection and retry."); }
            var page = await request;
            if (closed || version != instantsVersion) return;
            var ids = new HashSet<string>(instantSounds.Select(s => s.AudioUrl));
            var added = page.Where(s => ids.Add(s.AudioUrl)).ToArray();
            instantSounds.AddRange(added); instantsPage++; moreInstants = added.Length > 0 && page.Length >= 20;
            RefreshSavedInstants(); MyinstantsResults.ItemsSource = instantSounds.ToArray();
            MyinstantsEmpty.Visibility = instantSounds.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            MyinstantsEmptyTitle.Text = "No matching sounds"; MyinstantsEmptyDetail.Visibility = Visibility.Collapsed;
            MyinstantsStatus.Text = $"{instantSounds.Count} sounds";
            MyinstantsMore.IsEnabled = moreInstants;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!closed && version == instantsVersion)
            {
                MyinstantsStatus.Text = "Couldn’t load sounds";
                MyinstantsEmptyTitle.Text = "Myinstants couldn’t load"; MyinstantsEmptyDetail.Text = ex.Message; MyinstantsEmptyDetail.Visibility = Visibility.Visible; moreInstants = false;
            }
        }
        finally
        {
            if (ReferenceEquals(myinstantsSearch, source)) myinstantsSearch = null;
            if (!closed && version == instantsVersion) { loadingMyinstants = false; MyinstantsLoading.Visibility = Visibility.Collapsed; MyinstantsMore.IsEnabled = moreInstants; }
            source.Dispose();
        }
    }
    private async void MyinstantsSearch_Click(object sender, RoutedEventArgs e) => await FetchInstants(true);
    private void MyinstantsQuery_KeyDown(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) { MyinstantsSearch_Click(this, e); e.Handled = true; } }
    private async void MyinstantsSection_Changed(object sender, SelectionChangedEventArgs e) { if (ready && showingMyinstants && !resettingInstants) await FetchInstants(true); }
    private async void MyinstantsHome_Click(object sender, RoutedEventArgs e) { resettingInstants = true; MyinstantsQuery.Clear(); MyinstantsSection.SelectedIndex = 0; resettingInstants = false; await FetchInstants(true); }
    private async void MyinstantsRefresh_Click(object sender, RoutedEventArgs e) => await FetchInstants(true);
    private async void MyinstantsMore_Click(object sender, RoutedEventArgs e) => await FetchInstants(false);
    private async void MyinstantsScroll_Changed(object sender, ScrollChangedEventArgs e) { if (e.VerticalChange > 0 && MyinstantsScroll.ScrollableHeight - MyinstantsScroll.VerticalOffset < 300) await FetchInstants(false); }
    private void MyinstantsResults_SizeChanged(object sender, SizeChangedEventArgs e) => MyinstantsResults.Tag = Math.Max(130, Math.Floor(e.NewSize.Width / Math.Max(1, (int)(e.NewSize.Width / 200))) - 12);
    private async void InstantPlay_Click(object sender, RoutedEventArgs e)
    {
        if (!ready || ((Button)sender).DataContext is not InstantSound sound) return;
        var waiting = myinstantsPlayback != null; myinstantsPlayback?.Cancel();
        if (myinstantsSoundUrl == sound.AudioUrl && (myinstantsSoundActive || waiting))
        { library.Stop("myinstants-preview"); myinstantsSoundUrl = ""; SamplePlayback(); return; }
        library.Stop("myinstants-preview"); myinstantsSoundUrl = sound.AudioUrl; myinstantsSoundTitle = sound.Name;
        var source = myinstantsPlayback = CancellationTokenSource.CreateLinkedTokenSource(instantsLifetime.Token);
        MyinstantsStatus.Text = "Loading sound " + sound.Name; SamplePlayback();
        try
        {
            var token = source.Token;
            var path = await Task.Run(() => MyinstantsCatalog.Download(sound.AudioUrl, token));
            source.Token.ThrowIfCancellationRequested(); if (closed) return;
            library.Index.Recognize(sound.AudioUrl, path); RefreshSavedInstants();
            instantCursor.Reset(); library.Preview(path); SamplePlayback(); MyinstantsStatus.Text = "Playing " + sound.Name;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (!closed && ReferenceEquals(myinstantsPlayback, source)) ShowNotice("Could not play sound: " + ex.Message); }
        finally { if (ReferenceEquals(myinstantsPlayback, source)) myinstantsPlayback = null; source.Dispose(); }
    }
    private async void InstantAdd_Click(object sender, RoutedEventArgs e)
    {
        if (!ready || ((Button)sender).DataContext is not InstantSound sound || !sound.CanAdd || !addingInstants.Add(sound.AudioUrl)) return;
        sound.IsSaving = true;
        try
        {
            var token = instantsLifetime.Token;
            var path = await Task.Run(() => MyinstantsCatalog.Download(sound.AudioUrl, token));
            if (closed) return;
            if (!library.Index.Recognize(sound.AudioUrl, path))
            { await library.Import(library.Offline, path, sound.Name, sound.AudioUrl); if (closed) return; library.Save(); RefreshLibrary(); }
            RefreshSavedInstants(); MyinstantsStatus.Text = "Saved offline " + sound.Name;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (!closed) ShowNotice("Could not save sound: " + ex.Message); }
        finally { addingInstants.Remove(sound.AudioUrl); sound.IsSaving = false; }
    }
    private void RefreshSavedInstants() { foreach (var sound in instantSounds) { sound.IsSaved = library.Index.Contains(sound.AudioUrl, sound.Name); sound.IsSaving = addingInstants.Contains(sound.AudioUrl); } }
    private void UpdateMyinstantsPlayback(PlaybackPosition? playback)
    {
        var playing = playback != null;
        if (playing != myinstantsSoundActive && !playing && myinstantsPlayback == null) MyinstantsStatus.Text = "Stopped " + myinstantsSoundTitle;
        myinstantsSoundActive = playing;
        foreach (var sound in instantSounds) sound.IsPlaying = playing && sound.AudioUrl == myinstantsSoundUrl;
        if (playback == null) instantCursor.Reset();
        else instantCursor.Sample(playback.Progress * playback.Duration, playback.Duration, playback.Loop, true, clock.Elapsed.TotalSeconds);
        RenderInstantProgress(playback?.Duration ?? 0);
    }
    private void RenderInstantProgress(double? duration = null)
    {
        if (duration.HasValue) instantDuration = duration.Value;
        var progress = instantDuration > 0 ? instantCursor.Read(clock.Elapsed.TotalSeconds) / instantDuration : 0;
        foreach (var sound in instantSounds) sound.Progress = sound.IsPlaying ? progress : 0;
    }
    private void DisposeMyinstants() { instantsLifetime.Cancel(); myinstantsSearch?.Cancel(); myinstantsPlayback?.Cancel(); }
}


public sealed class InstantSound : INotifyPropertyChanged
{
    public string Name { get; set; } = "";
    public string AudioUrl { get; set; } = "";
    public Brush Accent { get; set; } = new SolidColorBrush(Color.FromRgb(233, 165, 59));
    public Brush ActiveBrush { get; } = PlayingBrush();
    private static Brush PlayingBrush() { var brush = new SolidColorBrush(Color.FromRgb(52, 42, 27)); brush.Freeze(); return brush; }
    private bool saved, saving, playing;
    private double progress;
    public bool IsSaved { get => saved; set { saved = value; Changed(nameof(IsSaved)); Changed(nameof(CanAdd)); Changed(nameof(AddGlyph)); Changed(nameof(AddHint)); } }
    public bool IsSaving { get => saving; set { saving = value; Changed(nameof(CanAdd)); Changed(nameof(AddGlyph)); Changed(nameof(AddHint)); } }
    public bool IsPlaying { get => playing; set { if (playing == value) return; playing = value; Changed(nameof(IsPlaying)); Changed(nameof(PlayGlyph)); } }
    public double Progress { get => progress; set { if (Math.Abs(progress - value) < .00001) return; progress = value; Changed(nameof(Progress)); } }
    public string PlayGlyph => playing ? "\uE71A" : "\uE768";
    public string AddGlyph => saving ? "\uE895" : saved ? "\uE73E" : "\uE710";
    public string AddHint => saving ? "Downloading…" : saved ? "Saved in offline library" : "Download to offline library";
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
        var route = query.Length > 0 ? "en/search/?name=" + Uri.EscapeDataString(query) + "&" : section == 1 ? "en/hall-of-fame/?" : section == 2 ? "en/just-added/?" : "en/index/pk/?";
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
public sealed class RoutingWindow : FluentWindow
{
    private readonly RoutingSettings settings;
    private readonly Func<AudioDevice[]> getDevices;
    private readonly Func<Task<AudioDevice[]>> refreshDevices;
    private ComboBox broadcast = null!, listening = null!, microphone = null!;
    private Slider micVolume = null!;
    private TextBlock micLabel = null!, error = null!;
    private ProgressBar meter = null!;
    private CheckBox micEnabled = null!, hearSounds = null!, hearMic = null!, noise = null!, echo = null!;
    private Button refresh = null!, apply = null!;
    public event Func<RoutingSettings, Task>? ApplyRequested;

    public static RoutingWindow Create(Window owner, RoutingSettings original, Func<AudioDevice[]> getDevices, Func<Task<AudioDevice[]>> refreshDevices)
    {
        var w = new RoutingWindow(original, getDevices, refreshDevices) { Owner = owner };
        w.Build();
        return w;
    }

    private RoutingWindow(RoutingSettings original, Func<AudioDevice[]> getDevices, Func<Task<AudioDevice[]>> refreshDevices)
    {
        this.getDevices = getDevices;
        this.refreshDevices = refreshDevices;
        settings = JsonConvert.DeserializeObject<RoutingSettings>(JsonConvert.SerializeObject(original))!;
        Title = "Audio settings"; Width = 560; Height = 720; MinWidth = 480; MinHeight = 520;
        WindowStartupLocation = WindowStartupLocation.CenterOwner; ShowInTaskbar = false;
        ExtendsContentIntoTitleBar = true; WindowBackdropType = Wpf.Ui.Controls.WindowBackdropType.None;
        Background = (Brush)Application.Current.Resources["CanvasBrush"]; Foreground = Brushes.White;
        FontFamily = (FontFamily)Application.Current.Resources["BodyFont"]; FontSize = 14;
        UseLayoutRounding = true; SnapsToDevicePixels = true;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        TextOptions.SetTextRenderingMode(this, TextRenderingMode.ClearType);
        RenderOptions.SetClearTypeHint(this, ClearTypeHint.Enabled);
        Loaded += async (_, _) => await LoadDevices(false);
    }

    private void Build()
    {
        System.Windows.Shell.WindowChrome.SetWindowChrome(this, new System.Windows.Shell.WindowChrome { CaptionHeight = 0, GlassFrameThickness = new Thickness(0), ResizeBorderThickness = new Thickness(6), UseAeroCaptionButtons = false });
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(32) });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var title = new Wpf.Ui.Controls.TitleBar { Title = "Audio settings", ShowMinimize = false, ShowMaximize = false, ForceShutdown = false, Background = (Brush)Application.Current.Resources["CanvasBrush"], Foreground = (Brush)new BrushConverter().ConvertFromString("#A8A8A8")!, ButtonsForeground = (Brush)new BrushConverter().ConvertFromString("#E6E6E6")! };
        Grid.SetRow(title, 0); root.Children.Add(title);

        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        Grid.SetRow(scroll, 1);
        var body = new StackPanel { Margin = new Thickness(24, 18, 24, 20) };
        body.Children.Add(new TextBlock { Text = "Audio routing", FontFamily = (FontFamily)Application.Current.Resources["DisplayFont"], FontSize = 24, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 22) });
        body.Children.Add(Label("Broadcast device")); broadcast = Combo(); body.Children.Add(broadcast);
        body.Children.Add(Label("Listening device", 18)); listening = Combo(); body.Children.Add(listening);
        body.Children.Add(Label("Microphone", 18)); microphone = Combo(); body.Children.Add(microphone);

        var micRow = new Grid { Margin = new Thickness(0, 20, 0, 0) }; micRow.ColumnDefinitions.Add(new ColumnDefinition()); micRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        micRow.Children.Add(Label("Microphone level", 0)); micLabel = new TextBlock { Text = $"{Math.Round(settings.MicrophoneVolume * 100)}%" }; Grid.SetColumn(micLabel, 1); micRow.Children.Add(micLabel); body.Children.Add(micRow);
        micVolume = new Slider { Minimum = 0, Maximum = 200, Value = settings.MicrophoneVolume * 100, SmallChange = 1, LargeChange = 10, Margin = new Thickness(0, 8, 0, 0), Style = MakeSliderStyle() };
        micVolume.ValueChanged += (_, e) => micLabel.Text = $"{Math.Round(e.NewValue)}%"; body.Children.Add(micVolume);
        meter = new ProgressBar { Minimum = 0, Maximum = 1, Height = 3, Margin = new Thickness(0, 8, 0, 12), Foreground = (Brush)new BrushConverter().ConvertFromString("#D0D0D0")!, Background = (Brush)new BrushConverter().ConvertFromString("#2A2A2A")! }; body.Children.Add(meter);

        var cbStyle = EnabledCheckBoxStyle();
        micEnabled = Cb("Enable microphone", settings.MicrophoneEnabled, cbStyle); micEnabled.Margin = new Thickness(0, 8, 0, 0); body.Children.Add(micEnabled);
        var g1 = TwoCol(); hearSounds = Cb("Hear soundboards", settings.HearSounds, cbStyle); hearMic = Cb("Hear microphone", settings.HearMicrophone, cbStyle); Grid.SetColumn(hearMic, 1); g1.Children.Add(hearSounds); g1.Children.Add(hearMic); g1.Margin = new Thickness(0, 14, 0, 0); body.Children.Add(g1);
        body.Children.Add(new TextBlock { Text = "Microphone processing", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 22, 0, 0) });
        var g2 = TwoCol(); noise = Cb("Noise cancellation", settings.NoiseCancellation, cbStyle); echo = Cb("Echo cancellation", settings.EchoCancellation, cbStyle); Grid.SetColumn(echo, 1); g2.Children.Add(noise); g2.Children.Add(echo); g2.Margin = new Thickness(0, 14, 0, 0); body.Children.Add(g2);
        error = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = (Brush)new BrushConverter().ConvertFromString("#F0C8C8")!, Margin = new Thickness(0, 16, 0, 0) }; body.Children.Add(error);
        scroll.Content = body; root.Children.Add(scroll);

        var footer = new Border { Background = (Brush)new BrushConverter().ConvertFromString("#121212")!, BorderBrush = (Brush)new BrushConverter().ConvertFromString("#2A2A2A")!, BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(24, 14, 24, 14) };
        Grid.SetRow(footer, 2);
        var f = new Grid(); f.ColumnDefinitions.Add(new ColumnDefinition()); f.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); f.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        refresh = Btn("Refresh devices"); refresh.HorizontalAlignment = HorizontalAlignment.Left; refresh.Click += async (_, _) => await LoadDevices(true); f.Children.Add(refresh);
        var cancel = Btn("Cancel"); cancel.Margin = new Thickness(12, 0, 8, 0); cancel.Click += (_, _) => Close(); Grid.SetColumn(cancel, 1); f.Children.Add(cancel);
        apply = Btn("Apply"); apply.Background = (Brush)new BrushConverter().ConvertFromString("#F0F0F0")!; apply.Foreground = (Brush)new BrushConverter().ConvertFromString("#0A0A0A")!; apply.Click += Apply_Click; Grid.SetColumn(apply, 2); f.Children.Add(apply);
        footer.Child = f; root.Children.Add(footer);
        Content = root;
    }

    private static TextBlock Label(string text, double top = 0) => new() { Text = text, Foreground = (Brush)new BrushConverter().ConvertFromString("#A0A0A0")!, FontSize = 12, Margin = new Thickness(0, top, 0, 7) };
    private static ComboBox Combo() => new() { DisplayMemberPath = "Name", SelectedValuePath = "Id", MinHeight = 36 };
    private static CheckBox Cb(string text, bool isChecked, Style? style = null)
    {
        var cb = new CheckBox { Content = text, IsChecked = isChecked, Foreground = (Brush)new BrushConverter().ConvertFromString("#E6E6E6")! };
        if (style != null) cb.Style = style;
        return cb;
    }

    private static Style EnabledCheckBoxStyle()
    {
        var style = new Style(typeof(CheckBox));
        style.Setters.Add(new Setter(Control.ForegroundProperty, (Brush)new BrushConverter().ConvertFromString("#E6E6E6")!));
        style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(6, 0, 0, 0)));
        var trigger = new Trigger { Property = ToggleButton.IsCheckedProperty, Value = true };
        trigger.Setters.Add(new Setter(Control.ForegroundProperty, (Brush)new BrushConverter().ConvertFromString("#EAEAEA")!));
        trigger.Setters.Add(new Setter(Control.BackgroundProperty, (Brush)new BrushConverter().ConvertFromString("#2A2A2A")!));
        trigger.Setters.Add(new Setter(Control.FontWeightProperty, FontWeights.SemiBold));
        style.Triggers.Add(trigger);
        return style;
    }
    private static Grid TwoCol() { var g = new Grid(); g.ColumnDefinitions.Add(new ColumnDefinition()); g.ColumnDefinitions.Add(new ColumnDefinition()); return g; }
    private static Button Btn(string text) => new() { Content = text, FocusVisualStyle = null, Padding = new Thickness(14, 9, 14, 9), Background = (Brush)new BrushConverter().ConvertFromString("#1E1E1E")!, Foreground = (Brush)new BrushConverter().ConvertFromString("#F0F0F0")!, BorderBrush = (Brush)new BrushConverter().ConvertFromString("#2A2A2A")!, BorderThickness = new Thickness(1) };

    private static Style MakeSliderStyle()
    {
        if (Application.Current.Resources["VolumeSlider"] is Style s) return s;
        return new Style(typeof(Slider));
    }

    private async Task LoadDevices(bool forceRefresh)
    {
        refresh.IsEnabled = apply.IsEnabled = false; error.Text = "Finding audio devices…";
        var b = broadcast.SelectedValue as string ?? settings.BroadcastDevice;
        var l = listening.SelectedValue as string ?? settings.ListeningDevice;
        var m = microphone.SelectedValue as string ?? settings.MicrophoneDevice;
        try
        {
            var devices = forceRefresh ? await refreshDevices() : await Task.Run(getDevices);
            Fill(broadcast, devices.Where(d => !d.Input && d.IsCable), b, "Broadcast disabled");
            Fill(listening, devices.Where(d => !d.Input && !d.IsCable), l, "Listening disabled");
            Fill(microphone, devices.Where(d => d.Input && !d.IsCable), m, "No microphone");
            error.Text = "";
        }
        catch (Exception ex) { error.Text = ex.Message; }
        finally { refresh.IsEnabled = apply.IsEnabled = true; }
    }

    private static void Fill(ComboBox box, IEnumerable<AudioDevice> devices, string selected, string none)
    {
        var available = devices.ToList();
        var list = new[] { new AudioDevice { Name = none } }.Concat(available).ToList();
        if (selected.Length > 0 && !list.Any(d => d.Id == selected)) list.Add(new AudioDevice { Id = selected, Name = "Disconnected device (" + selected + ")" });
        box.ItemsSource = list; box.SelectedValue = selected;
        if (box.SelectedIndex < 0)
        {
            var fallback = available.FirstOrDefault(d => d.IsDefault) ?? available.FirstOrDefault();
            box.SelectedValue = fallback?.Id ?? "";
            if (box.SelectedIndex < 0) box.SelectedIndex = 0;
        }
    }

    private async void Apply_Click(object sender, RoutedEventArgs e)
    {
        settings.BroadcastDevice = broadcast.SelectedValue as string ?? "";
        settings.ListeningDevice = listening.SelectedValue as string ?? "";
        settings.MicrophoneDevice = microphone.SelectedValue as string ?? "";
        settings.MicrophoneVolume = (float)micVolume.Value / 100;
        settings.MicrophoneEnabled = micEnabled.IsChecked == true;
        settings.HearSounds = hearSounds.IsChecked == true;
        settings.HearMicrophone = hearMic.IsChecked == true;
        settings.NoiseCancellation = noise.IsChecked == true;
        settings.EchoCancellation = echo.IsChecked == true;
        if (settings.MicrophoneEnabled && settings.EchoCancellation && settings.ListeningDevice.Length == 0) { error.Text = "Select a listening device for echo cancellation, or turn echo cancellation off."; return; }
        if (settings.MicrophoneEnabled && settings.MicrophoneDevice.Length == 0) { error.Text = "Select a microphone first."; return; }
        apply.IsEnabled = refresh.IsEnabled = false;
        try { if (ApplyRequested != null) await ApplyRequested(settings); Close(); }
        catch (Exception ex) { error.Text = ex.Message; apply.IsEnabled = refresh.IsEnabled = true; }
    }

    public void SetMeters(double microphone) => meter.Value = Math.Min(1, microphone);
}

