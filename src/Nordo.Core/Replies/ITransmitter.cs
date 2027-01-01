// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nordo.Core.Bms;
using Nordo.Core.Radio;

namespace Nordo.Core.Replies;

/// <summary>A program with a transmit key that says when it's transmitting. <see cref="PushToTalkSender"/> does the rest.</summary>
public interface ITransmitter
{
    /// <summary>What to call the program.</summary>
    string Name { get; }

    /// <summary>What to call the window that must be in front, so the key doesn't go to another program.</summary>
    string Window { get; }
    bool InFront { get; }

    /// <summary>How long it can take to notice the key, and then to say so.</summary>
    TimeSpan AnswersWithin { get; }
    TimeSpan StopsWithin { get; }

    /// <summary>What to check if the key does nothing.</summary>
    string Advice { get; }

    /// <returns>The key to hold.</returns>
    /// <exception cref="ReplyRefusedException">It couldn't be transmitted now.</exception>
    KeyPress Check(RadioName radio);

    bool IsTransmitting(RadioName radio);

    /// <summary>Whether anyone, the pilot included, is talking on that radio.</summary>
    bool IsBusy(RadioName radio);

    /// <summary>For messages, such as "UHF".</summary>
    string RadioText(RadioName radio);

    string? RadioLabel(RadioName radio) => null;

    /// <summary>Where the pilot is talking now, or null if they aren't.</summary>
    Transmission? Transmitting { get; }

    /// <summary>Why NordoBMS couldn't tell when the pilot transmits. Null if it can.</summary>
    string? NotReady { get; }
}

/// <summary>Falcon BMS, which IVC and OpenFreq follow.</summary>
/// <param name="busy">Whether someone else is talking on that radio.</param>
public sealed class BmsTransmitter(BmsMemory memory, Func<bool> inFront, Func<RadioName, bool> busy) : ITransmitter
{
    public string Name => "BMS";
    public string Window => "BMS";
    public bool InFront => inFront();
    public TimeSpan AnswersWithin => TimeSpan.FromSeconds(1);
    public TimeSpan StopsWithin => TimeSpan.FromMilliseconds(500);
    public string Advice => "If BMS runs as administrator, NordoBMS must too.";

    private const string NoCockpit = "Replies only work in the cockpit.";

    public Transmission? Transmitting => memory.Cockpit()?.Radios.FirstOrDefault(r => r.Transmitting) is { } on ? new Transmission(on.Radio) : null;

    public string? NotReady => memory.Cockpit() is { InCockpit: true } ? null : NoCockpit;

    public KeyPress Check(RadioName radio)
    {
        if (radio is not (RadioName.Uhf or RadioName.Vhf)) throw new ReplyRefusedException("Replies can only go out on UHF or VHF.");
        if (memory.Cockpit() is not { InCockpit: true } cockpit) throw new ReplyRefusedException(NoCockpit);
        if (cockpit[radio] is not { On: true }) throw new ReplyRefusedException($"The {RadioText(radio)} radio is switched off.");
        if (cockpit.Radios.Any(r => r.Transmitting)) throw new ReplyRefusedException("You were already transmitting.");
        return FindKey(radio) ?? throw new ReplyRefusedException($"BMS has no key for transmitting on {RadioText(radio)}. Set one in BMS's controls.");
    }

    public bool IsTransmitting(RadioName radio) => memory.Cockpit()?[radio]?.Transmitting == true;

    public bool IsBusy(RadioName radio) => busy(radio) || memory.Cockpit()?.Radios.Any(r => r.Transmitting) == true;

    public string RadioText(RadioName radio) => radio == RadioName.Vhf ? "VHF" : "UHF";

    /// <summary>The key file can change whenever the pilot does, so it's read each time.</summary>
    private KeyPress? FindKey(RadioName radio)
    {
        try { return memory.KeyFile() is { } file ? KeyFile.TransmitKey(File.ReadLines(file), radio) : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }
}

/// <summary>SimpleRadio, which talks on whichever radio the pilot has selected, so the radio asked for doesn't matter.</summary>
/// <param name="key">SRS doesn't say which key it uses, or which of its profiles is in use, so the pilot tells NordoBMS.</param>
internal sealed class SrsTransmitter(SrsTransmissions srs, Func<KeyPress?> key, Func<bool> inFront) : ITransmitter
{
    public string Name => "SimpleRadio";
    public string Window => "DCS";
    public bool InFront => inFront();
    // It reports five times a second, and pilots can set a delay before and after talking.
    public TimeSpan AnswersWithin => TimeSpan.FromSeconds(1.5);
    public TimeSpan StopsWithin => TimeSpan.FromSeconds(1.5);
    public string Advice => "Check that the key on the Replies tab is SimpleRadio's Push To Talk key. If SimpleRadio runs as administrator, NordoBMS must too.";

    private const string Silent = "SimpleRadio isn't saying what it's doing. Connect it, and get into an aircraft. If that doesn't help, close any cockpit panel program.";

    public Transmission? Transmitting => srs.Now()?.Selected is { Transmitting: true } on ? new Transmission(RadioName.Unknown, on.Label) : null;

    public string? NotReady => srs.Now() is null ? Silent : null;

    public KeyPress Check(RadioName radio)
    {
        if (key() is not { } found) throw new ReplyRefusedException("NordoBMS doesn't know SimpleRadio's transmit key. Set it on the Replies tab.");
        if (srs.Now() is not { } now) throw new ReplyRefusedException(Silent);
        if (now.Selected is not { } selected) throw new ReplyRefusedException("No radio is selected in SimpleRadio.");
        if (!selected.CanTransmit) throw new ReplyRefusedException("The radio selected in SimpleRadio is off, or can only receive.");
        if (selected.Transmitting) throw new ReplyRefusedException("You were already transmitting.");
        return found;
    }

    public bool IsTransmitting(RadioName radio) => srs.Now()?.Selected is { Transmitting: true };

    public bool IsBusy(RadioName radio) => srs.Now() is { Selected: { } selected } now && (selected.Transmitting || now.Heard.Any(h => h.Label == selected.Label));

    public string RadioText(RadioName radio) => RadioLabel(radio) ?? "the radio";

    public string? RadioLabel(RadioName radio) => srs.Now()?.Selected?.Label;
}
