// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nordo.Core.Radio;

namespace Nordo.Core.Replies;

/// <summary>A button, and the one thing it does: a menu action, or a phrase on a radio.</summary>
public sealed record Bind(Button Button, ReplyAction? Action = null, string? Phrase = null, RadioName Radio = RadioName.Uhf);

public sealed record ReplySettings
{
    public bool Enabled { get; init; }
    public PhraseSet Phrases { get; init; } = PhraseSet.Starter;
    public IReadOnlyList<Bind> Binds { get; init; } = [];
    /// <summary>Null for the Windows default.</summary>
    public string? Voice { get; init; }
    /// <summary>From -10 to 10.</summary>
    public int Speed { get; init; }

    /// <summary>The virtual audio cable to play into. Null to look for one.</summary>
    public string? Cable { get; init; }

    /// <summary>SimpleRadio's transmit key, as a DirectInput key code. Null until the pilot says which it is.</summary>
    public int? SrsKey { get; init; }

    /// <summary>NordoBMS transmits as soon as a phrase is chosen. Otherwise it waits for the pilot to, and talks while they do.</summary>
    public bool PressesKey { get; init; }

    public ReplySettings Checked() => this with
    {
        Phrases = (Phrases ?? PhraseSet.Starter).Checked(),
        Binds = Checked(Binds),
        Speed = Math.Clamp(Speed, -10, 10),
        SrsKey = SrsKey is > 0 and <= 0xFF ? SrsKey : null,
    };

    internal static IReadOnlyList<Bind> Checked(IReadOnlyList<Bind>? binds) =>
        (binds ?? []).Where(b => b?.Button?.Id is { Length: > 0 } && (b.Action is not null || b.Phrase is not null)).DistinctBy(b => b.Button.Id).ToList();

    /// <summary>Gives the button this job. It stops doing anything else, and the job's old button stops doing it.</summary>
    public ReplySettings With(Bind bind) => this with { Binds = [.. Without(bind).Binds.Where(b => b.Button.Id != bind.Button.Id), bind] };

    public ReplySettings Without(Bind job) => this with { Binds = Binds.Where(b => !SameJob(b, job)).ToList() };

    private static bool SameJob(Bind a, Bind b) => a.Action == b.Action && a.Phrase == b.Phrase && (a.Action is not null || a.Radio == b.Radio);
}
