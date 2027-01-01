// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Text;
using System.Text.RegularExpressions;

namespace Nordo.Core.Bms;

/// <summary>What Falcon BMS wrote when the pilot pressed Print on the briefing screen.</summary>
/// <param name="Printed">As written in the file, for showing how old it is.</param>
/// <param name="Flight">The pilot's own flight, such as "Mako5".</param>
/// <param name="Callsigns">The package, tanker and AWACS, in lower case without flight numbers.</param>
/// <param name="Flights">The same with their flight numbers, such as "mako5".</param>
public sealed partial record Briefing(string Printed, string? Flight, IReadOnlyList<string> Callsigns, IReadOnlyList<string> Flights)
{
    private const string Start = "BRIEFING RECORD generated at ";

    // Airbase names in the comm ladder have no flight number, so they are left out.
    private static readonly string[] Sections = ["Package Elements:", "Comm Ladder:", "Support:"];

    // Latin-1 accepts any byte. BMS writes a legacy encoding, but callsigns are plain ASCII.
    public static Briefing Load(string path) => Parse(File.ReadAllText(path, Encoding.Latin1));

    public static Briefing Parse(string text)
    {
        // BMS can be set to append, so the newest briefing is the last one.
        var start = text.LastIndexOf(Start, StringComparison.Ordinal);
        if (start < 0)
            throw new InvalidDataException("This isn't a BMS text briefing. Turn HTML briefings off in BMS and press Print again.");

        var lines = text[(start + Start.Length)..].Split('\n').Select(l => l.TrimEnd()).ToList();
        string? section = null, flight = null;
        var callsigns = new List<string>();
        var flights = new List<string>();
        foreach (var line in lines.Skip(1))
        {
            // Headings start at the edge of the page; everything under them is indented.
            if (line.Length > 0 && !char.IsWhiteSpace(line[0]))
            {
                section = line;
                continue;
            }

            if (flight is null && section == "Mission Overview:")
                flight = OwnFlight().Match(line) is { Success: true } own ? own.Groups[1].Value : null;

            if (section is null || !Sections.Any(section.StartsWith)) continue;
            // The callsign is in the first column, or the second in the comm ladder.
            foreach (var field in line.Split('\t', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Take(2))
            {
                if (Callsign().Match(field) is not { Success: true } match) continue;
                var name = match.Groups[1].Value.ToLowerInvariant();
                if (!callsigns.Contains(name)) callsigns.Add(name);
                if (!flights.Contains(name + match.Groups[2].Value)) flights.Add(name + match.Groups[2].Value);
                break;
            }
        }

        if (callsigns.Count == 0)
            throw new InvalidDataException("No callsigns were found in the briefing. Its layout may have changed.");
        return new Briefing(lines[0].TrimEnd('.'), flight, callsigns, flights);
    }

    // "Mako5 (OCA STRIKE)"
    [GeneratedRegex(@"^\s*([A-Za-z]+\d+)\s*\(")]
    private static partial Regex OwnFlight();

    // "Mako5", "Copper3 (TCN: 057Y)" or "Sentry6 (AWACS):"
    [GeneratedRegex(@"^([A-Za-z]+)(\d+)(\s*\([^)]*\))?:?$")]
    private static partial Regex Callsign();
}
