// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nordo.Core.Radio;

namespace Nordo.Core.Captions;

public enum CaptionState
{
    /// <summary>Someone is talking and there are no words yet.</summary>
    Receiving,
    /// <summary>Words so far, which may still change.</summary>
    Partial,
    Final,
    /// <summary>Someone spoke but it couldn't be made out. Shown, because a missing call is worse than an unclear one.</summary>
    NotUnderstood,
}

public enum Emphasis { None, OwnCallsign, Urgent }

public sealed record CaptionWord(string Text, Emphasis Emphasis = Emphasis.None);

public sealed record Caption(long Id, RadioName Radio, CaptionState State, IReadOnlyList<CaptionWord> Words, Speaker? Speaker = null, string? RadioLabel = null)
{
    /// <summary>Someone else talked on the same channel for part of it. Only some voice clients can tell.</summary>
    public bool SteppedOn { get; init; }

    public string Text => string.Join(' ', Words.Select(w => w.Text));
}
