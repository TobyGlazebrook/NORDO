// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nordo.Core.Bms;
using Nordo.Core.Radio;

namespace Nordo.Core.Replies;

/// <summary>A reply that wasn't sent, with a reason written for the pilot.</summary>
public sealed class ReplyRefusedException(string message) : Exception(message);

public interface IAudioOutput
{
    /// <summary>Plays to the end, or until cancelled.</summary>
    /// <param name="audio">48 kHz mono.</param>
    Task PlayAsync(short[] audio, CancellationToken ct);
}

public interface IKeys
{
    /// <summary>Does anything slow first, so nothing comes between checking which window is in front and pressing the key.</summary>
    void Prepare();

    /// <summary>Holds the key down, and makes sure it comes up by then even if NordoBMS stops working.</summary>
    void Hold(KeyPress key, TimeSpan atMost);
    void Release(KeyPress key);
}

/// <summary>
/// Talks the way a pilot does: holds the transmit key and plays the reply into the voice client's microphone.
/// It always lets go of the key, and checks that the radio did too.
/// </summary>
public sealed class PushToTalkSender(ITransmitter transmitter, Func<IAudioOutput?> cable, IKeys keys) : IReplySender
{
    private static readonly TimeSpan LookEvery = TimeSpan.FromMilliseconds(20);
    // So the voice client doesn't cut off the first and last words.
    private static readonly TimeSpan Before = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan After = TimeSpan.FromMilliseconds(250);

    private string LostFocus => $"Another window came in front of {transmitter.Window}, so the reply was stopped.";

    public bool IsBusy(RadioName radio) => transmitter.IsBusy(radio);

    public string? RadioLabel(RadioName radio) => transmitter.RadioLabel(radio);

    public IHeldSender? Held { get; } = new HeldCableSender(transmitter, cable);

    /// <summary>Away from the caller's thread, because some of it waits for Windows.</summary>
    public Task<bool> SendAsync(RadioName radio, short[] audio, CancellationToken ct, Action? onStart = null) => Task.Run(() => SendNowAsync(radio, audio, ct, onStart), CancellationToken.None);

    private async Task<bool> SendNowAsync(RadioName radio, short[] audio, CancellationToken ct, Action? onStart)
    {
        var output = cable() ?? throw new ReplyRefusedException("There's no virtual audio cable. See the Replies tab.");
        var key = transmitter.Check(radio);
        keys.Prepare();
        if (!transmitter.InFront) throw new ReplyRefusedException($"{transmitter.Window} isn't the window in front. Click on it, then try again.");
        ct.ThrowIfCancellationRequested();

        var length = TimeSpan.FromSeconds(audio.Length / 48_000.0);
        try { await HoldAndPlayAsync(radio, key, output, audio, length, ct, onStart); }
        catch
        {
            await CheckStoppedAsync(radio);
            throw;
        }
        await CheckStoppedAsync(radio);
        return true;
    }

    private async Task HoldAndPlayAsync(RadioName radio, KeyPress key, IAudioOutput output, short[] audio, TimeSpan length, CancellationToken ct, Action? onStart)
    {
        try
        {
            keys.Hold(key, transmitter.AnswersWithin + Before + length + After);
            if (!await TransmittingAsync(radio, ct))
                throw new ReplyRefusedException($"{transmitter.Name} didn't start transmitting on {transmitter.RadioText(radio)}. {transmitter.Advice}");
            await WhileTransmittingAsync(stop => Task.Delay(Before, stop), radio, ct);
            onStart?.Invoke();
            await WhileTransmittingAsync(stop => output.PlayAsync(audio, stop), radio, ct);
            await WhileTransmittingAsync(stop => Task.Delay(After, stop), radio, ct);
        }
        finally { keys.Release(key); }
    }

    private async Task<bool> TransmittingAsync(RadioName radio, CancellationToken ct)
    {
        for (var waited = TimeSpan.Zero; waited < transmitter.AnswersWithin; waited += LookEvery)
        {
            if (!transmitter.InFront) throw new ReplyRefusedException(LostFocus);
            if (transmitter.IsTransmitting(radio)) return true;
            await Task.Delay(LookEvery, ct);
        }
        return false;
    }

    /// <summary>Stops as soon as the radio does, or another window takes the keyboard and so the held key.</summary>
    private async Task WhileTransmittingAsync(Func<CancellationToken, Task> work, RadioName radio, CancellationToken ct)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var working = work(stop.Token);
        while (await Task.WhenAny(working, Task.Delay(LookEvery, CancellationToken.None)) != working)
        {
            var focused = transmitter.InFront;
            if (focused && transmitter.IsTransmitting(radio)) continue;
            await stop.CancelAsync();
            await working.ContinueWith(_ => { }, TaskScheduler.Default);
            throw new ReplyRefusedException(focused ? $"{transmitter.Name} stopped transmitting partway through, so others heard only part of it." : LostFocus);
        }
        await working;
    }

    /// <summary>A game can miss the key coming up if it lost the keyboard, which would block the radio for everyone.</summary>
    private async Task CheckStoppedAsync(RadioName radio)
    {
        for (var waited = TimeSpan.Zero; waited < transmitter.StopsWithin; waited += LookEvery)
        {
            if (!transmitter.IsTransmitting(radio)) return;
            await Task.Delay(LookEvery);
        }
        throw new ReplyRefusedException($"{transmitter.Name} is still transmitting on {transmitter.RadioText(radio)}. If that isn't you, go to {transmitter.Window} and press your transmit key once.");
    }
}
