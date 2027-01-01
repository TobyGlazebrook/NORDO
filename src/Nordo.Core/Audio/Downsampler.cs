// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Nordo.Core.Audio;

/// <summary>Streaming 48 kHz to 16 kHz converter for one channel: low-pass filter, then keep every third sample.</summary>
internal sealed class Downsampler
{
    private const int Factor = 3;
    private const int Taps = 63;
    private static readonly float[] Kernel = BuildKernel();

    private readonly float[] _history = new float[Taps];
    private int _position;
    private int _phase;

    public void Process(ReadOnlySpan<float> input, List<float> output)
    {
        foreach (var sample in input)
        {
            _history[_position] = sample;
            _position = (_position + 1) % Taps;
            if (++_phase < Factor) continue;
            _phase = 0;

            var sum = 0f;
            for (var i = 0; i < Taps; i++)
                sum += Kernel[i] * _history[(_position + i) % Taps];
            output.Add(sum);
        }
    }

    private static float[] BuildKernel()
    {
        const double cutoff = 7_200.0 / 48_000.0;
        var kernel = new float[Taps];
        var total = 0.0;
        for (var i = 0; i < Taps; i++)
        {
            var x = i - (Taps - 1) / 2.0;
            var sinc = x == 0 ? 2 * cutoff : Math.Sin(2 * Math.PI * cutoff * x) / (Math.PI * x);
            var window = 0.54 - 0.46 * Math.Cos(2 * Math.PI * i / (Taps - 1));
            kernel[i] = (float)(sinc * window);
            total += kernel[i];
        }
        for (var i = 0; i < Taps; i++) kernel[i] /= (float)total;
        return kernel;
    }
}
