using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Newtonsoft.Json.Serialization;

namespace SOUNDAXA;

internal sealed class ProgressScaleConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var number = value is double d ? d : 0;
        if (double.IsNaN(number) || double.IsInfinity(number)) return 0d;
        return Math.Max(0d, Math.Min(1d, number));
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

internal sealed class SmoothScroll
{
    private ScrollViewer? viewer;
    private double position, velocity, lastTime;
    private readonly Stopwatch clock = Stopwatch.StartNew();
    public void Wheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled || !SystemParameters.ClientAreaAnimation) return;
        var element = e.OriginalSource as DependencyObject;
        ScrollViewer? target = null;
        while (element != null)
        {
            if (element is ScrollViewer scroll && scroll.ScrollableHeight > 0) { target = scroll; break; }
            element = element is Visual ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element);
        }
        if (target == null) return;
        if ((e.Delta > 0 && target.VerticalOffset <= 0) || (e.Delta < 0 && target.VerticalOffset >= target.ScrollableHeight)) { Reset(); e.Handled = true; return; }
        if (!ReferenceEquals(viewer, target))
        {
            Reset(); viewer = target; position = target.VerticalOffset; lastTime = clock.Elapsed.TotalSeconds;
            CompositionTarget.Rendering += Frame;
        }
        var impulse = -e.Delta * 10d;
        if (Math.Sign(impulse) != Math.Sign(velocity)) velocity = 0;
        velocity = Math.Max(-5000, Math.Min(5000, velocity + impulse)); e.Handled = true;
    }
    private void Frame(object? sender, EventArgs args)
    {
        if (viewer == null || !viewer.IsVisible) { Reset(); return; }
        var now = clock.Elapsed.TotalSeconds;
        var dt = Math.Min(.05, Math.Max(0, now - lastTime)); lastTime = now;
        var decay = Math.Exp(-10 * dt);
        position = Math.Max(0, Math.Min(viewer.ScrollableHeight, position + velocity * (1 - decay) / 10));
        velocity *= decay; viewer.ScrollToVerticalOffset(position);
        if (Math.Abs(velocity) < 4 || position <= 0 || position >= viewer.ScrollableHeight) Reset();
    }
    public void Reset() { CompositionTarget.Rendering -= Frame; viewer = null; velocity = 0; }
}

public sealed class PlaybackCursor
{
    private bool initialized, advancing, loop;
    private double position, duration, lastTime, correction;

    public void Sample(double seconds, double length, bool repeat, bool playing, double now)
    {
        if (double.IsNaN(seconds) || double.IsInfinity(seconds)) seconds = 0;
        length = double.IsNaN(length) || double.IsInfinity(length) ? 0 : Math.Max(0, length);
        seconds = Math.Max(0, seconds);
        if (length > 0) seconds = Math.Min(length, seconds);
        Read(now);
        var reset = !initialized || advancing != playing || duration != length || loop != repeat;
        var target = seconds;
        if (!reset && repeat && length > 0) target += Math.Round((position - seconds) / length) * length;
        if (reset || Math.Abs(target - position) > .5 || !playing)
        {
            position = target; correction = 0;
        }
        else correction = target - position;
        initialized = true; advancing = playing; loop = repeat; duration = length; lastTime = now;
    }

    public double Read(double now)
    {
        if (!initialized) return 0;
        var elapsed = Math.Max(0, now - lastTime);
        lastTime = now;
        if (advancing)
        {
            var adjustment = Math.Max(-elapsed * .35, Math.Min(elapsed * .35, correction * Math.Min(1, elapsed / .15)));
            position += elapsed + adjustment;
            correction -= adjustment;
        }
        if (loop && duration > 0) return (position % duration + duration) % duration;
        return duration > 0 ? Math.Max(0, Math.Min(duration, position)) : Math.Max(0, position);
    }

    public void Reset() { initialized = advancing = false; position = correction = duration = lastTime = 0; }
}


public sealed class LibraryState
{
    public List<Board> Boards { get; set; } = new();
    public string SelectedBoard { get; set; } = "";
    public float Volume { get; set; } = 1f;
    public bool Compact { get; set; } = true;
    public bool MyinstantsCompact { get; set; }
    public bool LoopAll { get; set; }
    public bool ClickRestart { get; set; }
    public bool AllowOverlap { get; set; }
    public int InterfaceScale { get; set; } = 100;
    public RoutingSettings Audio { get; set; } = new();
}

public sealed class Board
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public bool Loop { get; set; }
    public List<Clip> Sounds { get; set; } = new();
}

public sealed class Clip
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public string File { get; set; } = "";
    public string SourceUrl { get; set; } = "";
    public double Duration { get; set; }
    public float Volume { get; set; } = 1;
    public bool Loop { get; set; }
    public string Hotkey { get; set; } = "";
}

public sealed class PlaybackPosition
{
    public string Id { get; set; } = "";
    public double Progress { get; set; }
    public double Duration { get; set; }
    public bool Loop { get; set; }
}

public sealed class SoundPad : INotifyPropertyChanged
{
    private static readonly string[] Colors = { "#E6EDF5", "#B8C7DA", "#9FB1C8", "#D6DEE8", "#C4CEDB", "#8FA4BF" };
    private bool isPlaying;
    private double progress;
    private PlaybackPosition? sample;
    private readonly PlaybackCursor cursor = new();
    private double width;
    public string Id { get; }
    public string Name { get; }
    public string Detail { get; }
    public string DurationText { get; }
    public bool IsCompact { get; }
    private readonly bool ownLoop;
    public string LoopGlyph { get; private set; }
    public Brush Accent { get; }
    public Brush ActiveBrush { get; }
    public double Width { get => width; private set { if (Math.Abs(width - value) < 1) return; width = value; Changed(nameof(Width)); } }
    public double Height { get; }
    public string SettingsLabel => "Settings for " + Name;
    public string ActionLabel => (IsPlaying ? "Stop " : "Play ") + Name;
    public string PlayGlyph => IsPlaying ? "\uE71A" : "\uE768";
    public event PropertyChangedEventHandler? PropertyChanged;
    public bool IsPlaying
    {
        get => isPlaying;
        private set
        {
            if (isPlaying == value) return;
            isPlaying = value;
            Changed(nameof(IsPlaying)); Changed(nameof(PlayGlyph)); Changed(nameof(ActionLabel));
        }
    }
    public double Progress
    {
        get => progress;
        private set { if (Math.Abs(progress - value) < 0.0000001) return; progress = value; Changed(nameof(Progress)); }
    }

    public SoundPad(Clip clip, Board board, int colorIndex, int index, bool compact, bool loopAll)
    {
        Id = clip.Id; Name = clip.Name;
        DurationText = Time(clip.Duration);
        Detail = DurationText;
        IsCompact = compact;
        ownLoop = clip.Loop; LoopGlyph = loopAll || ownLoop ? "\uE8EE" : "";
        var color = (Color)ColorConverter.ConvertFromString(Colors[colorIndex % Colors.Length]);
        Accent = new SolidColorBrush(color); Accent.Freeze();
        ActiveBrush = new SolidColorBrush(Color.FromRgb((byte)(color.R * .13 + 15), (byte)(color.G * .13 + 15), (byte)(color.B * .13 + 15)));
        ActiveBrush.Freeze();
        Width = 148; Height = 124;
    }

    public void SetLoopAll(bool enabled)
    {
        var glyph = enabled || ownLoop ? "\uE8EE" : "";
        if (LoopGlyph == glyph) return;
        LoopGlyph = glyph; Changed(nameof(LoopGlyph));
    }

    public void Resize(double value) => Width = value;

    public void Sample(PlaybackPosition? position, double now)
    {
        sample = position; IsPlaying = position != null;
        if (position == null) { cursor.Reset(); Progress = 0; }
        else
        {
            cursor.Sample(position.Progress * position.Duration, position.Duration, position.Loop, true, now);
            Animate(now);
        }
    }

    public void Animate(double now)
    {
        if (sample == null || sample.Duration <= 0) return;
        Progress = cursor.Read(now) / sample.Duration;
    }

    public static string Time(double seconds)
    {
        if (double.IsNaN(seconds) || double.IsInfinity(seconds) || seconds < 0) return "—";
        var time = TimeSpan.FromSeconds(Math.Min(seconds, TimeSpan.MaxValue.TotalSeconds / 2));
        return time.TotalHours >= 1 ? $"{(int)time.TotalHours}:{time.Minutes:00}:{time.Seconds:00}" : $"{(int)time.TotalMinutes}:{time.Seconds:00}";
    }
    private void Changed(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}


internal sealed class LibraryIndex
{
    private List<SoundIdentity> records = new();
    private string IndexPath => Path.Combine(LibraryAudio.DataDirectory, "downloaded-sounds.json");
    public void Load()
    {
        if (!File.Exists(IndexPath)) return;
        try { records = JsonConvert.DeserializeObject<List<SoundIdentity>>(File.ReadAllText(IndexPath)) ?? new(); }
        catch (JsonException) { File.Copy(IndexPath, IndexPath + ".damaged-" + DateTime.UtcNow.ToString("yyyyMMddHHmmss"), true); records = new(); }
    }
    public void Sync(IEnumerable<Clip> sounds)
    {
        var previous = records.Where(r => r != null).GroupBy(r => r.SoundId).ToDictionary(g => g.Key, g => g.First());
        records = sounds.Select(sound =>
        {
            if (!previous.TryGetValue(sound.Id, out var record)) record = new SoundIdentity { SoundId = sound.Id, OriginalName = sound.Name };
            record.Name = sound.Name; record.File = sound.File; record.Links ??= new();
            var link = Link(sound.SourceUrl);
            if (link.Length > 0 && !record.Links.Contains(link)) record.Links.Add(link);
            var path = Path.Combine(LibraryAudio.DataDirectory, "Audio", sound.File);
            if (File.Exists(path))
            {
                var file = new FileInfo(path);
                if (record.Sha256.Length == 0 || record.Length != file.Length || record.ModifiedUtc != file.LastWriteTimeUtc)
                { record.Sha256 = Fingerprint(path); record.Length = file.Length; record.ModifiedUtc = file.LastWriteTimeUtc; }
            }
            return record;
        }).ToList();
        Write();
    }
    public bool Contains(string url, string name)
    {
        var link = Link(url);
        if (records.Any(r => r.Links.Contains(link))) return true;
        var original = Name(name);
        var asset = Uri.TryCreate(url, UriKind.Absolute, out var uri) ? Name(Path.GetFileNameWithoutExtension(Uri.UnescapeDataString(uri.AbsolutePath))) : "";
        return records.Any(r => r.Links.Count == 0 && (Name(r.OriginalName) == original || (asset.Length > 0 && Name(r.OriginalName) == asset)));
    }
    public bool Recognize(string url, string path)
    {
        var hash = Fingerprint(path); var record = records.FirstOrDefault(r => r.Sha256 == hash);
        if (record == null) return false;
        var link = Link(url);
        if (link.Length > 0 && !record.Links.Contains(link)) { record.Links.Add(link); Write(); }
        return true;
    }
    private void Write()
    {
        var temporary = IndexPath + ".tmp"; File.WriteAllText(temporary, JsonConvert.SerializeObject(records, Formatting.Indented));
        if (File.Exists(IndexPath)) File.Replace(temporary, IndexPath, IndexPath + ".bak"); else File.Move(temporary, IndexPath);
    }
    private static string Link(string? value) => Uri.TryCreate(value, UriKind.Absolute, out var uri) && (uri.Host == "www.myinstants.com" || uri.Host == "myinstants.com")
        ? "https://www.myinstants.com" + uri.AbsolutePath : "";
    private static string Name(string value) => Regex.Replace(value.ToLowerInvariant(), @"[^\p{L}\p{N}]", "");
    private static string Fingerprint(string path) { using var file = File.OpenRead(path); using var sha = SHA256.Create(); return BitConverter.ToString(sha.ComputeHash(file)).Replace("-", ""); }
    private sealed class SoundIdentity
    {
        public string SoundId { get; set; } = "";
        public string OriginalName { get; set; } = "";
        public string Name { get; set; } = "";
        public string File { get; set; } = "";
        public List<string> Links { get; set; } = new();
        public string Sha256 { get; set; } = "";
        public long Length { get; set; }
        public DateTime ModifiedUtc { get; set; }
    }
}

public sealed class LibraryAudio : IDisposable
{
    public static string DataDirectory { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SOUNDAXA");
    internal static string AudioDirectory => Path.Combine(DataDirectory, "Audio");
    private static string StatePath => Path.Combine(DataDirectory, "library.json");
    private static readonly JsonSerializerSettings Json = new() { ContractResolver = new CamelCasePropertyNamesContractResolver(), Formatting = Formatting.Indented };
    private readonly Dictionary<string, Voice> voices = new();
    private readonly Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
    private FileStream? libraryLock;
    private bool disposed, loaded;
    internal readonly LibraryIndex Index = new();
    private readonly Clip preview = new() { Id = "myinstants-preview", Volume = 1 };
    public void Preview(string path) { if (preview.File != path) Stop(preview.Id); preview.File = path; Toggle(preview.Id); }
    public LibraryState State { get; private set; } = new();
    public string? RecoveryNotice { get; private set; }
    public event Action<string>? PlaybackError;

    public void Load()
    {
        Directory.CreateDirectory(AudioDirectory);
        try { libraryLock = new FileStream(Path.Combine(DataDirectory, "library.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException) { throw new IOException("SOUNDAXA is already open, or its data folder is locked. Close the other instance and try again."); }
        if (File.Exists(StatePath))
        {
            try { State = Read(StatePath); }
            catch
            {
                File.Copy(StatePath, StatePath + ".damaged-" + DateTime.UtcNow.ToString("yyyyMMddHHmmss"), true);
                if (File.Exists(StatePath + ".bak"))
                {
                    State = Read(StatePath + ".bak");
                    RecoveryNotice = "The library was recovered from its backup. The damaged file was preserved in the SOUNDAXA data folder.";
                }
                else throw new InvalidDataException("The saved library could not be read. It was preserved in " + DataDirectory + ".");
            }
        }
        var migrate = State.Boards.Count != 1 || State.Boards[0].Name != "Offline library";
        if (migrate && File.Exists(StatePath)) File.Copy(StatePath, StatePath + ".before-single-library-" + DateTime.UtcNow.ToString("yyyyMMddHHmmss"), true);
        var offline = State.Boards.FirstOrDefault() ?? new Board();
        offline.Sounds = State.Boards.SelectMany(b => b.Sounds).ToList();
        offline.Name = "Offline library"; State.Boards = new List<Board> { offline }; State.SelectedBoard = offline.Id;
        loaded = true;
        EnsureDefaultHotkeys();
        Index.Load(); Index.Sync(offline.Sounds);
        if (migrate) Save();
    }

    private static LibraryState Read(string path)
    {
        var state = JsonConvert.DeserializeObject<LibraryState>(File.ReadAllText(path), Json) ?? throw new InvalidDataException("Empty library.");
        if (state.Boards is null || !Finite(state.Volume)) throw new InvalidDataException("Invalid library.");
        state.Volume = Clamp(state.Volume, 0, 2);
        var ids = new HashSet<string>();
        foreach (var board in state.Boards)
        {
            if (board is null || !Guid.TryParse(board.Id, out _) || !ids.Add(board.Id) || string.IsNullOrWhiteSpace(board.Name) || board.Sounds is null) throw new InvalidDataException("Invalid board.");
            foreach (var clip in board.Sounds)
            {
                if (clip is null || !Guid.TryParse(clip.Id, out _) || !ids.Add(clip.Id) || string.IsNullOrWhiteSpace(clip.Name) || string.IsNullOrWhiteSpace(clip.File) || Path.GetFileName(clip.File) != clip.File || clip.File.Contains(":") || !Finite(clip.Volume) || double.IsNaN(clip.Duration) || double.IsInfinity(clip.Duration) || clip.Duration < 0) throw new InvalidDataException("Invalid sound.");
                clip.Volume = Clamp(clip.Volume, 0, 2);
                clip.Hotkey = NormalizeHotkey(clip.Hotkey);
            }
        }
        return state;
    }

    public void Save()
    {
        Index.Sync(Offline.Sounds);
        var temporary = StatePath + ".tmp";
        File.WriteAllText(temporary, JsonConvert.SerializeObject(State, Json));
        if (File.Exists(StatePath)) File.Replace(temporary, StatePath, StatePath + ".bak");
        else File.Move(temporary, StatePath);
    }

    public Board Offline => State.Boards[0];
    public Clip Sound(string id) => Offline.Sounds.FirstOrDefault(s => s.Id == id) ?? throw new InvalidOperationException("Sound not found.");

    public async Task Import(Board board, string source, string? name = null, string sourceUrl = "")
    {
        var clip = new Clip { Name = name ?? Path.GetFileNameWithoutExtension(source), SourceUrl = sourceUrl };
        clip.File = clip.Id + Path.GetExtension(source).ToLowerInvariant();
        var destination = Path.Combine(AudioDirectory, clip.File);
        try
        {
            using (var input = File.OpenRead(source))
            using (var output = File.Create(destination))
                await input.CopyToAsync(output);
            clip.Duration = await dispatcher.InvokeAsync(() =>
            {
                using var reader = new AudioFileReader(destination);
                var buffer = new float[reader.WaveFormat.Channels * 1024];
                if (reader.Read(buffer, 0, buffer.Length) == 0) throw new InvalidDataException("The file contains no playable audio.");
                return reader.TotalTime.TotalSeconds;
            }).Task;
            if (disposed) { File.Delete(destination); return; }
            board.Sounds.Add(clip);
        }
        catch { if (File.Exists(destination)) File.Delete(destination); throw; }
    }

    public void RemoveSound(string id)
    {
        var sound = Sound(id);
        Stop(id);
        foreach (var board in State.Boards) board.Sounds.Remove(sound);
    }

    public void Dispose()
    {
        disposed = true;
        try { if (loaded) Save(); }
        finally { try { StopAll(); } finally { libraryLock?.Dispose(); } }
    }

    public static string NormalizeHotkey(string? value)
    {
        var raw = (value ?? string.Empty).Trim();
        if (raw.Length == 0) return string.Empty;

        var mods = new List<string>();
        var rest = raw;
        bool matched;
        do
        {
            matched = false;
            foreach (var kv in new[] {
                new KeyValuePair<string,string>("CTRL+", "Ctrl"),
                new KeyValuePair<string,string>("CONTROL+", "Ctrl"),
                new KeyValuePair<string,string>("ALT+", "Alt"),
                new KeyValuePair<string,string>("SHIFT+", "Shift"),
                new KeyValuePair<string,string>("WIN+", "Win"),
                new KeyValuePair<string,string>("META+", "Win"),
                new KeyValuePair<string,string>("CMD+", "Win"),
                new KeyValuePair<string,string>("SUPER+", "Win"),
            })
            {
                if (rest.Length > kv.Key.Length && rest.StartsWith(kv.Key, StringComparison.OrdinalIgnoreCase))
                {
                    if (!mods.Contains(kv.Value)) mods.Add(kv.Value);
                    rest = rest.Substring(kv.Key.Length);
                    matched = true;
                    break;
                }
            }
        } while (matched);

        var main = NormalizeHotkeyMain(rest);
        if (main.Length == 0)
        {
            // Fallback for malformed "+" splitting edge cases (e.g. Num+)
            if (rest.EndsWith("+", StringComparison.Ordinal))
            {
                var m2 = NormalizeHotkeyMain(rest);
                if (m2.Length > 0) main = m2;
            }
        }
        if (main.Length == 0) return string.Empty;

        var order = new[] { "Ctrl", "Alt", "Shift", "Win" };
        mods = mods.OrderBy(m => Array.IndexOf(order, m)).ToList();
        var combo = mods.Concat(new[] { main }).ToList();
        if (combo.Count > 3) combo = combo.Take(3).ToList();
        if (!combo.Any(x => !order.Contains(x))) return string.Empty;
        return string.Join("+", combo);
    }

    private static string NormalizeHotkeyMain(string value)
    {
        var t = (value ?? string.Empty).Trim();
        if (t.Length == 0) return string.Empty;
        var up = t.ToUpperInvariant();
        if (up.Length == 1 && ((up[0] >= 'A' && up[0] <= 'Z') || (up[0] >= '0' && up[0] <= '9'))) return up;
        if (Regex.IsMatch(up, "^NUM[0-9]$")) return "Num" + up.Substring(3);
        if (up == "NUMADD" || up == "NUM+" ) return "Num+";
        if (up == "NUMSUBTRACT" || up == "NUM-" ) return "Num-";
        if (up == "NUMMULTIPLY" || up == "NUM*" ) return "Num*";
        if (up == "NUMDIVIDE" || up == "NUM/" ) return "Num/";
        if (up == "NUMDECIMAL" || up == "NUM." ) return "Num.";
        if (up == "NUMENTER") return "NumEnter";
        if (Regex.IsMatch(up, "^F([1-9]|1[0-9]|2[0-4])$")) return up;
        var named = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["SPACE"] = "Space", ["UP"] = "Up", ["DOWN"] = "Down", ["LEFT"] = "Left", ["RIGHT"] = "Right",
            ["HOME"] = "Home", ["END"] = "End", ["PAGEUP"] = "PageUp", ["PAGEDOWN"] = "PageDown",
            ["INSERT"] = "Insert", ["DELETE"] = "Delete", ["BACKSPACE"] = "Backspace", ["PAUSE"] = "Pause",
            ["SCROLLLOCK"] = "ScrollLock", ["PRINTSCREEN"] = "PrintScreen", ["MENU"] = "Menu",
        };
        if (named.TryGetValue(up, out var name)) return name;
        if (t.Length == 1) return t; // symbol/punctuation
        return string.Empty;
    }

    public static float Clamp(float value, float minimum, float maximum) => Math.Max(minimum, Math.Min(maximum, value));
    private static double Clamp(double value, double minimum, double maximum) => Math.Max(minimum, Math.Min(maximum, value));
    private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);

    public void Toggle(string id)
    {
        if (disposed) return;
        if (voices.ContainsKey(id))
        {
            if (!State.ClickRestart) { Stop(id); return; }
            Stop(id);
        }
        var clip = id == preview.Id ? preview : Sound(id);
        var path = id == preview.Id ? clip.File : Path.Combine(AudioDirectory, clip.File);
        if (!File.Exists(path)) throw new FileNotFoundException("This audio file is missing. Remove this sound and import it again.");
        AudioFileReader? reader = null;
        RoutedOutput? output = null;
        try
        {
            reader = new AudioFileReader(path) { Volume = clip.Volume };
            output = new RoutedOutput();
            var voice = new Voice(reader, output, clip);
            output.Init(new AudioEnvelope(new LoopStream(reader, () => clip.Id != preview.Id && (State.LoopAll || clip.Loop || State.Boards.Any(b => b.Loop && b.Sounds.Any(c => c.Id == clip.Id)))).ToSampleProvider()));
            output.PlaybackStopped += (_, args) => dispatcher.BeginInvoke(new Action(() =>
            {
                var wasActive = voices.TryGetValue(id, out var current) && ReferenceEquals(current, voice);
                if (wasActive) voices.Remove(id);
                voice.Dispose();
                if (!disposed && wasActive && args.Exception is { } error) PlaybackError?.Invoke("Playback failed: " + error.Message);
            }));
            if (id != preview.Id && !State.AllowOverlap)
                foreach (var playingId in voices.Keys.Where(key => key != preview.Id && key != id).ToArray()) Stop(playingId);
            voices[id] = voice;
            output.Play();
        }
        catch
        {
            voices.Remove(id);
            output?.Dispose();
            reader?.Dispose();
            throw;
        }
    }

    public void Stop(string id)
    {
        if (!voices.TryGetValue(id, out var voice)) return;
        voices.Remove(id);
        voice.Output.Stop();
    }

    public void StopAll() { foreach (var id in voices.Keys.ToArray()) Stop(id); }

    public void RefreshVolume()
    {
        foreach (var pair in voices) pair.Value.Reader.Volume = pair.Value.Clip.Volume;
    }

    public void EnsureDefaultHotkeys()
    {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var clip in Offline.Sounds)
        {
            clip.Hotkey = NormalizeHotkey(clip.Hotkey);
            if (clip.Hotkey.Length > 0) used.Add(clip.Hotkey);
        }
        var defaults = new[] { "1", "2", "3", "4", "5", "6", "7", "8", "9", "0" };
        for (var i = 0; i < Math.Min(10, Offline.Sounds.Count); i++)
        {
            var clip = Offline.Sounds[i];
            if (clip.Hotkey.Length > 0) continue;
            var key = defaults[i];
            if (used.Contains(key)) continue;
            clip.Hotkey = key;
            used.Add(key);
        }
    }

    public PlaybackPosition[] Playback() => voices.Select(pair =>
    {
        var voice = pair.Value;
        var duration = voice.Reader.TotalTime.TotalSeconds;
        double elapsed;
        try { elapsed = (double)voice.Output.GetPosition() / voice.Reader.WaveFormat.AverageBytesPerSecond; }
        catch (NAudio.MmException) { elapsed = voice.Reader.CurrentTime.TotalSeconds; }
        var position = duration > 0 && elapsed > duration ? elapsed % duration : elapsed;
        return new PlaybackPosition
        {
            Id = pair.Key,
            Progress = duration > 0 ? Clamp(position / duration, 0, 1) : 0,
            Duration = duration,
            Loop = voice.Clip.Id != preview.Id && (State.LoopAll || voice.Clip.Loop || State.Boards.Any(b => b.Loop && b.Sounds.Any(c => c.Id == voice.Clip.Id)))
        };
    }).ToArray();

    private sealed class Voice : IDisposable
    {
        public AudioFileReader Reader { get; }
        public RoutedOutput Output { get; }
        public Clip Clip { get; }
        public Voice(AudioFileReader reader, RoutedOutput output, Clip clip) { Reader = reader; Output = output; Clip = clip; }
        private bool released;
        public void Dispose()
        {
            if (released) return;
            released = true;
            try { Output.Dispose(); }
            finally { _ = Task.Run(() => Reader.Dispose()); }
        }
    }

    private sealed class LoopStream : WaveStream
    {
        private readonly AudioFileReader source;
        private readonly Func<bool> loop;
        public LoopStream(AudioFileReader source, Func<bool> loop) { this.source = source; this.loop = loop; }
        public override WaveFormat WaveFormat => source.WaveFormat;
        public override long Length => source.Length;
        public override long Position { get => source.Position; set => source.Position = value; }
        public override int Read(byte[] buffer, int offset, int count)
        {
            var total = 0;
            var resetWithoutData = false;
            while (total < count)
            {
                var position = source.Position;
                var read = source.Read(buffer, offset + total, count - total);
                var fade = source.WaveFormat.SampleRate * .008;
                var frameBytes = source.WaveFormat.BlockAlign;
                if (read > 0 && (position < fade * frameBytes || position + read > source.Length - fade * frameBytes))
                {
                    var samples = new float[read / 4];
                    Buffer.BlockCopy(buffer, offset + total, samples, 0, read);
                    for (var sample = 0; sample < samples.Length; sample++)
                    {
                        var frame = (position / frameBytes) + sample / source.WaveFormat.Channels;
                        var remaining = (source.Length / frameBytes) - frame - 1;
                        samples[sample] *= (float)Math.Max(0, Math.Min(1, Math.Min(frame, remaining) / fade));
                    }
                    Buffer.BlockCopy(samples, 0, buffer, offset + total, read);
                }
                if (read == 0)
                {
                    if (!loop() || source.Length == 0 || resetWithoutData) break;
                    source.Position = 0;
                    resetWithoutData = true;
                }
                else { total += read; resetWithoutData = false; }
            }
            return total;
        }
    }
}

internal sealed class AudioEnvelope : ISampleProvider
{
    private readonly ISampleProvider source;
    private readonly int channels;
    private float level;
    private int silence;
    public WaveFormat WaveFormat => source.WaveFormat;
    public AudioEnvelope(ISampleProvider source)
    {
        this.source = source;
        channels = source.WaveFormat.Channels;
    }
    public int Read(float[] buffer, int offset, int count)
    {
        var read = source.Read(buffer, offset, count);
        var step = 1f / (WaveFormat.SampleRate * .008f);
        for (var i = 0; i < read; i += channels)
        {
            var quiet = true;
            for (var c = 0; c < channels && i + c < read; c++) quiet &= buffer[offset + i + c] == 0;
            silence = quiet ? silence + 1 : 0;
            if (silence > WaveFormat.SampleRate / 100) level = 0;
            if (!quiet) level = Math.Min(1, level + step);
            for (var c = 0; c < channels && i + c < read; c++) buffer[offset + i + c] *= level;
        }
        return read;
    }
}


public sealed class RoutingSettings
{
    public string BroadcastDevice { get; set; } = "";
    public string ListeningDevice { get; set; } = "";
    public string MicrophoneDevice { get; set; } = "";
    public float ListeningVolume { get; set; } = 1f;
    public float MicrophoneVolume { get; set; } = 1;
    public bool MicrophoneEnabled { get; set; }
    public bool HearSounds { get; set; } = true;
    public bool HearMicrophone { get; set; }
    public bool NoiseCancellation { get; set; }
    public bool EchoCancellation { get; set; }
}

public sealed class AudioDevice
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Driver { get; set; } = "";
    public bool Input { get; set; }
    public bool IsDefault { get; set; }
    public bool IsCable => (Name + " " + Driver).IndexOf("CABLE", StringComparison.OrdinalIgnoreCase) >= 0
        && (Name + " " + Driver).IndexOf("VB-Audio", StringComparison.OrdinalIgnoreCase) >= 0;
    public override string ToString() => Name;
}

public static class AudioRouter
{
    private const string Dll = "SOUNDAXA_router.dll";
    private static readonly object gate = new();
    private static readonly object voiceGate = new();
    private static readonly ReadAudio callback = Read;
    private static RoutedOutput[] voices = Array.Empty<RoutedOutput>();
    private static readonly float[] mix = new float[960];
    private static readonly float[] scratch = new float[960];
    private static IntPtr engine;
    public static bool IsRunning => Interlocked.CompareExchange(ref engine, IntPtr.Zero, IntPtr.Zero) != IntPtr.Zero;
    public static event Action<string>? Failed;

    public static AudioDevice[] Devices()
    {
        lock (gate) return JsonConvert.DeserializeObject<AudioDevice[]>(Take(sd_devices())) ?? Array.Empty<AudioDevice>();
    }

    public static JObject Configure(RoutingSettings settings, bool force = false)
    {
        lock (gate)
        {
            if (engine == IntPtr.Zero)
            {
                engine = sd_create(callback);
                if (engine == IntPtr.Zero) throw new InvalidOperationException("The native audio router could not start.");
            }
            var configuration = new JObject
            {
                ["force"] = force,
                ["broadcast"] = settings.BroadcastDevice,
                ["monitor"] = settings.HearSounds || (settings.HearMicrophone && settings.MicrophoneEnabled) ? settings.ListeningDevice : "",
                ["microphone"] = settings.MicrophoneEnabled ? settings.MicrophoneDevice : "",
                ["echoReference"] = settings.MicrophoneEnabled && settings.EchoCancellation ? settings.ListeningDevice : "",
                ["echoRequested"] = settings.MicrophoneEnabled && settings.EchoCancellation
            };
            var bytes = Encoding.UTF8.GetBytes(configuration.ToString(Formatting.None) + "\0");
            return JObject.Parse(Take(sd_configure(engine, bytes)));
        }
    }

    public static void SetLevels(float broadcast, RoutingSettings settings)
    {
        lock (gate)
        {
            Dbg.Log("router", $"SetLevels b={broadcast} l={settings.ListeningVolume} m={settings.MicrophoneVolume} hear={settings.HearSounds} mic={settings.MicrophoneEnabled} engine={engine}");
            if (engine == IntPtr.Zero) return;
            var flags = (settings.HearSounds ? 1u : 0) | (settings.HearMicrophone ? 2u : 0) | (settings.MicrophoneEnabled ? 4u : 0)
                | (settings.NoiseCancellation ? 8u : 0) | (settings.EchoCancellation ? 16u : 0);
            sd_levels(engine, broadcast, settings.ListeningVolume, settings.MicrophoneVolume, flags);
        }
    }

    public static JObject SetWebCapture(uint pid)
    {
        lock (gate)
        {
            Dbg.Log("router", $"SetWebCapture pid={pid} engine={engine}");
            if (engine == IntPtr.Zero) { Dbg.Log("router", "SetWebCapture: engine null"); return new JObject { ["ok"] = false, ["error"] = "Audio router is not running." }; }
            var raw = Take(sd_set_web_capture(engine, pid));
            Dbg.Log("router", $"SetWebCapture result={raw}");
            return JObject.Parse(raw);
        }
    }

    public static JObject Status()
    {
        lock (gate) return engine == IntPtr.Zero ? new JObject() : JObject.Parse(Take(sd_status(engine)));
    }

    internal static void Add(RoutedOutput voice)
    {
        if (!IsRunning) throw new InvalidOperationException("Audio routing is not ready. Open Audio settings and reconnect the devices.");
        lock (voiceGate) if (!voices.Contains(voice)) voices = voices.Concat(new[] { voice }).ToArray();
    }
    internal static void Remove(RoutedOutput voice) { lock (voiceGate) voices = voices.Where(v => !ReferenceEquals(v, voice)).ToArray(); }

    private static void Read(IntPtr destination, uint count)
    {
        try
        {
            if (count != mix.Length) return;
            Array.Clear(mix, 0, mix.Length);
            var snapshot = System.Threading.Volatile.Read(ref voices);
            foreach (var voice in snapshot)
            {
                var read = voice.Read(scratch, scratch.Length);
                for (var i = 0; i < read; i++) mix[i] += scratch[i];
            }
            Marshal.Copy(mix, 0, destination, mix.Length);
        }
        catch (Exception ex)
        {
            Array.Clear(mix, 0, mix.Length); Marshal.Copy(mix, 0, destination, mix.Length);
            System.Threading.ThreadPool.QueueUserWorkItem(_ => Failed?.Invoke("Audio mixing failed: " + ex.Message));
        }
    }

    public static void Shutdown()
    {
        lock (gate)
        {
            if (engine == IntPtr.Zero) return;
            sd_destroy(engine); engine = IntPtr.Zero;
            lock (voiceGate) voices = Array.Empty<RoutedOutput>();
        }
        GC.KeepAlive(callback);
    }

    private static string Take(IntPtr pointer)
    {
        if (pointer == IntPtr.Zero) throw new InvalidOperationException("The audio router returned no response.");
        try
        {
            var length = 0; while (Marshal.ReadByte(pointer, length) != 0) length++;
            var bytes = new byte[length]; Marshal.Copy(pointer, bytes, 0, length);
            var result = Encoding.UTF8.GetString(bytes);
            if (JToken.Parse(result) is JObject obj && obj["error"] != null) throw new InvalidOperationException((string)obj["error"]!);
            return result;
        }
        finally { sd_free_string(pointer); }
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void ReadAudio(IntPtr samples, uint count);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr sd_create(ReadAudio source);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr sd_devices();
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr sd_configure(IntPtr router, byte[] json);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] private static extern void sd_levels(IntPtr router, float broadcast, float listening, float microphone, uint flags);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr sd_status(IntPtr router);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] private static extern void sd_destroy(IntPtr router);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] private static extern void sd_free_string(IntPtr value);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr sd_set_web_capture(IntPtr router, uint pid);
}

public sealed class RoutedOutput : IDisposable
{
    private readonly object gate = new();
    private ISampleProvider? source;
    private int bytesPerSecond;
    private long frames;
    private PlaybackState state;
    private bool disposed;
    public event EventHandler<StoppedEventArgs>? PlaybackStopped;
    public PlaybackState PlaybackState { get { lock (gate) return state; } }

    public void Init(ISampleProvider provider)
    {
        lock (gate)
        {
            bytesPerSecond = provider.WaveFormat.AverageBytesPerSecond;
            if (provider.WaveFormat.Channels == 1) provider = new MonoToStereoSampleProvider(provider);
            else if (provider.WaveFormat.Channels != 2)
            {
                var stereo = new MultiplexingSampleProvider(new[] { provider }, 2);
                stereo.ConnectInputToOutput(0, 0); stereo.ConnectInputToOutput(1, 1); provider = stereo;
            }
            if (provider.WaveFormat.SampleRate != 48000) provider = new WdlResamplingSampleProvider(provider, 48000);
            source = provider;
        }
    }

    public void Play()
    {
        AudioRouter.Add(this);
        lock (gate)
        {
            if (disposed || source == null) { AudioRouter.Remove(this); throw new InvalidOperationException("This audio stream is unavailable."); }
            state = PlaybackState.Playing;
        }
    }
    public void Pause() { lock (gate) if (state == PlaybackState.Playing) state = PlaybackState.Paused; }
    public void Stop() { lock (gate) { if (state == PlaybackState.Stopped) return; state = PlaybackState.Stopped; } Finish(null); }
    public long GetPosition() => (long)(Interlocked.Read(ref frames) / 48000d * bytesPerSecond);

    internal int Read(float[] buffer, int count)
    {
        Exception? error = null;
        lock (gate)
        {
            if (disposed || state != PlaybackState.Playing || source == null) return 0;
            try
            {
                var read = source.Read(buffer, 0, count);
                if (read > 0) { Interlocked.Add(ref frames, read / 2); return read; }
            }
            catch (Exception ex) { error = ex; }
            state = PlaybackState.Stopped;
        }
        Finish(error); return 0;
    }

    private void Finish(Exception? error)
    {
        AudioRouter.Remove(this);
        ThreadPool.QueueUserWorkItem(_ => PlaybackStopped?.Invoke(this, new StoppedEventArgs(error)));
    }
    public void Dispose()
    {
        lock (gate) { disposed = true; state = PlaybackState.Stopped; source = null; }
        AudioRouter.Remove(this);
    }
}


public sealed class VirtualizingWrapPanel : VirtualizingPanel, IScrollInfo
{
    public static readonly DependencyProperty ItemWidthProperty = DependencyProperty.Register(nameof(ItemWidth), typeof(double), typeof(VirtualizingWrapPanel), new FrameworkPropertyMetadata(200d, FrameworkPropertyMetadataOptions.AffectsMeasure));
    public static readonly DependencyProperty ItemHeightProperty = DependencyProperty.Register(nameof(ItemHeight), typeof(double), typeof(VirtualizingWrapPanel), new FrameworkPropertyMetadata(100d, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public double ItemWidth { get => (double)GetValue(ItemWidthProperty); set => SetValue(ItemWidthProperty, value); }
    public double ItemHeight { get => (double)GetValue(ItemHeightProperty); set => SetValue(ItemHeightProperty, value); }

    private Size _extent, _viewport;
    private Point _offset;
    private int _firstIndex;

    public bool CanHorizontallyScroll { get; set; }
    public bool CanVerticallyScroll { get; set; } = true;
    public double ExtentWidth => _extent.Width;
    public double ExtentHeight => _extent.Height;
    public double ViewportWidth => _viewport.Width;
    public double ViewportHeight => _viewport.Height;
    public double HorizontalOffset => _offset.X;
    public double VerticalOffset => _offset.Y;
    public ScrollViewer? ScrollOwner { get; set; }

    protected override Size MeasureOverride(Size availableSize)
    {
        UpdateScrollInfo(availableSize);
        var items = ItemsControl.GetItemsOwner(this);
        var count = items?.Items.Count ?? 0;
        if (count == 0 || ItemWidth <= 0 || ItemHeight <= 0) { CleanUpItems(0, 0); return _viewport; }

        var columns = Math.Max(1, (int)Math.Floor(_viewport.Width / ItemWidth));
        var firstRow = Math.Max(0, (int)Math.Floor(_offset.Y / ItemHeight));
        var visibleRows = Math.Max(1, (int)Math.Ceiling(_viewport.Height / ItemHeight) + 1);
        var first = Math.Min(count - 1, firstRow * columns);
        var last = Math.Min(count - 1, ((firstRow + visibleRows) * columns) - 1);

        var generator = ItemContainerGenerator;
        var startPos = generator.GeneratorPositionFromIndex(first);
        var childIndex = startPos.Offset == 0 ? startPos.Index : startPos.Index + 1;
        using (generator.StartAt(startPos, GeneratorDirection.Forward, true))
        {
            for (var i = first; i <= last; i++, childIndex++)
            {
                var child = (UIElement)generator.GenerateNext(out var newlyRealized);
                if (newlyRealized)
                {
                    if (childIndex >= InternalChildren.Count) AddInternalChild(child);
                    else InsertInternalChild(childIndex, child);
                    generator.PrepareItemContainer(child);
                }
                else if (childIndex < InternalChildren.Count && !ReferenceEquals(InternalChildren[childIndex], child))
                {
                    InsertInternalChild(childIndex, child);
                }
                child.Measure(new Size(ItemWidth, ItemHeight));
            }
        }
        CleanUpItems(first, last);
        _firstIndex = first;
        return _viewport;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        UpdateScrollInfo(finalSize);
        var items = ItemsControl.GetItemsOwner(this);
        var count = items?.Items.Count ?? 0;
        if (count == 0 || ItemWidth <= 0 || ItemHeight <= 0) return finalSize;
        var columns = Math.Max(1, (int)Math.Floor(_viewport.Width / ItemWidth));
        for (var i = 0; i < InternalChildren.Count; i++)
        {
            var child = InternalChildren[i];
            var itemIndex = GetItemIndex(child);
            if (itemIndex < 0) continue;
            var row = itemIndex / columns;
            var col = itemIndex % columns;
            var rect = new Rect(col * ItemWidth, row * ItemHeight - _offset.Y, ItemWidth, ItemHeight);
            child.Arrange(rect);
        }
        return finalSize;
    }

    private int GetItemIndex(UIElement child)
    {
        var items = ItemsControl.GetItemsOwner(this);
        if (items == null) return -1;
        var item = items.ItemContainerGenerator.ItemFromContainer(child);
        if (item == DependencyProperty.UnsetValue) return -1;
        return items.Items.IndexOf(item);
    }

    private void CleanUpItems(int first, int last)
    {
        var generator = ItemContainerGenerator;
        for (var i = InternalChildren.Count - 1; i >= 0; i--)
        {
            var pos = new GeneratorPosition(i, 0);
            var index = generator.IndexFromGeneratorPosition(pos);
            if (index < first || index > last)
            {
                generator.Remove(pos, 1);
                RemoveInternalChildRange(i, 1);
            }
        }
    }

    private void UpdateScrollInfo(Size availableSize)
    {
        var width = double.IsInfinity(availableSize.Width) || double.IsNaN(availableSize.Width) ? (ScrollOwner?.ViewportWidth ?? 800) : availableSize.Width;
        var height = double.IsInfinity(availableSize.Height) || double.IsNaN(availableSize.Height) ? (ScrollOwner?.ViewportHeight ?? 600) : availableSize.Height;
        var viewport = new Size(Math.Max(0, width), Math.Max(0, height));
        var items = ItemsControl.GetItemsOwner(this);
        var count = items?.Items.Count ?? 0;
        var columns = Math.Max(1, (int)Math.Floor(Math.Max(1, viewport.Width) / Math.Max(1, ItemWidth)));
        var rows = (int)Math.Ceiling(count / (double)columns);
        var extent = new Size(viewport.Width, rows * ItemHeight);
        var y = Math.Max(0, Math.Min(_offset.Y, Math.Max(0, extent.Height - viewport.Height)));
        var changed = _viewport != viewport || _extent != extent || _offset.Y != y;
        _viewport = viewport;
        _extent = extent;
        _offset = new Point(0, y);
        if (changed) ScrollOwner?.InvalidateScrollInfo();
    }

    protected override void OnItemsChanged(object sender, ItemsChangedEventArgs args)
    {
        base.OnItemsChanged(sender, args);
        switch (args.Action)
        {
            case NotifyCollectionChangedAction.Remove:
            case NotifyCollectionChangedAction.Replace:
            case NotifyCollectionChangedAction.Move:
                RemoveInternalChildRange(args.Position.Index, args.ItemUICount);
                break;
            case NotifyCollectionChangedAction.Reset:
                RemoveInternalChildRange(0, InternalChildren.Count);
                break;
        }
        ScrollOwner?.InvalidateScrollInfo();
    }

    public void LineUp() => SetVerticalOffset(VerticalOffset - 24);
    public void LineDown() => SetVerticalOffset(VerticalOffset + 24);
    public void LineLeft() { }
    public void LineRight() { }
    public void PageUp() => SetVerticalOffset(VerticalOffset - ViewportHeight);
    public void PageDown() => SetVerticalOffset(VerticalOffset + ViewportHeight);
    public void PageLeft() { }
    public void PageRight() { }
    public void MouseWheelUp() => SetVerticalOffset(VerticalOffset - 48);
    public void MouseWheelDown() => SetVerticalOffset(VerticalOffset + 48);
    public void MouseWheelLeft() { }
    public void MouseWheelRight() { }
    public void SetHorizontalOffset(double offset) { }
    public void SetVerticalOffset(double offset)
    {
        var y = Math.Max(0, Math.Min(offset, Math.Max(0, ExtentHeight - ViewportHeight)));
        if (Math.Abs(_offset.Y - y) < 0.1) return;
        _offset = new Point(0, y);
        ScrollOwner?.InvalidateScrollInfo();
        InvalidateMeasure();
    }

    public Rect MakeVisible(Visual visual, Rect rectangle)
    {
        if (visual is UIElement child)
        {
            var index = GetItemIndex(child);
            if (index >= 0 && ItemHeight > 0 && ItemWidth > 0)
            {
                var columns = Math.Max(1, (int)Math.Floor(_viewport.Width / ItemWidth));
                var row = index / columns;
                var top = row * ItemHeight;
                var bottom = top + ItemHeight;
                if (top < _offset.Y) SetVerticalOffset(top);
                else if (bottom > _offset.Y + _viewport.Height) SetVerticalOffset(bottom - _viewport.Height);
            }
        }
        return rectangle;
    }
}

internal static class Dbg
{
    static readonly object gate = new();
    public static readonly string PathOnDisk = Path.Combine(Path.GetTempPath(), "SOUNDAXA-debug.log");
    public static void Log(string tag, string msg)
    {
        try
        {
            var line = $"[C# {DateTime.Now:O}][{tag}] {msg}{Environment.NewLine}";
            System.Threading.ThreadPool.QueueUserWorkItem(_ =>
            {
                try { lock (gate) File.AppendAllText(PathOnDisk, line); } catch { }
            });
        }
        catch { }
    }
}

internal static class AudioPolicyConfig
{
    const string DEVINTERFACE_AUDIO_RENDER = "#{e6327cad-dcec-4949-ae8a-991e976a79d2}";
    const string MMDEVAPI_TOKEN = @"\\?\SWD#MMDEVAPI#";
    const int E_INVALIDARG = unchecked((int)0x80070057);

    public static bool SetDefaultEndpoint(uint processId, string deviceId)
    {
        var packaged = GenerateDeviceId(deviceId);
        var hr = TrySet(processId, packaged, clear: false);
        Dbg.Log("audiopolicy", $"SetDefaultEndpoint pid={processId} packaged={packaged} hr=0x{hr:X8}");
        if (hr == E_INVALIDARG)
        {
            var hr2 = TrySet(processId, deviceId, clear: false);
            Dbg.Log("audiopolicy", $"SetDefaultEndpoint raw-fallback pid={processId} raw={deviceId} hr=0x{hr2:X8}");
            if (hr2 == 0) return true;
            if (hr2 == E_INVALIDARG) return false;
            Marshal.ThrowExceptionForHR(hr2);
        }
        if (hr == 0) return true;
        if (hr == E_INVALIDARG) return false;
        Marshal.ThrowExceptionForHR(hr);
        return false;
    }

    public static void ClearDefaultEndpoint(uint processId)
    {
        var hr = TrySet(processId, "", clear: true);
        Dbg.Log("audiopolicy", $"ClearDefaultEndpoint pid={processId} hr=0x{hr:X8}");
    }

    static string GenerateDeviceId(string deviceId)
    {
        if (string.IsNullOrWhiteSpace(deviceId)) return "";
        if (deviceId.StartsWith(MMDEVAPI_TOKEN, StringComparison.OrdinalIgnoreCase)) return deviceId;
        return MMDEVAPI_TOKEN + deviceId + DEVINTERFACE_AUDIO_RENDER;
    }

    static int TrySet(uint processId, string deviceId, bool clear)
    {
        var hr = TrySet21H2(processId, deviceId, clear);
        if (hr == unchecked((int)0x80040155) || hr == unchecked((int)0x80004002))
            hr = TrySetDownlevel(processId, deviceId, clear);
        return hr;
    }

    static int TrySet21H2(uint processId, string deviceId, bool clear)
    {
        try
        {
            var iid = typeof(IAudioPolicyConfigFactoryVariantFor21H2).GUID;
            var hr = RoGetActivationFactory("Windows.Media.Internal.AudioPolicyConfig", ref iid, out var obj);
            if (hr < 0) { Dbg.Log("audiopolicy", $"RoGetActivationFactory 21H2 hr=0x{hr:X8}"); return hr; }
            var factory = (IAudioPolicyConfigFactoryVariantFor21H2)obj;
            return SetAll(factory, processId, deviceId, clear);
        }
        catch (Exception ex) { Dbg.Log("audiopolicy", $"21H2 ex: {ex.Message}"); return unchecked((int)0x80004005); }
    }

    static int TrySetDownlevel(uint processId, string deviceId, bool clear)
    {
        try
        {
            var iid = typeof(IAudioPolicyConfigFactoryVariantForDownlevel).GUID;
            var hr = RoGetActivationFactory("Windows.Media.Internal.AudioPolicyConfig", ref iid, out var obj);
            if (hr < 0) { Dbg.Log("audiopolicy", $"RoGetActivationFactory Downlevel hr=0x{hr:X8}"); return hr; }
            var factory = (IAudioPolicyConfigFactoryVariantForDownlevel)obj;
            return SetAll(factory, processId, deviceId, clear);
        }
        catch (Exception ex) { Dbg.Log("audiopolicy", $"Downlevel ex: {ex.Message}"); return unchecked((int)0x80004005); }
    }

    static int SetAll(IAudioPolicyConfigFactoryVariantFor21H2 factory, uint processId, string deviceId, bool clear)
    {
        var h = clear ? IntPtr.Zero : CreateHString(deviceId);
        try
        {
            int hr1 = factory.SetPersistedDefaultAudioEndpoint(processId, 0, 0, h);
            int hr2 = factory.SetPersistedDefaultAudioEndpoint(processId, 0, 1, h);
            int hr3 = factory.SetPersistedDefaultAudioEndpoint(processId, 0, 2, h);
            Dbg.Log("audiopolicy", $"21H2 set pid={processId} clear={clear} console=0x{hr1:X8} mm=0x{hr2:X8} comm=0x{hr3:X8}");
            return hr1 < 0 ? hr1 : hr2 < 0 ? hr2 : hr3;
        }
        finally { if (h != IntPtr.Zero) WindowsDeleteString(h); }
    }

    static int SetAll(IAudioPolicyConfigFactoryVariantForDownlevel factory, uint processId, string deviceId, bool clear)
    {
        var h = clear ? IntPtr.Zero : CreateHString(deviceId);
        try
        {
            int hr1 = factory.SetPersistedDefaultAudioEndpoint(processId, 0, 0, h);
            int hr2 = factory.SetPersistedDefaultAudioEndpoint(processId, 0, 1, h);
            int hr3 = factory.SetPersistedDefaultAudioEndpoint(processId, 0, 2, h);
            Dbg.Log("audiopolicy", $"Downlevel set pid={processId} clear={clear} console=0x{hr1:X8} mm=0x{hr2:X8} comm=0x{hr3:X8}");
            return hr1 < 0 ? hr1 : hr2 < 0 ? hr2 : hr3;
        }
        finally { if (h != IntPtr.Zero) WindowsDeleteString(h); }
    }

    static IntPtr CreateHString(string s)
    {
        if (string.IsNullOrEmpty(s)) return IntPtr.Zero;
        var hr = WindowsCreateString(s, s.Length, out var h);
        Marshal.ThrowExceptionForHR(hr);
        return h;
    }

    [DllImport("combase.dll", PreserveSig = true)]
    static extern int RoGetActivationFactory(
        [MarshalAs(UnmanagedType.HString)] string activatableClassId,
        ref Guid iid,
        [MarshalAs(UnmanagedType.IInspectable)] out object factory);

    [DllImport("combase.dll", PreserveSig = true)]
    static extern int WindowsCreateString([MarshalAs(UnmanagedType.LPWStr)] string sourceString, int length, out IntPtr hstring);

    [DllImport("combase.dll", PreserveSig = true)]
    static extern int WindowsDeleteString(IntPtr hstring);

    [ComImport, Guid("ab3d4648-e242-459f-b02f-541c70306324"), InterfaceType(ComInterfaceType.InterfaceIsIInspectable)]
    interface IAudioPolicyConfigFactoryVariantFor21H2
    {
        int __incomplete__add_CtxVolumeChange();
        int __incomplete__remove_CtxVolumeChanged();
        int __incomplete__add_RingerVibrateStateChanged();
        int __incomplete__remove_RingerVibrateStateChange();
        int __incomplete__SetVolumeGroupGainForId();
        int __incomplete__GetVolumeGroupGainForId();
        int __incomplete__GetActiveVolumeGroupForEndpointId();
        int __incomplete__GetVolumeGroupsForEndpoint();
        int __incomplete__GetCurrentVolumeContext();
        int __incomplete__SetVolumeGroupMuteForId();
        int __incomplete__GetVolumeGroupMuteForId();
        int __incomplete__SetRingerVibrateState();
        int __incomplete__GetRingerVibrateState();
        int __incomplete__SetPreferredChatApplication();
        int __incomplete__ResetPreferredChatApplication();
        int __incomplete__GetPreferredChatApplication();
        int __incomplete__GetCurrentChatApplications();
        int __incomplete__add_ChatContextChanged();
        int __incomplete__remove_ChatContextChanged();
        [PreserveSig] int SetPersistedDefaultAudioEndpoint(uint processId, uint flow, uint role, IntPtr deviceId);
        [PreserveSig] int GetPersistedDefaultAudioEndpoint(uint processId, uint flow, uint role, [MarshalAs(UnmanagedType.HString)] out string deviceId);
        [PreserveSig] int ClearAllPersistedApplicationDefaultEndpoints();
    }

    [ComImport, Guid("2a59116d-6c4f-45e0-a74f-707e3fef9258"), InterfaceType(ComInterfaceType.InterfaceIsIInspectable)]
    interface IAudioPolicyConfigFactoryVariantForDownlevel
    {
        int __incomplete__add_CtxVolumeChange();
        int __incomplete__remove_CtxVolumeChanged();
        int __incomplete__add_RingerVibrateStateChanged();
        int __incomplete__remove_RingerVibrateStateChange();
        int __incomplete__SetVolumeGroupGainForId();
        int __incomplete__GetVolumeGroupGainForId();
        int __incomplete__GetActiveVolumeGroupForEndpointId();
        int __incomplete__GetVolumeGroupsForEndpoint();
        int __incomplete__GetCurrentVolumeContext();
        int __incomplete__SetVolumeGroupMuteForId();
        int __incomplete__GetVolumeGroupMuteForId();
        int __incomplete__SetRingerVibrateState();
        int __incomplete__GetRingerVibrateState();
        int __incomplete__SetPreferredChatApplication();
        int __incomplete__ResetPreferredChatApplication();
        int __incomplete__GetPreferredChatApplication();
        int __incomplete__GetCurrentChatApplications();
        int __incomplete__add_ChatContextChanged();
        int __incomplete__remove_ChatContextChanged();
        [PreserveSig] int SetPersistedDefaultAudioEndpoint(uint processId, uint flow, uint role, IntPtr deviceId);
        [PreserveSig] int GetPersistedDefaultAudioEndpoint(uint processId, uint flow, uint role, [MarshalAs(UnmanagedType.HString)] out string deviceId);
        [PreserveSig] int ClearAllPersistedApplicationDefaultEndpoints();
    }
}