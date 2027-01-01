// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Channels;
using Nordo.Core.Audio;
using Nordo.Core.Captions;
using Nordo.Core.Radio;
using Nordo.Core.Replies;

namespace Nordo.Core.Recording;

/// <summary>What one sound file holds, and what the speech model was told when it was captioned.</summary>
public sealed record RecordedSession(StereoLayout Layout, IReadOnlyList<string> Callsigns, string? OwnCallsign, IReadOnlyList<string> UrgentWords);

/// <summary>A line of the events file. Only what matters to each kind is filled in.</summary>
/// <param name="At">Seconds since the recording started.</param>
/// <param name="Kind">session, sound, started, ended, caption, removed, radio, reply or lost.</param>
/// <param name="File">For a "sound", the file where someone started talking again after a gap.</param>
/// <param name="Position">How many seconds into that file.</param>
public sealed record RecordedEvent(double At, string Kind, string? File = null, double? Position = null, long? Call = null, RadioName? Radio = null, CaptionState? State = null,
    string? Text = null, string? Speaker = null, bool? On = null, double? Decibels = null, bool? Transmitting = null, RecordedSession? Session = null);

/// <summary>
/// Saves radio sound, captions and timings to this PC, to find out how good captions really are. It does nothing
/// until the pilot starts it, and it's never on when the app starts.
/// </summary>
/// <remarks>Everything is written on one background thread, so a slow disk can't hold up captions.</remarks>
public sealed class TestRecorder(TimeSpan? limit = null) : IDisposable
{
    public const string EventsFile = "events.jsonl";
    public const string WordsFile = "words.txt";

    internal const string NotChecked = "# NOT CHECKED YET:";

    private static readonly TimeSpan CheckEvery = TimeSpan.FromSeconds(10);
    private const long SpareToStart = 1_000_000_000;
    private const long SpareToCarryOn = 500_000_000; // BMS and captions need some too.
    // About a minute of sound. If the disk is that far behind, losing some beats running out of memory.
    private const int MaxWaiting = 6_000;

    internal static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private readonly TimeSpan _limit = limit ?? TimeSpan.FromHours(3);
    private readonly Lock _gate = new();
    private RecordedSession? _session;
    private Writer? _writer;

    /// <summary>Raised on a background thread when it starts or stops, with what went wrong if it stopped by itself.</summary>
    public event Action<string?>? Changed;

    public bool IsRecording => _writer is not null;

    /// <summary>Where the current or last recording is.</summary>
    public string? Folder { get; private set; }

    /// <param name="parent">A new folder is made inside this one.</param>
    /// <exception cref="IOException">The folder can't be made, or the disk is nearly full.</exception>
    public void Start(string parent)
    {
        lock (_gate)
        {
            if (_writer is not null) return;
            Directory.CreateDirectory(parent);
            if (Spare(parent) < SpareToStart) throw new IOException("The disk is nearly full.");
            var folder = Path.Combine(parent, $"{DateTime.Now:yyyy-MM-dd HH-mm-ss}");
            for (var again = 2; Directory.Exists(folder); again++) folder = Path.Combine(parent, $"{DateTime.Now:yyyy-MM-dd HH-mm-ss} ({again})");
            Directory.CreateDirectory(folder);
            _writer = new Writer(folder, _limit, Ended);
            Folder = folder;
            if (_session is { } session) _writer.Add(new RecordedEvent(0, "session", Session: session));
        }
        Changed?.Invoke(null);
    }

    /// <summary>Waits until everything has been written.</summary>
    public async Task StopAsync()
    {
        Writer? writer;
        lock (_gate) (writer, _writer) = (_writer, null);
        if (writer is null) return;
        var problem = await writer.FinishAsync().ConfigureAwait(false); // Not inside Invoke, which skips it when nobody is listening.
        Changed?.Invoke(problem);
    }

    private static long Spare(string folder) => new DriveInfo(Path.GetFullPath(folder)).AvailableFreeSpace;

    public void Dispose() => StopAsync().GetAwaiter().GetResult();

    /// <summary>Remembered even when not recording, in case recording starts partway through.</summary>
    internal void SetSession(RecordedSession session)
    {
        lock (_gate) _session = session;
        Add(new RecordedEvent(0, "session", Session: session));
    }

    /// <param name="source">Each has its own file.</param>
    /// <param name="name">Who it is, if that's not the source.</param>
    internal void AddAudio(string source, short[] stereo, string? name = null) => _writer?.AddAudio(source, stereo, name ?? source);

    internal void Add(RadioEvent radioEvent)
    {
        if (!IsRecording) return;
        if (radioEvent is CallStarted started) Add(new RecordedEvent(0, "started", Call: started.CallId, Radio: started.Radio, Speaker: started.Speaker?.Name));
        else if (radioEvent is CallSteppedOn stepped) Add(new RecordedEvent(0, "steppedOn", Call: stepped.CallId));
        else if (radioEvent is CallEnded ended) Add(new RecordedEvent(0, "ended", Call: ended.CallId, Radio: ended.Radio, Speaker: ended.Speaker?.Name));
    }

    internal void Add(Caption caption)
    {
        if (caption.State != CaptionState.Receiving)
            Add(new RecordedEvent(0, "caption", Call: caption.Id, Radio: caption.Radio, State: caption.State, Text: caption.Text, Speaker: caption.Speaker?.Name));
    }

    internal void AddRemoved(long id) => Add(new RecordedEvent(0, "removed", Call: id));

    internal void Add(CockpitRadio radio) =>
        Add(new RecordedEvent(0, "radio", Radio: radio.Radio, On: radio.On, Decibels: radio.Decibels, Transmitting: radio.Transmitting));

    /// <summary>What was said isn't saved, only when.</summary>
    public void Add(ReplyUpdate reply) => Add(new RecordedEvent(0, "reply", Call: reply.Id, Radio: reply.Radio, Text: reply.State.ToString()));

    private void Add(RecordedEvent entry) => _writer?.Add(entry);

    private void Ended(Writer writer, string problem)
    {
        lock (_gate)
        {
            if (_writer != writer) return;
            _writer = null;
        }
        Changed?.Invoke(problem);
    }

    /// <summary>What the pilot saw, for correcting into what was really said. In the order the calls started.</summary>
    internal static string Words(IEnumerable<RecordedEvent> events)
    {
        var started = new Dictionary<long, double>();
        var calls = new List<(double At, string Line)>();
        foreach (var entry in events)
        {
            if (entry is { Kind: "started", Call: { } call }) started.TryAdd(call, entry.At);
            else if (entry is { Kind: "caption", State: CaptionState.Final or CaptionState.NotUnderstood, Call: { } shown, Radio: { } radio })
                calls.Add((started.GetValueOrDefault(shown, entry.At), $"{radio.ToString().ToUpperInvariant()}: {entry.Text}"));
        }
        return Instructions + string.Concat(calls.OrderBy(c => c.At).Select(c => c.Line + Environment.NewLine));
    }

    private const string Instructions = $"""
        # These are the captions NordoBMS showed. To measure them, listen to the sound files and change each line
        # to what was really said. Add any calls that are missing, in order, and delete any that nobody said.
        {NotChecked} delete this line once every call is right.

        """;

    private sealed class Sound(string name, WavWriter file)
    {
        public string Name => name;
        public WavWriter File => file;
        public double Seconds { get; set; }
        public double LastAt { get; set; } = double.MinValue;
    }

    private sealed class Writer
    {
        // Seconds without sound that mean a file has fallen behind the clock.
        private const double Gap = 0.25;

        private readonly string _folder;
        private readonly TimeSpan _limit;
        private readonly Action<Writer, string> _ended;
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private readonly Channel<(RecordedEvent Event, string? Source, short[]? Audio)> _waiting =
            Channel.CreateBounded<(RecordedEvent, string?, short[]?)>(new BoundedChannelOptions(MaxWaiting) { SingleReader = true });
        private readonly Dictionary<string, Sound> _sounds = [];
        private readonly List<RecordedEvent> _calls = [];
        private readonly Timer _check;
        private readonly Task<string?> _writing;
        private volatile string? _stopping;
        private int _files;
        private int _lost;

        public Writer(string folder, TimeSpan limit, Action<Writer, string> ended)
        {
            (_folder, _limit, _ended) = (folder, limit, ended);
            var events = new StreamWriter(Path.Combine(folder, EventsFile)) { AutoFlush = true };
            // On a timer, so it stops even when nobody is talking.
            var every = limit < CheckEvery ? limit : CheckEvery;
            _check = new Timer(_ => Check(), null, every, every);
            _writing = Task.Run(() => WriteAsync(events));
        }

        public void Add(RecordedEvent entry) => Keep((entry with { At = Now }, null, null));

        public void AddAudio(string source, short[] stereo, string name) => Keep((new RecordedEvent(Now, "sound", Speaker: name), source, stereo));

        private void Keep((RecordedEvent, string?, short[]?) item)
        {
            if (!_waiting.Writer.TryWrite(item)) Interlocked.Increment(ref _lost);
        }

        /// <returns>What went wrong, if anything did.</returns>
        public Task<string?> FinishAsync()
        {
            _waiting.Writer.TryComplete();
            return _writing;
        }

        private double Now => Math.Round(_clock.Elapsed.TotalSeconds, 3);

        private void Check()
        {
            if (_clock.Elapsed >= _limit) _stopping = "Recording stopped, because it reached its time limit. What it has is saved.";
            else if (NearlyFull()) _stopping = "Recording stopped, because the disk is nearly full. What it has is saved.";
            else return;
            _waiting.Writer.TryComplete();
        }

        private bool NearlyFull()
        {
            try { return Spare(_folder) < SpareToCarryOn; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; } // Writing will find out.
        }

        private async Task<string?> WriteAsync(StreamWriter events)
        {
            string? problem = null;
            try
            {
                await using (events)
                {
                    await foreach (var (entry, source, audio) in _waiting.Reader.ReadAllAsync())
                    {
                        if (source is not null) WriteSound(events, entry, source, audio!);
                        else
                        {
                            // A new session can have a different layout, so its sound goes in new files.
                            if (entry.Kind == "session") CloseSounds();
                            if (entry.Kind is "started" or "caption" && entry.State != CaptionState.Partial) _calls.Add(entry);
                            Write(events, entry);
                        }
                    }
                    if (_lost > 0) Write(events, new RecordedEvent(Now, "lost", Text: $"{_lost} pieces, because the disk was too slow"));
                }
                CloseSounds();
                await File.WriteAllTextAsync(Path.Combine(_folder, WordsFile), Words(_calls));
                problem = _stopping;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                problem = $"Recording stopped. {e.Message}";
            }
            finally
            {
                await _check.DisposeAsync();
                _waiting.Writer.TryComplete();
                try { CloseSounds(); }
                catch (IOException) { } // Only reached after an error that's being reported.
            }
            if (problem is not null) _ended(this, problem);
            return problem;
        }

        private void WriteSound(StreamWriter events, RecordedEvent entry, string source, short[] audio)
        {
            if (!_sounds.TryGetValue(source, out var sound))
            {
                // Numbered, because a pilot's name might not be a valid file name.
                var name = $"audio-{++_files}.wav";
                _sounds[source] = sound = new Sound(name, new WavWriter(Path.Combine(_folder, name)));
            }
            if (entry.At - sound.LastAt > Gap) Write(events, entry with { File = sound.Name, Position = Math.Round(sound.Seconds, 3) });
            sound.LastAt = entry.At;
            sound.Seconds += audio.Length / 96_000.0;
            sound.File.Write(audio);
        }

        private void CloseSounds()
        {
            while (_sounds.Count > 0)
            {
                var (source, sound) = _sounds.First();
                _sounds.Remove(source); // First, so a failure can't close it twice.
                sound.File.Dispose();
            }
        }

        private static void Write(StreamWriter events, RecordedEvent entry) => events.WriteLine(JsonSerializer.Serialize(entry, Json));
    }
}
