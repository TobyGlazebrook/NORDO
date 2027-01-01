// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Nordo.Core.Radio;

/// <summary>Unknown is used when the voice client doesn't separate its radios, so nothing is guessed.</summary>
public enum RadioName { Unknown, Uhf, Vhf, Guard }

/// <param name="Id">Stays the same for as long as they're connected, even if the name changes.</param>
public sealed record Speaker(string Id, string Name);

/// <summary>Something that happened on the radio. Every call starts once, then either ends or is cancelled.</summary>
public abstract record RadioEvent(long CallId);

/// <param name="Speaker">Null when the voice client can't say who it is.</param>
/// <param name="RadioLabel">What to call the radio on screen, when the client has more to say than <paramref name="Radio"/>.</param>
public sealed record CallStarted(long CallId, RadioName Radio, Speaker? Speaker = null, string? RadioLabel = null) : RadioEvent(CallId)
{
    public bool SteppedOn { get; init; }
}

/// <summary>Someone else talked on the same channel for part of this call, so others may not have heard it.</summary>
public sealed record CallSteppedOn(long CallId) : RadioEvent(CallId);

/// <summary>The voice client has said, partway through a call, which radio it's on or who is talking.</summary>
public sealed record CallIdentified(long CallId, RadioName Radio, Speaker? Speaker, string? RadioLabel) : RadioEvent(CallId);

/// <param name="Audio">16 kHz mono, from the start of the call until now.</param>
public sealed record CallProgress(long CallId, float[] Audio) : RadioEvent(CallId);

/// <param name="Radio">May differ from <see cref="CallStarted.Radio"/>, because the whole call gives a surer answer.</param>
public sealed record CallEnded(long CallId, RadioName Radio, float[] Audio, Speaker? Speaker = null, string? RadioLabel = null) : RadioEvent(CallId)
{
    public bool SteppedOn { get; init; }
}

/// <summary>It turned out not to be speech, or was a copy of a call on another radio.</summary>
public sealed record CallCancelled(long CallId) : RadioEvent(CallId);
