// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nordo.Core.Captions;
using Nordo.Core.Recording;

namespace Nordo.Replay;

internal static class Report
{
    private static readonly string[] Radios = ["UHF", "VHF", "GUARD"];

    /// <summary>How long the pilot waited, from the moments the app itself noticed.</summary>
    public static IEnumerable<string> Delays(IReadOnlyList<RecordedEvent> events)
    {
        var started = First(events.Where(e => e.Kind == "started"));
        var ended = First(events.Where(e => e.Kind == "ended"));
        var words = First(events.Where(e => e is { Kind: "caption", State: CaptionState.Partial or CaptionState.Final }));
        var final = First(events.Where(e => e is { Kind: "caption", State: CaptionState.Final }));
        if (Describe(started, words) is { } first) yield return $"First words after a call was noticed: {first}";
        if (Describe(ended, final) is { } last) yield return $"Finished caption after a call's end was noticed: {last}";
    }

    public static string Accuracy(List<Line> said, List<Line> captions, HashSet<string> callsigns)
    {
        var any = Score.Compare(Join(said), Join(captions), callsigns);
        var radios = Radios.Select(r => Score.Compare(Join(said.Where(l => l.Radio == r)), Join(captions.Where(l => l.Radio == r)), callsigns).All).ToList();
        var labelled = new Score.Tally(radios.Sum(r => r.Expected), radios.Sum(r => r.Correct));
        return $"callsigns {any.Callsigns}, digits {any.Digits}, both {any.All}. Invented: {any.ExtraCallsigns} callsigns, {any.ExtraDigits} digits."
            + (labelled.Expected > 0 ? $" On the right radio: {labelled}." : "");
    }

    // Full stops keep "three. Five" from being read as one number.
    private static string Join(IEnumerable<Line> lines) => string.Join(" . ", lines.Select(l => l.Text));

    private static Dictionary<long, double> First(IEnumerable<RecordedEvent> events) =>
        events.Where(e => e.Call is not null).GroupBy(e => e.Call!.Value).ToDictionary(g => g.Key, g => g.Min(e => e.At));

    private static string? Describe(Dictionary<long, double> from, Dictionary<long, double> to)
    {
        var waits = to.Where(t => from.ContainsKey(t.Key)).Select(t => t.Value - from[t.Key]).Order().ToList();
        return waits.Count == 0 ? null : $"{waits[waits.Count / 2]:0.00} s typically, {waits[(int)(waits.Count * 0.9)]:0.00} s for the slowest tenth.";
    }
}
