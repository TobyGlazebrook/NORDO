// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nordo.Core.Audio;
using SherpaOnnx;

namespace Nordo.Core.Radio;

/// <summary>
/// Follows calls as they happen: announces them as soon as speech is detected, hands out the audio so far while
/// they last, and decides which radio they came from.
/// </summary>
internal sealed class CallTracker : IDisposable
{
    private const int Rate = 16_000;
    private const int HistorySeconds = 60;
    // Speech is often detected late, which cuts off the callsign, so each call starts this much earlier.
    private const int LeadIn = Rate / 2;
    private const int Trailing = Rate; // Long enough for one ear to notice a call has ended after the other does.
    private const int FirstProgress = Rate / 2;
    private const int ProgressEvery = Rate;

    // Above this left/right similarity, both ears carry the same call rather than two separate ones.
    private const double SameCall = 0.6;
    // A centred call is near-identical in both ears. Two calls bleeding into each other are only fairly alike.
    private const double Centred = 0.9;
    private const double CentredDb = 3;
    private const double Silent = 0.001; // -60 dB. IVC's quietest speech is about -50.

    private readonly Ear[] _ears;
    private readonly StereoLayout _layout;
    private readonly RadioName _centred; // What a call heard equally in both ears is called.
    private readonly LeakRemover? _leakRemover;
    private readonly Action<RadioEvent> _onEvent;
    // Shared, so calls from another speaker or an earlier session can't be taken for the same one.
    private static long s_lastId;

    public CallTracker(string vadModel, StereoLayout layout, Action<RadioEvent> onEvent)
    {
        _layout = layout;
        _centred = layout.CentredIsGuard ? RadioName.Guard : RadioName.Unknown;
        _onEvent = onEvent;
        if (layout is { Separated: true, LeakDecibels: { } leak }) _leakRemover = new LeakRemover(leak);
        var left = new Ear(vadModel, layout.Swapped ? RadioName.Vhf : RadioName.Uhf);
        _ears = layout.Separated
            ? [left, new Ear(vadModel, layout.Swapped ? RadioName.Uhf : RadioName.Vhf)]
            : [left];
    }

    public void Accept(short[] stereo)
    {
        if (_leakRemover is not null) stereo = _leakRemover.Process(stereo);

        // Small steps keep the two ears in step and the timing honest, however large the block.
        const int step = 960 * 2;
        for (var at = 0; at < stereo.Length; at += step)
        {
            var part = stereo.AsSpan(at, Math.Min(step, stereo.Length - at));
            for (var i = 0; i < _ears.Length; i++) _ears[i].Accept(part, _layout.Separated ? i : null);
            Update();
        }
    }

    public void Flush()
    {
        foreach (var ear in _ears) ear.Vad.Flush();
        Update();
    }

    public void Dispose()
    {
        foreach (var ear in _ears) ear.Vad.Dispose();
    }

    private void Update()
    {
        foreach (var ear in _ears)
        {
            while (!ear.Vad.IsEmpty())
            {
                var segment = ear.Vad.Front();
                ear.Vad.Pop();
                End(ear, segment.Start, segment.Start + segment.Samples.Length);
            }

            if (!ear.Vad.IsSpeechDetected()) Cancel(ear);
            else if (ear.Live is null) Start(ear);
            else if (ear.Total >= ear.Live.NextProgress)
            {
                ear.Live.NextProgress = ear.Total + ProgressEvery;
                _onEvent(new CallProgress(ear.Live.Id, ear.Read(ear.Live.From, ear.Total)));
            }
        }
    }

    private void Start(Ear ear)
    {
        // Judge the radio on the last moment of sound. If it's a copy of a call in the other ear, keep checking,
        // because a separate call may still start underneath it.
        if (Rms(ear.Read(ear.Total - Rate / 4, ear.Total)) < Silent) return; // A call that's ending has nothing left to compare.
        var radio = Identify(ear, ear.Total - Rate / 4, ear.Total);
        if (radio is null) return;
        // The other ear is already showing this call, or has just finished it.
        if (radio == _centred && Other(ear) is { } other && (other.Live?.Radio == _centred || ear.Total - other.LastCentredEnd < Trailing)) return;

        ear.Live = new LiveCall(Interlocked.Increment(ref s_lastId), radio.Value, Math.Max(ear.Total - Rate / 4 - LeadIn, ear.LastEnd), ear.Total + FirstProgress);
        _onEvent(new CallStarted(ear.Live.Id, radio.Value));
    }

    private void End(Ear ear, long start, long end)
    {
        var from = Math.Max(start - LeadIn, ear.LastEnd);
        ear.LastEnd = end;

        var radio = Identify(ear, start, end);
        // A centred call plays in both ears, so whichever ear finishes first reports it.
        var repeated = radio == _centred && Other(ear) is { } other && start < other.LastCentredEnd && end > other.LastCentredStart;
        if (radio is null || repeated)
        {
            Cancel(ear);
            return;
        }

        if (radio == _centred) (ear.LastCentredStart, ear.LastCentredEnd) = (start, end);
        // If the other ear was showing this call, carry on with its caption.
        if (radio == _centred && ear.Live is null && Other(ear) is { Live: { } shown } showing && shown.Radio == _centred)
            (ear.Live, showing.Live) = (shown, null);
        if (ear.Live is null)
        {
            ear.Live = new LiveCall(Interlocked.Increment(ref s_lastId), radio.Value, from, long.MaxValue);
            _onEvent(new CallStarted(ear.Live.Id, radio.Value));
        }
        _onEvent(new CallEnded(ear.Live.Id, radio.Value, ear.Read(from, end)));
        ear.Live = null;
    }

    private void Cancel(Ear ear)
    {
        if (ear.Live is null) return;
        _onEvent(new CallCancelled(ear.Live.Id));
        ear.Live = null;
    }

    private Ear? Other(Ear ear) => _ears.Length < 2 ? null : ear == _ears[0] ? _ears[1] : _ears[0];

    /// <returns>Null when this is only a copy of a call on the other radio, which reports it itself.</returns>
    private RadioName? Identify(Ear ear, long start, long end)
    {
        if (Other(ear) is not { } other) return RadioName.Unknown;

        var own = ear.Read(start, end);
        var opposite = other.Read(start, end);
        var louderBy = 20 * Math.Log10(Math.Max(Rms(own) / Math.Max(Rms(opposite), 1e-6), 1e-6));
        var similarity = Similarity(own, opposite);
        if (similarity >= Centred && Math.Abs(louderBy) < CentredDb) return _centred;
        if (similarity >= SameCall && louderBy <= -CentredDb) return null;
        return ear.Radio;
    }

    private static double Rms(float[] samples)
    {
        var sum = 0.0;
        foreach (var s in samples) sum += s * s;
        return samples.Length == 0 ? 0 : Math.Sqrt(sum / samples.Length);
    }

    /// <summary>Peak normalised correlation within 1 ms, so a small delay between the ears doesn't hide a match.</summary>
    private static double Similarity(float[] a, float[] b)
    {
        var scale = Rms(a) * Rms(b) * a.Length;
        if (scale < 1e-9) return 0;
        var best = 0.0;
        for (var lag = -16; lag <= 16; lag++)
        {
            var sum = 0.0;
            for (var i = Math.Max(0, -lag); i < Math.Min(a.Length, b.Length - lag); i++) sum += a[i] * b[i + lag];
            best = Math.Max(best, Math.Abs(sum) / scale);
        }
        return best;
    }

    private sealed class LiveCall(long id, RadioName radio, long from, long nextProgress)
    {
        public long Id { get; } = id;
        public RadioName Radio { get; } = radio;
        public long From { get; } = from;
        public long NextProgress { get; set; } = nextProgress;
    }

    private sealed class Ear
    {
        private readonly Downsampler _downsampler = new();
        private readonly float[] _history = new float[Rate * HistorySeconds];
        private readonly List<float> _buffer = [];

        public Ear(string vadModel, RadioName radio)
        {
            Radio = radio;
            var config = new VadModelConfig { SampleRate = Rate };
            config.SileroVad.Model = vadModel;
            config.SileroVad.Threshold = 0.5f;
            config.SileroVad.MinSilenceDuration = 0.4f;
            config.SileroVad.MinSpeechDuration = 0.15f;
            config.SileroVad.MaxSpeechDuration = 20f;
            config.SileroVad.WindowSize = 512;
            Vad = new VoiceActivityDetector(config, HistorySeconds);
        }

        public RadioName Radio { get; }
        public VoiceActivityDetector Vad { get; }
        public LiveCall? Live { get; set; }
        public long Total { get; private set; }
        public long LastEnd { get; set; }
        public long LastCentredStart { get; set; }
        public long LastCentredEnd { get; set; } = -Trailing;

        /// <param name="channel">Null mixes both channels together.</param>
        public void Accept(ReadOnlySpan<short> stereo, int? channel)
        {
            var mono = new float[stereo.Length / 2];
            for (var i = 0; i < mono.Length; i++)
                mono[i] = channel is { } c ? stereo[i * 2 + c] / 32768f : (stereo[i * 2] + stereo[i * 2 + 1]) / 65536f;

            _buffer.Clear();
            _downsampler.Process(mono, _buffer);
            foreach (var sample in _buffer) _history[Total++ % _history.Length] = sample;
            Vad.AcceptWaveform([.. _buffer]);
        }

        public float[] Read(long from, long to)
        {
            from = Math.Max(from, Math.Max(0, Total - _history.Length));
            to = Math.Min(to, Total);
            var result = new float[Math.Max(0, to - from)];
            for (var i = 0; i < result.Length; i++) result[i] = _history[(from + i) % _history.Length];
            return result;
        }
    }
}
