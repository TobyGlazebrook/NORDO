// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Nordo.Core.Captions;

/// <summary>Picks out the words that matter most. It never changes what was heard.</summary>
public sealed class WordMarker(string? ownCallsign, IEnumerable<string> urgentWords)
{
    private static readonly HashSet<string> Numbers =
        ["zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "niner", "ten"];

    private readonly string? _own = Name(ownCallsign);
    private readonly HashSet<string> _urgent = urgentWords.Select(Normalise).Where(w => w.Length > 0).ToHashSet();

    public IReadOnlyList<CaptionWord> Mark(string text)
    {
        var result = new List<CaptionWord>();
        var afterOwn = false;
        foreach (var word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var plain = Normalise(word);
            // "Mako 5 1" is one callsign, so the numbers straight after the name belong to it. So does "Mako51".
            afterOwn = (_own is not null && plain.TrimEnd("0123456789".ToCharArray()) == _own)
                       || (afterOwn && (Numbers.Contains(plain) || (plain.Length is > 0 and <= 2 && plain.All(char.IsAsciiDigit))));
            var emphasis = afterOwn ? Emphasis.OwnCallsign : _urgent.Contains(plain) ? Emphasis.Urgent : Emphasis.None;
            result.Add(new CaptionWord(word, emphasis));
        }
        return result;
    }

    private static string? Name(string? callsign)
    {
        var name = Normalise(callsign ?? "").TrimEnd("0123456789".ToCharArray());
        return name.Length == 0 ? null : name;
    }

    private static string Normalise(string word) => new(word.ToLowerInvariant().Where(char.IsAsciiLetterOrDigit).ToArray());
}
