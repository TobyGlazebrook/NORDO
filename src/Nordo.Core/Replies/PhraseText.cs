// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Text.RegularExpressions;

namespace Nordo.Core.Replies;

/// <param name="Shown">What the overlay says, such as "bearing 040".</param>
/// <param name="Spoken">What the voice says, such as "bearing zero four zero".</param>
/// <param name="Missing">Placeholders that couldn't be filled. Don't send the phrase if there are any.</param>
public sealed record FilledPhrase(string Shown, string Spoken, IReadOnlyList<string> Missing)
{
    /// <summary>The same phrase in pieces, for matching the voice to the words on screen. Empty when both are the same.</summary>
    public IReadOnlyList<(string Shown, string Spoken)> Parts { get; init; } = [];

    /// <summary>How many characters of <see cref="Shown"/> cover this many of <see cref="Spoken"/>.</summary>
    internal int ShownBy(int spoken)
    {
        var shown = 0;
        foreach (var part in Parts.Count > 0 ? Parts : [(Shown, Spoken)])
        {
            if (spoken <= 0) break;
            // "040" is said as three words, but it's one on screen.
            shown += part.Shown == part.Spoken ? Math.Min(spoken, part.Shown.Length) : part.Shown.Length;
            spoken -= part.Spoken.Length;
        }
        return shown;
    }
}

/// <summary>Turns a phrase with placeholders into a finished sentence.</summary>
public static partial class PhraseText
{
    private static readonly string[] FromJet = ["fuel", "heading", "angels", "bullseye"];

    /// <summary>Whether it needs something that only BMS says about the jet.</summary>
    public static bool NeedsJet(string text) => Placeholder().Matches(text).Any(m => FromJet.Contains(m.Groups[1].Value));

    private static readonly string[] Digits = ["zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "niner"];

    /// <summary>Placeholders the pilot fills in from the menu, and how many digits each has.</summary>
    public static IReadOnlyDictionary<string, int> Picked { get; } = new Dictionary<string, int> { ["bearing"] = 3, ["range"] = 2, ["altitude"] = 2 };

    /// <summary>The picked placeholders in a phrase, in the order they're said.</summary>
    public static IReadOnlyList<string> ToPick(string text) =>
        Placeholder().Matches(text).Select(m => m.Groups[1].Value).Where(Picked.ContainsKey).Distinct().ToList();

    /// <param name="value">Gives the text for a placeholder, or null if it isn't known.</param>
    public static FilledPhrase Fill(string text, Func<string, string?> value)
    {
        var missing = new List<string>();
        var parts = new List<(string Shown, string Spoken)>();
        var at = 0;
        foreach (Match match in Placeholder().Matches(text))
        {
            if (match.Index > at) parts.Add((text[at..match.Index], text[at..match.Index]));
            at = match.Index + match.Length;
            var name = match.Groups[1].Value;
            if (value(name) is { Length: > 0 } found) parts.AddRange(Say(name, found));
            else
            {
                if (!missing.Contains(name)) missing.Add(name);
                parts.Add((match.Value, match.Value));
            }
        }
        if (at < text.Length) parts.Add((text[at..], text[at..]));
        return new FilledPhrase(string.Concat(parts.Select(p => p.Shown)), string.Concat(parts.Select(p => p.Spoken)), missing) { Parts = parts };
    }

    private static string Show(string name, string value) => name switch
    {
        "range" => TrimZeros(value),
        "altitude" => TrimZeros(value) + " thousand",
        _ => value,
    };

    private static (string Shown, string Spoken)[] Say(string name, string value) => name switch
    {
        // "Viper12" is said "Viper one two", and a bearing is said one digit at a time.
        "callsign" or "bearing" or "heading" => [(value, Spell(value))],
        "fuel" => [(value, Spell(value.Replace(".", " point ")))],
        // The distance is said as a number, unlike the bearing before it.
        "bullseye" => [(value[..3], Spell(value[..3])), (value[3..], value[3..])],
        _ => [(Show(name, value), Show(name, value))],
    };

    private static string Spell(string value) => string.Join(' ', value.SelectMany(c =>
            char.IsAsciiDigit(c) ? [" ", Digits[c - '0'], " "] : new[] { c.ToString() }).Aggregate("", (a, b) => a + b)
            .Split(' ', StringSplitOptions.RemoveEmptyEntries));

    private static string TrimZeros(string digits) => digits.TrimStart('0') is { Length: > 0 } trimmed ? trimmed : "0";

    [GeneratedRegex(@"\{([a-z]+)\}")]
    private static partial Regex Placeholder();
}
