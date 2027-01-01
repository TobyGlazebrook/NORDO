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
    /// <summary>Holds the key down, and makes sure it comes up by then even if NordoBMS stops working.</summary>
    void Hold(KeyPress key, TimeSpan atMost);
    void Release(KeyPress key);
}

/// <summary>
/// Talks the way a pilot does: holds BMS's transmit key and plays the reply into the voice client's microphone.
/// Works with any voice client that follows BMS's radios.
/// </summary>
/// <param name="inFront">Whether BMS has the keyboard. Otherwise the key would go to another program.</param>
/// <param name="busy">Whether someone else is talking on that radio.</param>
public sealed class PushToTalkSender(BmsMemory memory, Func<IAudioOutput?> cable, IKeys keys, Func<bool> inFront, Func<RadioName, bool> busy) : IReplySender
{
    private static readonly TimeSpan LookEvery = TimeSpan.FromMilliseconds(20);
    private static readonly TimeSpan BmsAnswersWithin = TimeSpan.FromSeconds(1);
    // So the voice client doesn't cut off the first and last words.
    private static readonly TimeSpan Before = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan After = TimeSpan.FromMilliseconds(250);

    public bool IsBusy(RadioName radio) => busy(radio) || memory.Cockpit()?.Radios.Any(r => r.Transmitting) == true;

    public async Task<bool> SendAsync(RadioName radio, short[] audio, CancellationToken ct)
    {
        var name = radio == RadioName.Vhf ? "VHF" : "UHF";
        if (radio is not (RadioName.Uhf or RadioName.Vhf)) throw new ReplyRefusedException("Replies can only go out on UHF or VHF.");
        var output = cable() ?? throw new ReplyRefusedException("There's no virtual audio cable. See the Replies tab.");
        if (memory.Cockpit() is not { InCockpit: true } cockpit) throw new ReplyRefusedException("Replies only work in the cockpit.");
        if (cockpit[radio] is not { On: true }) throw new ReplyRefusedException($"The {name} radio is switched off.");
        if (cockpit.Radios.Any(r => r.Transmitting)) throw new ReplyRefusedException("You were already transmitting.");
        var key = FindKey(radio) ?? throw new ReplyRefusedException($"BMS has no key for transmitting on {name}. Set one in BMS's controls.");
        if (!inFront()) throw new ReplyRefusedException("BMS isn't the window in front. Click on it, then try again.");
        ct.ThrowIfCancellationRequested();

        var length = TimeSpan.FromSeconds(audio.Length / 48_000.0);
        try
        {
            keys.Hold(key, BmsAnswersWithin + Before + length + After);
            if (!await TransmittingAsync(radio, ct))
                throw new ReplyRefusedException($"BMS didn't start transmitting on {name}. If BMS runs as administrator, NordoBMS must too.");
            await Task.Delay(Before, ct);
            await PlayWhileTransmittingAsync(output, audio, radio, ct);
            await Task.Delay(After, ct);
            return true;
        }
        finally { keys.Release(key); }
    }

    /// <summary>The key file can change whenever the pilot does, so it's read each time.</summary>
    private KeyPress? FindKey(RadioName radio)
    {
        try { return memory.KeyFile() is { } file ? KeyFile.TransmitKey(File.ReadLines(file), radio) : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    private async Task<bool> TransmittingAsync(RadioName radio, CancellationToken ct)
    {
        for (var waited = TimeSpan.Zero; waited < BmsAnswersWithin; waited += LookEvery)
        {
            if (memory.Cockpit()?[radio]?.Transmitting == true) return true;
            await Task.Delay(LookEvery, ct);
        }
        return false;
    }

    private async Task PlayWhileTransmittingAsync(IAudioOutput output, short[] audio, RadioName radio, CancellationToken ct)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var playing = output.PlayAsync(audio, stop.Token);
        while (await Task.WhenAny(playing, Task.Delay(LookEvery, CancellationToken.None)) != playing)
        {
            if (memory.Cockpit()?[radio]?.Transmitting == true) continue;
            await stop.CancelAsync();
            await playing.ContinueWith(_ => { }, TaskScheduler.Default);
            throw new ReplyRefusedException("BMS stopped transmitting partway through, so others heard only part of it.");
        }
        await playing;
    }
}
