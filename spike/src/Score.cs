// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Text.RegularExpressions;

namespace Nordo.Spike;

/// <summary>Scores the words that matter in a radio call: callsigns and digits.</summary>
internal static partial class Score
{
    private static readonly Dictionary<string, int> Units = new()
    {
        ["zero"] = 0, ["oh"] = 0, ["one"] = 1, ["two"] = 2, ["three"] = 3, ["tree"] = 3, ["four"] = 4, ["fower"] = 4,
        ["five"] = 5, ["fife"] = 5, ["six"] = 6, ["seven"] = 7, ["eight"] = 8, ["nine"] = 9, ["niner"] = 9,
        ["ten"] = 10, ["eleven"] = 11, ["twelve"] = 12, ["thirteen"] = 13, ["fourteen"] = 14, ["fifteen"] = 15,
        ["sixteen"] = 16, ["seventeen"] = 17, ["eighteen"] = 18, ["nineteen"] = 19,
    };

    private static readonly Dictionary<string, int> Tens = new()
    {
        ["twenty"] = 20, ["thirty"] = 30, ["forty"] = 40, ["fifty"] = 50,
        ["sixty"] = 60, ["seventy"] = 70, ["eighty"] = 80, ["ninety"] = 90,
    };

    public sealed record Result(int Expected, int Correct, int Extra)
    {
        public double Percent => Expected == 0 ? 0 : 100.0 * Correct / Expected;
    }

    public static HashSet<string> LoadCallsigns(string path) =>
        File.ReadLines(path).Select(l => l.Trim().ToLowerInvariant())
            .Where(l => l.Length > 0 && !l.StartsWith('#')).ToHashSet();

    public static Result Compare(string expected, string actual, HashSet<string> callsigns)
    {
        var want = KeyWords(expected, callsigns);
        var got = KeyWords(actual, callsigns);

        // Longest common subsequence: right words in the right order.
        var table = new int[want.Count + 1, got.Count + 1];
        for (var i = 1; i <= want.Count; i++)
            for (var j = 1; j <= got.Count; j++)
                table[i, j] = want[i - 1] == got[j - 1]
                    ? table[i - 1, j - 1] + 1
                    : Math.Max(table[i - 1, j], table[i, j - 1]);

        var correct = table[want.Count, got.Count];
        return new Result(want.Count, correct, got.Count - correct);
    }

    /// <summary>Reduces text to callsigns and single digits, so "two five", "25" and "twenty-five" all match.</summary>
    internal static List<string> KeyWords(string text, HashSet<string> callsigns)
    {
        // "20,000" and "20000" are the same number.
        var words = Word().Matches(ThousandsComma().Replace(text.ToLowerInvariant(), "")).Select(m => m.Value).ToList();
        var result = new List<string>();
        for (var i = 0; i < words.Count; i++)
        {
            var word = words[i];
            if (char.IsDigit(word[0]))
                AddDigits(result, word);
            else if (Tens.TryGetValue(word, out var tens))
            {
                if (i + 1 < words.Count && Units.TryGetValue(words[i + 1], out var unit) && unit is > 0 and < 10)
                {
                    tens += unit;
                    i++;
                }
                AddDigits(result, tens.ToString());
            }
            else if (Units.TryGetValue(word, out var value))
                AddDigits(result, value.ToString());
            else if (word is "hundred" or "thousand" && result.Count > 0)
                AddDigits(result, word == "hundred" ? "00" : "000");
            else if (callsigns.Contains(word))
                result.Add(word);
        }
        return result;
    }

    private static void AddDigits(List<string> result, string digits) => result.AddRange(digits.Select(d => d.ToString()));

    [GeneratedRegex(@"[0-9]+|[a-z]+")]
    private static partial Regex Word();

    [GeneratedRegex(@"(?<=\d),(?=\d{3}(?!\d))")]
    private static partial Regex ThousandsComma();
}
