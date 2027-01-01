// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Nordo.Core.Radio;

/// <summary>Unknown is used when the voice client doesn't separate its radios, so nothing is guessed.</summary>
public enum RadioName { Unknown, Uhf, Vhf, Guard }

/// <summary>Something that happened on the radio. Every call starts once, then either ends or is cancelled.</summary>
public abstract record RadioEvent(long CallId);

public sealed record CallStarted(long CallId, RadioName Radio) : RadioEvent(CallId);

/// <param name="Audio">16 kHz mono, from the start of the call until now.</param>
public sealed record CallProgress(long CallId, float[] Audio) : RadioEvent(CallId);

/// <param name="Radio">May differ from <see cref="CallStarted.Radio"/>, because the whole call gives a surer answer.</param>
public sealed record CallEnded(long CallId, RadioName Radio, float[] Audio) : RadioEvent(CallId);

/// <summary>It turned out not to be speech, or was a copy of a call on another radio.</summary>
public sealed record CallCancelled(long CallId) : RadioEvent(CallId);
