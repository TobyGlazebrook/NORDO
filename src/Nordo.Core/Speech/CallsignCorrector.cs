// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Text.RegularExpressions;

namespace Nordo.Core.Speech;

/// <summary>
/// Puts right a callsign that was nearly heard, as in "Moko 5-1" for "Mako 5-1". A wrong callsign is worse than a
/// misspelt one, so the word must sound like the callsign and be followed by that flight's own number, and the
/// result is marked: "Mako? 5-1". It can still be wrong when a flight that isn't in the list sounds like one that is.
/// </summary>
public sealed partial class CallsignCorrector
{
    /// <summary>How different a word can sound, as a share of the callsign's length. At 0.25, "Taco 3-1" became "Mako 3-1" in testing.</summary>
    internal double Limit { get; init; } = 0.2;

    // Said before a number all the time, so never a misheard callsign.
    private static readonly HashSet<string> Radio =
        ["angels", "bandit", "bandits", "bogey", "bogeys", "contact", "flight", "for", "fox", "group", "groups", "heading", "magnum", "miles", "rifle", "runway", "spike", "splash", "tally", "two", "to", "tower", "visual"];

    private static readonly string[] Digits = ["zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine"];

    // Consonants made in the same part of the mouth, which radios blur together.
    private static readonly string[] Alike = ["pb", "tdT", "kg", "fvT", "szSCj", "mn", "lr", "wv"];

    private readonly List<(string Name, string Sound, char Number)> _flights;
    private readonly HashSet<string> _known;

    /// <param name="callsigns">Those with a flight number, such as "Mako5", can be corrected to. The rest are only left alone.</param>
    public CallsignCorrector(IEnumerable<string> callsigns)
    {
        var flights = callsigns.Select(c => Flight().Match(c.Trim())).Where(m => m.Success).ToList();
        _known = flights.Select(m => m.Groups["name"].Value.ToLowerInvariant()).ToHashSet();
        _flights = flights.Where(m => m.Groups["number"].Success).Select(m => (Name: Capital(m.Groups["name"].Value), Number: m.Groups["number"].Value[0]))
            .Distinct().Select(f => (f.Name, Sound(f.Name), f.Number)).ToList();
    }

    /// <summary>The name without its number: "Mako" for "Mako5" or "Mako 5-1". Null if it isn't a callsign.</summary>
    public static string? Name(string callsign) => Flight().Match(callsign.Trim()) is { Success: true } match ? match.Groups["name"].Value : null;

    public string Correct(string text) => _flights.Count == 0 ? text : Spoken().Replace(text, match =>
    {
        var word = match.Groups["word"].Value;
        if (Radio.Contains(word.ToLowerInvariant()) || _known.Contains(word.ToLowerInvariant()) || Number(match.Groups["first"].Value) is not { } number) return match.Value;

        var sound = Sound(word);
        var near = _flights.Where(f => f.Number == number).Where(f => StartsAlike(sound, f.Sound)).Select(f => (f.Name, Distance: Distance(sound, f.Sound) / f.Sound.Length))
            .Where(f => f.Distance <= Limit).OrderBy(f => f.Distance).ToList();
        // Two that fit equally well is a guess.
        if (near.Count == 0 || (near.Count > 1 && near[1].Distance - near[0].Distance < 0.1)) return match.Value;
        return near[0].Name + "?" + match.Value[word.Length..];
    });

    private static char? Number(string word)
    {
        if (char.IsAsciiDigit(word[0])) return word[0];
        var digit = Array.IndexOf(Digits, word.ToLowerInvariant());
        return digit < 0 ? null : (char)('0' + digit);
    }

    private static string Capital(string name) => char.ToUpperInvariant(name[0]) + name[1..].ToLowerInvariant();

    /// <summary>Roughly how a word is said: one capital or lower-case letter for each sound.</summary>
    internal static string Sound(string word)
    {
        var sound = word.ToLowerInvariant();
        foreach (var (from, to) in Spellings) sound = Regex.Replace(sound, from, to);
        return sound;
    }

    private static readonly (string, string)[] Spellings =
    [
        ("ph", "f"), ("tch|ch", "C"), ("sh", "S"), ("th", "T"), ("^kn", "n"), ("^wr", "r"), ("^y", "Y"), ("gh", ""), ("ck|q", "k"), ("c(?=[eiy])", "s"), ("c", "k"),
        ("x", "ks"), ("(?<=[a-zA-Z]{2})e$", ""), ("(.)\\1", "$1"), ("[aeiouy]+", "a"), ("(?<=.)h", ""),
    ];

    /// <summary>Edit distance, where vowels and similar consonants count for less.</summary>
    private static double Distance(string heard, string name)
    {
        var table = new double[heard.Length + 1, name.Length + 1];
        for (var i = 1; i <= heard.Length; i++) table[i, 0] = table[i - 1, 0] + Skip(heard[i - 1]);
        for (var j = 1; j <= name.Length; j++) table[0, j] = table[0, j - 1] + Skip(name[j - 1]);
        for (var i = 1; i <= heard.Length; i++)
            for (var j = 1; j <= name.Length; j++)
                table[i, j] = Math.Min(table[i - 1, j - 1] + Swap(heard[i - 1], name[j - 1]),
                    Math.Min(table[i - 1, j] + Skip(heard[i - 1]), table[i, j - 1] + Skip(name[j - 1])));
        return table[heard.Length, name.Length];
    }

    // "Gambler" and "Rambler" are different flights, but a radio often loses a first sound or turns it into a breath.
    private static bool StartsAlike(string heard, string name) =>
        heard[0] is 'a' or 'h' || name[0] is 'a' or 'h' || Swap(heard[0], name[0]) < 1;

    private static double Skip(char sound) => sound == 'a' ? 0.5 : sound is 'h' or 'r' or 'l' ? 0.6 : 1;

    private static double Swap(char a, char b) =>
        a == b ? 0 : a == 'a' || b == 'a' ? 1.5 : Alike.Any(s => s.Contains(a) && s.Contains(b)) ? 0.5 : 1;

    [GeneratedRegex(@"^(?<name>[A-Za-z][A-Za-z -]*?)[ -]*(?<number>[1-9])?[\d -]*$")]
    private static partial Regex Flight();

    // A flight number, perhaps with an aircraft's number after it, but not a bearing, height or longer number.
    [GeneratedRegex(@"\b(?<word>[A-Za-z]{2,}?) ?(?:(?<first>[1-9])[- ]?\d?(?![\d,]*\d)|(?<first>one|two|three|four|five|six|seven|eight|nine)\b(?:[- ](?:one|two|three|four|[1-4]))?)(?!,?[- ]?(?:\d|(?:zero|one|two|three|four|five|six|seven|eight|niner?|ten|eleven|twelve|[a-z]+teen|[a-z]+ty|hundred|thousand)\b))", RegexOptions.IgnoreCase)]
    private static partial Regex Spoken();
}
