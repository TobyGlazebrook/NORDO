// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Globalization;

namespace Nordo.Core.Bms;

/// <summary>Where the pilot's own jet is, and how much fuel it has.</summary>
/// <param name="North">In feet, as is <paramref name="East"/>.</param>
/// <param name="Bullseye">Null if BMS hasn't said where it is.</param>
public sealed record Flight(float North, float East, float Feet, float Heading, float FuelPounds, (float North, float East)? Bullseye)
{
    private const double FeetPerMile = 6076.12;

    /// <summary>The values that phrases can use, filled in at the moment of the press.</summary>
    public static IReadOnlyList<string> Names { get; } = ["fuel", "angels", "heading", "bullseye"];

    /// <returns>Null if it isn't known.</returns>
    public string? Value(string name) => name switch
    {
        // In thousands of pounds, as pilots say it.
        "fuel" => (Math.Round(FuelPounds / 100) / 10).ToString("0.0", CultureInfo.InvariantCulture),
        "angels" => Math.Max(0, Math.Round(Feet / 1000)).ToString(CultureInfo.InvariantCulture),
        "heading" => Degrees(Heading),
        "bullseye" when Bullseye is { } bullseye => FromBullseye(North - bullseye.North, East - bullseye.East),
        _ => null,
    };

    private static string FromBullseye(double north, double east) =>
        $"{Degrees(Math.Atan2(east, north) * 180 / Math.PI)} for {Math.Round(Math.Sqrt(north * north + east * east) / FeetPerMile).ToString(CultureInfo.InvariantCulture)}";

    /// <summary>Three digits, with north as 360.</summary>
    private static string Degrees(double degrees)
    {
        var whole = ((int)Math.Round(degrees) % 360 + 360) % 360;
        return (whole == 0 ? 360 : whole).ToString("000", CultureInfo.InvariantCulture);
    }
}
