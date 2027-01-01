// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nordo.Core.Radio;

namespace Nordo.Core.Replies;

/// <param name="Label">What to call the radio, when there's more to say than its name.</param>
public sealed record Transmission(RadioName Radio, string? Label = null);

/// <summary>Talks while the pilot holds their own transmit key, so they choose the radio and can stop at any moment.</summary>
public interface IHeldSender
{
    /// <summary>Why it couldn't tell when the pilot transmits. Null if it can.</summary>
    string? NotReady { get; }

    /// <summary>Where the pilot is transmitting now, or null if they aren't.</summary>
    Transmission? Transmitting { get; }

    /// <summary>Call it once they're transmitting.</summary>
    /// <param name="audio">48 kHz mono.</param>
    /// <param name="onStart">Called when the voice begins, which it doesn't if they let go at once.</param>
    /// <returns>Whether they held on until the end.</returns>
    Task<bool> SayAsync(short[] audio, Action onStart, CancellationToken ct);
}

/// <summary>Plays into the voice client's microphone. It never presses a key, so it can't leave a radio transmitting.</summary>
internal sealed class HeldCableSender(ITransmitter transmitter, Func<IAudioOutput?> cable) : IHeldSender
{
    private static readonly TimeSpan LookEvery = TimeSpan.FromMilliseconds(20);
    // So the voice client doesn't cut off the first and last words.
    internal static readonly TimeSpan Before = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan After = TimeSpan.FromMilliseconds(250);

    public string? NotReady => transmitter.NotReady ?? (cable() is null ? "There's no virtual audio cable. See the Replies tab." : null);

    public Transmission? Transmitting => transmitter.Transmitting;

    /// <summary>Away from the caller's thread, because some of it waits for Windows.</summary>
    public Task<bool> SayAsync(short[] audio, Action onStart, CancellationToken ct) => Task.Run(async () =>
    {
        var output = cable() ?? throw new ReplyRefusedException("The virtual audio cable was disconnected.");
        if (!await WhileTransmittingAsync(stop => Task.Delay(Before, stop), ct)) return false;
        onStart();
        if (!await WhileTransmittingAsync(stop => output.PlayAsync(audio, stop), ct)) return false;
        await WhileTransmittingAsync(stop => Task.Delay(After, stop), ct); // It has all been said, so letting go now is fine.
        return true;
    }, CancellationToken.None);

    private async Task<bool> WhileTransmittingAsync(Func<CancellationToken, Task> work, CancellationToken ct)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var working = work(stop.Token);
        while (await Task.WhenAny(working, Task.Delay(LookEvery, CancellationToken.None)) != working)
        {
            if (transmitter.Transmitting is not null) continue;
            await stop.CancelAsync();
            await working.ContinueWith(_ => { }, TaskScheduler.Default);
            return false;
        }
        await working;
        return true;
    }
}
