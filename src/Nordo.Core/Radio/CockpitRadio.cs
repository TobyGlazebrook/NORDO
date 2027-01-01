// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Nordo.Core.Radio;

/// <summary>How a radio is set in the cockpit.</summary>
public sealed record CockpitRadio(RadioName Radio, int Khz, bool On)
{
    /// <returns>What to tell the pilot, or null if there's nothing wrong.</returns>
    public static string? Problem(IEnumerable<CockpitRadio> radios)
    {
        // BMS isn't running until a radio has a frequency.
        var off = radios.Where(r => r is { On: false, Khz: > 0, Radio: RadioName.Uhf or RadioName.Vhf })
            .Select(r => r.Radio == RadioName.Uhf ? "UHF" : "VHF").ToList();
        return off.Count switch
        {
            0 => null,
            1 => $"The {off[0]} radio is switched off in the cockpit, so calls on it won't be captioned.",
            _ => "Both radios are switched off in the cockpit, so calls won't be captioned.",
        };
    }
}
