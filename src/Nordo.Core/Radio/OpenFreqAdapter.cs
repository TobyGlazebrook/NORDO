// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text.Json;
using Nordo.Core.Replies;

namespace Nordo.Core.Radio;

/// <summary>Speaks for the pilot on a radio.</summary>
public interface IReplySender
{
    /// <param name="audio">48 kHz mono.</param>
    /// <param name="onStart">Called when the voice begins.</param>
    /// <returns>Once it has been sent, or false if it couldn't be.</returns>
    Task<bool> SendAsync(RadioName radio, short[] audio, CancellationToken ct, Action? onStart = null);

    /// <summary>The way to talk while the pilot transmits. Null if there isn't one.</summary>
    IHeldSender? Held => null;

    /// <summary>Whether someone is talking on that radio now.</summary>
    bool IsBusy(RadioName radio);

    /// <summary>What to call the radio on screen, when there's more to say than its name.</summary>
    string? RadioLabel(RadioName radio) => null;
}

/// <summary>
/// Uses the companion link in a modified OpenFreq (see integrations/openfreq), which hands over each speaker
/// separately with their name. Overlapping calls stay apart, and replies need no virtual audio cable.
/// </summary>
public sealed class OpenFreqAdapter : IRadioAdapter, IReplySender, IHeldSender
{
    public const string PipeName = "OpenFreq.Companion";

    private const int ProtocolVersion = 1;
    private const int MaxMessageBytes = 4_000_000;
    private const int Rate = 48_000;

    // OpenFreq sends nothing between calls, so a speaker who goes quiet for this long has let go of the button.
    private static readonly TimeSpan SilentAfter = TimeSpan.FromMilliseconds(300);

    // People often clip the end of each other's calls, which loses nothing.
    private const int SteppedOnMs = 300;
    private const int StillTalkingMs = 100;

    // Each speaker takes a few megabytes, so forget those who haven't talked for a while.
    private static readonly TimeSpan ForgetAfter = TimeSpan.FromMinutes(1);

    private readonly Stream _pipe;
    private readonly string? _vadModel;
    private readonly ConcurrentDictionary<RadioName, long> _lastHeard = [];
    private readonly Dictionary<(string Peer, int Khz), Voice> _voices = [];
    private readonly ConcurrentDictionary<int, TaskCompletionSource<bool>> _replies = [];
    private readonly SemaphoreSlim _writing = new(1);
    private readonly object _gate = new();
    private int _lastReply;
    private volatile IReadOnlyList<CockpitRadio> _radios = [];
    // Null until OpenFreq says, which a link built before this was added never does.
    private volatile IReadOnlyList<int>? _transmitting;
    private int _overPilotMs; // Used only by the receiving thread.

    private OpenFreqAdapter(Stream pipe, string? vadModel)
    {
        _pipe = pipe;
        _vadModel = vadModel;
    }

    /// <param name="vadModel">Null to send replies without captioning anything.</param>
    /// <returns>Null when OpenFreq isn't running, or doesn't have the companion link.</returns>
    public static async Task<OpenFreqAdapter?> TryConnectAsync(string? vadModel, CancellationToken ct, string pipeName = PipeName)
    {
        // Only trust a pipe made by this same Windows user.
        var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try
        {
            await pipe.ConnectAsync(500, ct);
            return new OpenFreqAdapter(pipe, vadModel);
        }
        catch (Exception e)
        {
            await pipe.DisposeAsync();
            if (e is TimeoutException or IOException or UnauthorizedAccessException) return null;
            throw;
        }
    }

    /// <summary>In milliseconds. A test that sends sound faster than it was spoken needs its own, or a slow machine looks like a pause.</summary>
    internal Func<long> Now { get; set; } = () => Environment.TickCount64;

    public RadioCapabilities Capabilities =>
        RadioCapabilities.Captions | RadioCapabilities.RadioLabels | RadioCapabilities.SpeakerNames | RadioCapabilities.Replies;

    /// <summary>About once a second, on a background thread.</summary>
    public event Action<IReadOnlyList<CockpitRadio>>? RadiosChanged;

    /// <summary>Someone talked on the channel the pilot was transmitting on. Raised once for each transmission, on the receiving thread.</summary>
    public event Action<Transmission, Speaker?>? PilotSteppedOn;

    /// <summary>A key for one person on one radio, their sound as 48 kHz stereo, and their name. Raised on the receiving thread.</summary>
    public event Action<string, short[], string>? VoiceHeard;

    public void Run(Action<RadioEvent> onEvent, CancellationToken ct)
    {
        using var quiet = new Timer(_ => EndQuietVoices(), null, 100, 100);
        try
        {
            ReadAsync(onEvent, ct).GetAwaiter().GetResult();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (EndOfStreamException) { } // OpenFreq closed.
        catch (IOException) { }
        finally
        {
            lock (_gate)
            {
                foreach (var voice in _voices.Values)
                {
                    voice.Tracker.Flush();
                    voice.Tracker.Dispose();
                }
                _voices.Clear();
            }
            foreach (var reply in _replies.Values) reply.TrySetResult(false);
        }
    }

    public async Task<bool> SendAsync(RadioName radio, short[] audio, CancellationToken ct, Action? onStart = null)
    {
        return RadioId(radio) is { } name && await SendAsync(id => new { id, radio = name }, audio, ct, onStart);
    }

    public IHeldSender? Held => _transmitting is null ? null : this;

    string? IHeldSender.NotReady => null;

    public Transmission? Transmitting => _transmitting is [var khz, ..] ? On(khz) : null;

    private Transmission On(int khz) =>
        _radios.FirstOrDefault(r => r.On && r.Khz == khz) is { } radio ? new Transmission(radio.Radio) : new Transmission(RadioBand.Of(khz / 1000.0), RadioBand.Text(khz / 1000.0));

    async Task<bool> IHeldSender.SayAsync(short[] audio, Action onStart, CancellationToken ct)
    {
        for (var waited = TimeSpan.Zero; waited < HeldCableSender.Before; waited += TimeSpan.FromMilliseconds(20))
        {
            if (Transmitting is null) return false;
            await Task.Delay(20, ct);
        }
        if (Transmitting is null) return false;
        var sent = await SendAsync(id => new { id, whileTransmitting = true }, audio, ct, onStart);
        ct.ThrowIfCancellationRequested();
        return sent;
    }

    private async Task<bool> SendAsync(Func<int, object> describe, short[] audio, CancellationToken ct, Action? onStart)
    {
        var id = Interlocked.Increment(ref _lastReply);
        var done = _replies[id] = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            var header = JsonSerializer.SerializeToUtf8Bytes(describe(id));
            var message = new byte[4 + 1 + 2 + header.Length + audio.Length * 2];
            BinaryPrimitives.WriteInt32LittleEndian(message, message.Length - 4);
            message[4] = (byte)'R';
            BinaryPrimitives.WriteUInt16LittleEndian(message.AsSpan(5), (ushort)header.Length);
            header.CopyTo(message, 7);
            MemoryMarshal.AsBytes<short>(audio).CopyTo(message.AsSpan(7 + header.Length));
            await WriteAsync(message);
            onStart?.Invoke();

            await using var cancel = ct.Register(() => _ = WriteAsync([1, 0, 0, 0, (byte)'X']));
            // OpenFreq answers even when cancelled, once it has let go of the radio.
            return await done.Task.WaitAsync(TimeSpan.FromSeconds(audio.Length / Rate + 5), CancellationToken.None);
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or TimeoutException)
        {
            return false;
        }
        finally
        {
            _replies.TryRemove(id, out _);
        }
    }

    public bool IsBusy(RadioName radio) =>
        _lastHeard.TryGetValue(radio, out var at) && Now() - at < SilentAfter.TotalMilliseconds;

    public void Dispose() => _pipe.Dispose();

    private async Task WriteAsync(byte[] message)
    {
        await _writing.WaitAsync();
        try { await _pipe.WriteAsync(message); }
        catch (Exception e) when (e is IOException or ObjectDisposedException) { } // Reported by the read side.
        finally { _writing.Release(); }
    }

    private async Task ReadAsync(Action<RadioEvent> onEvent, CancellationToken ct)
    {
        var prefix = new byte[5];
        while (true)
        {
            await _pipe.ReadExactlyAsync(prefix, ct);
            var length = BinaryPrimitives.ReadInt32LittleEndian(prefix) - 1;
            if (length is < 0 or > MaxMessageBytes) throw new InvalidDataException("OpenFreq sent something NordoBMS can't read.");
            var payload = new byte[length];
            await _pipe.ReadExactlyAsync(payload, ct);

            switch ((char)prefix[4])
            {
                case 'S': ReadStatus(payload); break;
                case 'A': ReadVoice(payload, onEvent); break;
                case 'D': ReadReplyDone(payload); break;
                case 'T': ReadTransmitting(payload); break;
                case 'O': ReadOverPilot(payload); break;
            }
        }
    }

    private void ReadStatus(byte[] payload)
    {
        using var status = JsonDocument.Parse(payload);
        if (status.RootElement.GetProperty("version").GetInt32() != ProtocolVersion)
            throw new InvalidDataException("This version of OpenFreq doesn't match this version of NordoBMS.");
        _radios = status.RootElement.GetProperty("radios").EnumerateArray().Select(r => new CockpitRadio(
            ParseRadio(r.GetProperty("radio").GetString()), r.GetProperty("khz").GetInt32(),
            r.GetProperty("on").GetBoolean())).ToList();
        RadiosChanged?.Invoke(_radios);
    }

    private void ReadTransmitting(byte[] payload)
    {
        using var on = JsonDocument.Parse(payload);
        var now = on.RootElement.GetProperty("khz").EnumerateArray().Select(k => k.GetInt32()).ToList();
        if (_transmitting?.SequenceEqual(now) != true) _overPilotMs = 0;
        _transmitting = now;
    }

    /// <summary>With radio effects on, OpenFreq doesn't pass on what it receives on the channel the pilot is using. It says only that it did.</summary>
    private void ReadOverPilot(byte[] payload)
    {
        using var over = JsonDocument.Parse(payload);
        var from = over.RootElement;
        OverPilot(from.GetProperty("khz").GetInt32(), from.GetProperty("ms").GetInt32(), from.GetProperty("peer").GetString() ?? "", Text(from, "name"));
    }

    private void OverPilot(int khz, int ms, string peer, string? name)
    {
        if (_transmitting?.Contains(khz) != true) return;
        var before = _overPilotMs;
        _overPilotMs += ms;
        if (before < SteppedOnMs && _overPilotMs >= SteppedOnMs) PilotSteppedOn?.Invoke(On(khz), name is { Length: > 0 } ? new Speaker(peer, name) : null);
    }

    private void ReadReplyDone(byte[] payload)
    {
        using var done = JsonDocument.Parse(payload);
        if (_replies.TryGetValue(done.RootElement.GetProperty("id").GetInt32(), out var reply))
            reply.TrySetResult(done.RootElement.GetProperty("sent").GetBoolean());
    }

    private void ReadVoice(byte[] payload, Action<RadioEvent> onEvent)
    {
        var headerLength = BinaryPrimitives.ReadUInt16LittleEndian(payload);
        using var header = JsonDocument.Parse(payload.AsMemory(2, headerLength));
        var peer = header.RootElement.GetProperty("peer").GetString() ?? "";
        var khz = header.RootElement.GetProperty("khz").GetInt32();
        var radio = ParseRadio(Text(header.RootElement, "radio"));
        _lastHeard[radio] = Now();
        var mono = MemoryMarshal.Cast<byte, short>(payload.AsSpan(2 + headerLength));
        var ms = mono.Length * 1000 / Rate;
        OverPilot(khz, ms, peer, Text(header.RootElement, "name"));
        if (_vadModel is null) return;

        lock (_gate)
        {
            if (!_voices.TryGetValue((peer, khz), out var voice))
            {
                voice = new Voice();
                voice.Tracker = new CallTracker(_vadModel, StereoLayout.Mixed, e => onEvent(voice.Label(e)));
                _voices[(peer, khz)] = voice;
            }
            // In GCI mode there are no cockpit radios, only frequencies.
            (voice.Radio, voice.RadioLabel) = radio != RadioName.Unknown ? (radio, null) : (RadioBand.Of(khz / 1000.0), RadioBand.Text(khz / 1000.0));
            // Sound that OpenFreq made up to cover a lost packet has no name, so keep the one we know.
            if (Text(header.RootElement, "name") is { Length: > 0 } name) voice.Speaker = new Speaker(peer, name);
            voice.LastHeard = Now();
            voice.Talking = true;
            // The signals collide whether or not anyone is speaking at that moment, so count the time they're both transmitting.
            if (_transmitting?.Contains(khz) == true || _voices.Any(v => v.Key.Khz == khz && v.Key.Peer != peer && v.Value.Talking && voice.LastHeard - v.Value.LastHeard <= StillTalkingMs))
            {
                var already = voice.SteppedOn;
                voice.OverlapMs += ms;
                if (!already && voice.SteppedOn && voice.Live is { } live) onEvent(new CallSteppedOn(live));
            }
            Accept((peer, khz), voice, Stereo(mono));
        }
    }

    /// <summary>Lets the speech detector hear the silence that OpenFreq doesn't send, so each call ends.</summary>
    private void EndQuietVoices()
    {
        lock (_gate)
        {
            foreach (var (key, voice) in _voices.ToList())
            {
                var quietFor = TimeSpan.FromMilliseconds(Now() - voice.LastHeard);
                if (voice.Talking && quietFor >= SilentAfter)
                {
                    voice.Talking = false;
                    Accept(key, voice, new short[Rate * 2]);
                    voice.OverlapMs = 0;
                }
                else if (quietFor >= ForgetAfter)
                {
                    voice.Tracker.Dispose();
                    _voices.Remove(key);
                }
            }
        }
    }

    private void Accept((string Peer, int Khz) key, Voice voice, short[] stereo)
    {
        // Two people can have the same name.
        VoiceHeard?.Invoke($"{key.Peer} {key.Khz} {voice.Radio}", stereo, $"{voice.Speaker?.Name ?? "Unknown"} on {voice.Radio}");
        voice.Tracker.Accept(stereo);
    }

    private static short[] Stereo(ReadOnlySpan<short> mono)
    {
        var stereo = new short[mono.Length * 2];
        for (var i = 0; i < mono.Length; i++) stereo[i * 2] = stereo[i * 2 + 1] = mono[i];
        return stereo;
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static RadioName ParseRadio(string? radio) => radio switch
    {
        "Radio1" => RadioName.Uhf,
        "Radio2" => RadioName.Vhf,
        "Guard" => RadioName.Guard,
        _ => RadioName.Unknown,
    };

    private static string? RadioId(RadioName radio) => radio switch
    {
        RadioName.Uhf => "Radio1",
        RadioName.Vhf => "Radio2",
        RadioName.Guard => "Guard",
        _ => null,
    };

    /// <summary>One person on one frequency.</summary>
    private sealed class Voice
    {
        public CallTracker Tracker { get; set; } = null!;
        public RadioName Radio { get; set; }
        public string? RadioLabel { get; set; }
        public Speaker? Speaker { get; set; }
        public long LastHeard { get; set; }
        public bool Talking { get; set; }

        /// <summary>The call being followed, if there is one.</summary>
        public long? Live { get; private set; }

        /// <summary>How long someone else has transmitted on the same channel, since the last call ended.</summary>
        public int OverlapMs { get; set; }
        public bool SteppedOn => OverlapMs >= SteppedOnMs;

        public RadioEvent Label(RadioEvent radioEvent)
        {
            switch (radioEvent)
            {
                case CallStarted started:
                    Live = started.CallId;
                    return started with { Radio = Radio, Speaker = Speaker, RadioLabel = RadioLabel, SteppedOn = SteppedOn };
                case CallEnded ended:
                    var steppedOn = SteppedOn;
                    (Live, OverlapMs) = (null, 0);
                    return ended with { Radio = Radio, Speaker = Speaker, RadioLabel = RadioLabel, SteppedOn = steppedOn };
                case CallCancelled:
                    Live = null;
                    return radioEvent;
                default:
                    return radioEvent;
            }
        }
    }
}
