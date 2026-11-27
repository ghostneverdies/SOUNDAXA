using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Newtonsoft.Json.Serialization;

namespace SOUNDAXA;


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
    public bool LoopAll { get; set; }
    public RoutingSettings Audio { get; set; } = new();
}

public sealed class Board
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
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
        private set { if (Math.Abs(progress - value) < 0.00001) return; progress = value; Changed(nameof(Progress)); }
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
    private static string AudioDirectory => Path.Combine(DataDirectory, "Audio");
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
                clip.Volume = Clamp(clip.Volume, 0, 1);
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

    public static float Clamp(float value, float minimum, float maximum) => Math.Max(minimum, Math.Min(maximum, value));
    private static double Clamp(double value, double minimum, double maximum) => Math.Max(minimum, Math.Min(maximum, value));
    private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);

    public void Toggle(string id)
    {
        if (disposed) return;
        if (voices.ContainsKey(id)) { Stop(id); return; }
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
            output.Init(new AudioEnvelope(new LoopStream(reader, () => clip.Id != preview.Id && (State.LoopAll || clip.Loop)).ToSampleProvider()));
            output.PlaybackStopped += (_, args) => dispatcher.BeginInvoke(new Action(() =>
            {
                var wasActive = voices.TryGetValue(id, out var current) && ReferenceEquals(current, voice);
                if (wasActive) voices.Remove(id);
                voice.Dispose();
                if (!disposed && wasActive && args.Exception is { } error) PlaybackError?.Invoke("Playback failed: " + error.Message);
            }));
            if (id != preview.Id)
                foreach (var playingId in voices.Keys.Where(key => key != preview.Id).ToArray()) Stop(playingId);
            voices.Add(id, voice);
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
            Loop = voice.Clip.Id != preview.Id && (State.LoopAll || voice.Clip.Loop)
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

