// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nordo.Core.Audio;

namespace Nordo.Core.Radio;

/// <summary>What the current voice client can offer. Settings and the wizard hide the rest.</summary>
[Flags]
public enum RadioCapabilities { None = 0, Captions = 1, RadioLabels = 2, SpeakerNames = 4, Replies = 8 }

/// <summary>Turns a voice client into radio events. Nothing below this knows which client is running.</summary>
public interface IRadioAdapter : IDisposable
{
    RadioCapabilities Capabilities { get; }

    /// <summary>Blocks until cancelled, or until the audio ends.</summary>
    void Run(Action<RadioEvent> onEvent, CancellationToken ct);
}

/// <summary>How a client places its radios between the two ears.</summary>
/// <param name="Separated">False when every radio plays in both ears.</param>
/// <param name="Swapped">True when UHF is on the right.</param>
/// <param name="LeakDecibels">How much quieter a call is in the wrong ear. Null when there is no leak to remove.</param>
/// <param name="CentredIsGuard">False when a call in both ears could be something else, so it isn't given a name.</param>
public sealed record StereoLayout(bool Separated, bool Swapped = false, double? LeakDecibels = null, bool CentredIsGuard = true)
{
    public static readonly StereoLayout Mixed = new(false);

    /// <summary>Measured on a real recording: IVC's "offset" leaves each call 5.3 dB quieter in the other ear.</summary>
    public const double IvcLeak = 5.3;
}

/// <summary>Works with any voice client, by listening to what its process plays.</summary>
public sealed class GenericAdapter(IAudioSource source, string vadModel, StereoLayout layout) : IRadioAdapter
{
    public RadioCapabilities Capabilities =>
        RadioCapabilities.Captions | (layout.Separated ? RadioCapabilities.RadioLabels : 0);

    /// <summary>When the sound behind the current event arrived, in milliseconds. A busy PC may get to it much later.</summary>
    internal long HeardAt { get; private set; }

    public void Run(Action<RadioEvent> onEvent, CancellationToken ct)
    {
        using var tracker = new CallTracker(vadModel, layout, onEvent);
        // Process on another thread, so nothing delays the capture loop and drops audio.
        using var blocks = new System.Collections.Concurrent.BlockingCollection<(short[] Sound, long At)>();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var processing = Task.Factory.StartNew(() =>
        {
            try
            {
                foreach (var (sound, at) in blocks.GetConsumingEnumerable())
                {
                    HeardAt = at;
                    tracker.Accept(sound);
                }
                tracker.Flush();
            }
            catch
            {
                stop.Cancel(); // Don't keep listening with nothing being captioned.
                throw;
            }
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

        try
        {
            source.Run(sound => blocks.Add((sound, Environment.TickCount64)), stop.Token);
        }
        finally
        {
            blocks.CompleteAdding();
            processing.GetAwaiter().GetResult();
        }
    }

    public void Dispose() => source.Dispose();
}
