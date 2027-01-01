// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Globalization;

namespace Nordo.Core.Radio;

/// <summary>Names a radio by its frequency, for voice clients that don't say which cockpit radio it is.</summary>
internal static class RadioBand
{
    public static bool IsGuard(double mhz) => Math.Abs(mhz - 243) < 0.0005 || Math.Abs(mhz - 121.5) < 0.0005;

    public static RadioName Of(double mhz) => mhz switch
    {
        _ when IsGuard(mhz) => RadioName.Guard,
        >= 225 and < 400 => RadioName.Uhf,
        >= 30 and < 225 => RadioName.Vhf,
        _ => RadioName.Unknown,
    };

    /// <returns>Such as "251.000".</returns>
    public static string Text(double mhz) => mhz.ToString("0.000", CultureInfo.InvariantCulture);
}
