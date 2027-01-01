// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Text;
using System.Text.Json;

namespace Nordo.Core.Speech;

/// <summary>
/// Separates a bearing from a range when the model runs them together, as in "18025" for "180, 25".
/// It adds a comma where the speaker paused, and never changes a digit.
/// </summary>
internal static class NumberSpacing
{
    private const int Bearing = 3;

    /// <param name="json">The recogniser's result, which lists each piece of text and when it was said.</param>
    public static string ReadText(string json)
    {
        using var document = JsonDocument.Parse(json);
        if (!document.RootElement.TryGetProperty("tokens", out var tokens)) return "";
        var times = document.RootElement.TryGetProperty("timestamps", out var t) ? t.EnumerateArray().Select(x => x.GetDouble()).ToList() : [];
        return Join(tokens.EnumerateArray().Select(x => x.GetString() ?? "").ToList(), times);
    }

    internal static string Join(IReadOnlyList<string> pieces, IReadOnlyList<double> times)
    {
        var text = new StringBuilder();
        for (var i = 0; i < pieces.Count;)
        {
            var end = i;
            // A piece that starts with a space starts a new number.
            while (end < pieces.Count && IsDigits(end == i ? pieces[end].TrimStart() : pieces[end])) end++;
            if (end == i)
            {
                text.Append(pieces[i++]);
                continue;
            }
            var split = end <= times.Count && HoldsTwoNumbers(pieces, times, i, end);
            for (var at = i; at < end; at++)
            {
                if (split && at == i + Bearing) text.Append(", ");
                text.Append(pieces[at]);
            }
            i = end;
        }
        return text.ToString().Trim();
    }

    private static bool HoldsTwoNumbers(IReadOnlyList<string> pieces, IReadOnlyList<double> times, int start, int end)
    {
        var digits = pieces.Skip(start).Take(end - start).Select(p => p.Trim()).ToList();
        // Spoken one at a time, and too long to be anything else said on the radio except an altitude.
        if (digits.Count is not (5 or 6) || digits.Any(d => d.Length != 1)) return false;
        var number = string.Concat(digits);
        if (number.EndsWith("00", StringComparison.Ordinal) || int.Parse(number[..Bearing]) > 360) return false;

        double Gap(int i) => times[start + i] - times[start + i - 1];
        return Enumerable.Range(1, digits.Count - 1).All(i => i == Bearing || Gap(i) < Gap(Bearing));
    }

    private static bool IsDigits(string piece) => piece.Length > 0 && piece.All(char.IsAsciiDigit);
}
