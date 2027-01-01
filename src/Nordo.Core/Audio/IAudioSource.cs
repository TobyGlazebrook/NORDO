// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nordo.Core.Recording;

namespace Nordo.Core.Audio;

/// <summary>Somewhere 48 kHz stereo 16-bit audio comes from: a running voice client, or a recording in tests.</summary>
public interface IAudioSource : IDisposable
{
    /// <summary>Blocks until cancelled or finished, passing interleaved samples to <paramref name="onAudio"/>.</summary>
    void Run(Action<short[]> onAudio, CancellationToken ct);
}

/// <summary>Passes sound through, giving a copy to the test recorder.</summary>
internal sealed class RecordedSource(IAudioSource source, TestRecorder recorder) : IAudioSource
{
    public void Run(Action<short[]> onAudio, CancellationToken ct) => source.Run(samples =>
    {
        recorder.AddAudio("Voice client", samples);
        onAudio(samples);
    }, ct);

    public void Dispose() => source.Dispose();
}

/// <summary>Plays samples as fast as they can be processed.</summary>
public sealed class RecordedAudio(short[] samples) : IAudioSource
{
    public void Run(Action<short[]> onAudio, CancellationToken ct)
    {
        const int block = 960 * 2;
        for (var at = 0; at < samples.Length && !ct.IsCancellationRequested; at += block)
            onAudio(samples[at..Math.Min(at + block, samples.Length)]);
    }

    public void Dispose() { }
}
