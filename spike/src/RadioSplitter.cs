// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using SherpaOnnx;

namespace Nordo.Spike;

internal enum Radio { Uhf, Vhf, Centre }

/// <param name="Audio">Includes a short lead-in from before <paramref name="Start"/>.</param>
/// <param name="Separation">Level difference between the two ears in dB. Small means the radios are not separated.</param>
internal sealed record Call(Radio Radio, float[] Audio, double Start, double End, double Separation, double WaitedMs)
{
    public double Seconds => End - Start;
}

/// <summary>
/// Finds radio calls in stereo audio and works out which radio each came from.
/// With IVC's "offset = 2", UHF is on the left, VHF on the right and Guard in the centre.
/// </summary>
internal sealed class RadioSplitter : IDisposable
{
    private const int Rate = 16_000;
    private const int HistorySeconds = 60;
    // Speech is often detected late, which cuts off the callsign, so each call starts this much earlier.
    private const int LeadIn = Rate / 2;

    // Above this left/right similarity, both ears carry the same call rather than two separate ones.
    private const double SameCall = 0.6;
    // A centred call is near-identical in both ears. Two calls bleeding into each other are only fairly alike.
    private const double Centred = 0.9;
    // Below this level difference, a call shared by both ears counts as centred.
    private const double CentredDb = 3;

    private readonly Channel _left;
    private readonly Channel _right;
    private readonly Action<Call> _onCall;
    private readonly LeakRemover? _leakRemover;

    public RadioSplitter(string vadModel, Action<Call> onCall, double? leak = null)
    {
        _left = new Channel(vadModel);
        _right = new Channel(vadModel);
        _onCall = onCall;
        if (leak is { } decibels) _leakRemover = new LeakRemover(decibels);
    }

    public void Accept(short[] stereo)
    {
        if (_leakRemover is not null) stereo = _leakRemover.Process(stereo);
        // Small steps keep the two ears in step and the timing honest, however large the block.
        const int step = 960 * 2;
        for (var at = 0; at < stereo.Length; at += step)
        {
            var part = stereo.AsSpan(at, Math.Min(step, stereo.Length - at));
            _left.Accept(part, 0);
            _right.Accept(part, 1);
            Emit();
        }
    }

    public void Flush()
    {
        _left.Vad.Flush();
        _right.Vad.Flush();
        Emit();
    }

    public void Dispose()
    {
        _left.Vad.Dispose();
        _right.Vad.Dispose();
    }

    private void Emit()
    {
        Emit(_left, _right, isLeft: true);
        Emit(_right, _left, isLeft: false);
    }

    private void Emit(Channel own, Channel other, bool isLeft)
    {
        while (!own.Vad.IsEmpty())
        {
            var segment = own.Vad.Front();
            own.Vad.Pop();

            var start = (long)segment.Start;
            var opposite = other.Read(start, segment.Samples.Length);
            var separation = Decibels(Rms(segment.Samples) / Math.Max(Rms(opposite), 1e-6));

            var radio = isLeft ? Radio.Uhf : Radio.Vhf;
            var similarity = Similarity(segment.Samples, opposite);
            if (similarity >= Centred && Math.Abs(separation) < CentredDb)
            {
                // The same centred call appears in both ears, so report it once.
                if (!isLeft) continue;
                radio = Radio.Centre;
            }
            else if (similarity >= SameCall && separation <= -CentredDb)
            {
                // This is bleed from a call on the other radio, which reports it itself.
                continue;
            }

            var end = start + segment.Samples.Length;
            // Stop at the previous call, so its last words aren't captioned twice.
            var from = Math.Max(start - LeadIn, own.LastEnd);
            own.LastEnd = end;
            _onCall(new Call(radio, own.Read(from, (int)(end - from)), start / (double)Rate, end / (double)Rate,
                Math.Abs(separation), (own.Total - end) * 1000.0 / Rate));
        }
    }

    private static double Rms(float[] samples)
    {
        var sum = 0.0;
        foreach (var s in samples) sum += s * s;
        return samples.Length == 0 ? 0 : Math.Sqrt(sum / samples.Length);
    }

    private static double Decibels(double ratio) => 20 * Math.Log10(Math.Max(ratio, 1e-6));

    /// <summary>Peak normalised correlation within 1 ms, so a small delay between the ears doesn't hide a match.</summary>
    private static double Similarity(float[] a, float[] b)
    {
        var scale = Rms(a) * Rms(b) * a.Length;
        if (scale < 1e-9) return 0;
        var best = 0.0;
        for (var lag = -16; lag <= 16; lag++)
        {
            var sum = 0.0;
            for (var i = Math.Max(0, -lag); i < Math.Min(a.Length, b.Length - lag); i++)
                sum += a[i] * b[i + lag];
            best = Math.Max(best, Math.Abs(sum) / scale);
        }
        return best;
    }

    private sealed class Channel
    {
        private readonly Downsampler _downsampler = new();
        private readonly float[] _history = new float[Rate * HistorySeconds];
        private readonly List<float> _buffer = [];

        public Channel(string model)
        {
            var config = new VadModelConfig { SampleRate = Rate };
            config.SileroVad.Model = model;
            config.SileroVad.Threshold = 0.5f;
            config.SileroVad.MinSilenceDuration = 0.4f;
            config.SileroVad.MinSpeechDuration = 0.15f;
            config.SileroVad.MaxSpeechDuration = 20f;
            config.SileroVad.WindowSize = 512;
            Vad = new VoiceActivityDetector(config, HistorySeconds);
        }

        public VoiceActivityDetector Vad { get; }
        public long Total { get; private set; }
        public long LastEnd { get; set; }

        public void Accept(ReadOnlySpan<short> stereo, int channel)
        {
            var mono = new float[stereo.Length / 2];
            for (var i = 0; i < mono.Length; i++) mono[i] = stereo[i * 2 + channel] / 32768f;

            _buffer.Clear();
            _downsampler.Process(mono, _buffer);
            foreach (var sample in _buffer) _history[Total++ % _history.Length] = sample;
            Vad.AcceptWaveform([.. _buffer]);
        }

        public float[] Read(long start, int count)
        {
            var result = new float[count];
            var oldest = Math.Max(0, Total - _history.Length);
            for (var i = 0; i < count; i++)
            {
                var at = start + i;
                if (at >= oldest && at < Total) result[i] = _history[at % _history.Length];
            }
            return result;
        }
    }
}
