// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Nordo.Core.Replies;

/// <param name="Start">When the voice begins it.</param>
/// <param name="End">Where it ends in the spoken text, as a count of characters.</param>
public readonly record struct SpokenWord(TimeSpan Start, int End);

/// <param name="Audio">48 kHz mono.</param>
/// <param name="Words">When each word is said. Empty if the voice doesn't know.</param>
public sealed record Speech(short[] Audio, IReadOnlyList<SpokenWord> Words)
{
    public TimeSpan Length => TimeSpan.FromSeconds(Audio.Length / 48_000.0);

    /// <summary>Follows the voice from now, until it ends or is stopped.</summary>
    /// <param name="onWord">How much of what's shown has been started, and how much of it has been finished.</param>
    internal async Task FollowAsync(FilledPhrase phrase, Action<int, int> onWord, CancellationToken ct)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var finished = 0;
        foreach (var word in Words.Count > 0 ? Words : Estimate(phrase.Spoken))
        {
            if (word.Start - clock.Elapsed is { Ticks: > 0 } wait) await Task.Delay(wait, ct).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if (ct.IsCancellationRequested) return;
            var started = phrase.ShownBy(word.End);
            onWord(started, finished);
            finished = started;
        }
    }

    /// <summary>As if every letter took as long.</summary>
    private IReadOnlyList<SpokenWord> Estimate(string spoken)
    {
        var words = new List<SpokenWord>();
        for (var at = 0; at < spoken.Length;)
        {
            var end = spoken.IndexOf(' ', at);
            if (end < 0) end = spoken.Length;
            if (end > at) words.Add(new SpokenWord(Length * ((double)at / spoken.Length), end));
            at = end + 1;
        }
        return words;
    }
}
