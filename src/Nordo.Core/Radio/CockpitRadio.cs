// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Nordo.Core.Radio;

public sealed record CockpitRadio(RadioName Radio, int Khz, bool On)
{
    /// <summary>The pilot turned it this far down in the cockpit. Zero is the loudest.</summary>
    public double Decibels { get; init; }

    /// <summary>The pilot is talking on it now.</summary>
    public bool Transmitting { get; init; }

    // A guess: IVC's speech is already quiet, so this much less is likely to be missed.
    private const double TooQuiet = -24;

    /// <returns>What to tell the pilot, or null if there's nothing wrong.</returns>
    public static string? Problem(IEnumerable<CockpitRadio> radios)
    {
        // BMS isn't running until a radio has a frequency.
        var used = radios.Where(r => r is { Khz: > 0, Radio: RadioName.Uhf or RadioName.Vhf }).ToList();
        var off = Names(used.Where(r => !r.On));
        var quiet = Names(used.Where(r => r.On && r.Decibels <= TooQuiet));
        return (off.Count, quiet.Count) switch
        {
            (2, _) => "Both radios are switched off in the cockpit, so calls won't be captioned.",
            (1, 1) => $"The {off[0]} radio is switched off in the cockpit and {quiet[0]} is turned down, so calls may not be captioned.",
            (1, _) => $"The {off[0]} radio is switched off in the cockpit, so calls on it won't be captioned.",
            (_, 2) => "Both radios are turned down in the cockpit, so captions may miss calls. Turn them up.",
            (_, 1) => $"The {quiet[0]} radio is turned down in the cockpit, so captions may miss calls on it. Turn it up.",
            _ => null,
        };
    }

    private static List<string> Names(IEnumerable<CockpitRadio> radios) => radios.Select(r => r.Radio == RadioName.Uhf ? "UHF" : "VHF").ToList();
}
