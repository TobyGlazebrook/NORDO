// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Buffers.Binary;
using System.Globalization;
using System.IO.MemoryMappedFiles;
using System.Runtime.Versioning;
using System.Text;
using Nordo.Core.Radio;

namespace Nordo.Core.Bms;

/// <summary>What BMS tells its voice client about the cockpit.</summary>
/// <param name="InCockpit">False in the menus.</param>
public sealed record CockpitState(bool InCockpit, IReadOnlyList<CockpitRadio> Radios)
{
    public CockpitRadio? this[RadioName radio] => Radios.FirstOrDefault(r => r.Radio == radio);
}

/// <summary>
/// Reads the memory that BMS shares with other programs. It never writes to it.
/// The layouts come from OpenFreq (MPL-2.0), whose authors checked them against BMS 4.38, and from the bms-sm package (MIT).
/// </summary>
/// <param name="read">Gives the bytes of a named area, or null if BMS isn't sharing it.</param>
public sealed class BmsMemory(Func<string, byte[]?> read)
{
    public const string RadioArea = "FalconRccSharedMemoryArea";
    public const string StringArea = "FalconSharedMemoryAreaString";

    public const string FlightArea = "FalconSharedMemoryArea";

    private const int RadiosAt = 196;
    private const int RadioBytes = 12;
    private const int InFlightAt = 235;
    private const int IntercomAt = 240;
    private const uint KeyFileId = 1;
    private const uint NavPointId = 33;

    // Each is a 4 byte number in FlightArea.
    private const int NorthAt = 0, EastAt = 4, DownAt = 8, InternalFuelAt = 72, ExternalFuelAt = 76, HeadingAt = 188;

    // BMS's volume knobs run from 0 (loudest) to this.
    private const double QuietestKnob = 2403;
    private const double QuietestDecibels = -40;

    public static BmsMemory Windows { get; } = new(name => OperatingSystem.IsWindows() ? ReadArea(name) : null);

    /// <returns>Null if BMS isn't sharing its radios.</returns>
    public CockpitState? Cockpit()
    {
        if (read(RadioArea) is not { Length: >= IntercomAt + 4 } area) return null;
        var inCockpit = area[InFlightAt] != 0;
        var intercom = inCockpit ? BinaryPrimitives.ReadInt32LittleEndian(area.AsSpan(IntercomAt)) : 0;
        return new CockpitState(inCockpit, new[] { RadioName.Uhf, RadioName.Vhf, RadioName.Guard }.Select((name, i) =>
        {
            var radio = area.AsSpan(RadiosAt + i * RadioBytes, RadioBytes);
            var knob = Math.Max(0, BinaryPrimitives.ReadInt32LittleEndian(radio[4..]) - intercom);
            return new CockpitRadio(name, BinaryPrimitives.ReadInt32LittleEndian(radio), On: radio[9] != 0)
            {
                Transmitting = radio[8] != 0,
                Decibels = QuietestDecibels * knob / QuietestKnob,
            };
        }).ToList());
    }

    /// <returns>The full path of the key file BMS is using, or null if BMS isn't running.</returns>
    public string? KeyFile() => Strings(KeyFileId).FirstOrDefault(s => s.Length > 0);

    /// <returns>Null unless the pilot is in the cockpit.</returns>
    public Flight? Flight()
    {
        if (Cockpit() is not { InCockpit: true } || read(FlightArea) is not { Length: >= HeadingAt + 4 } area) return null;
        float At(int offset) => BinaryPrimitives.ReadSingleLittleEndian(area.AsSpan(offset));
        var flight = new Flight(At(NorthAt), At(EastAt), -At(DownAt), At(HeadingAt), At(InternalFuelAt) + At(ExternalFuelAt), Bullseye());
        return new[] { flight.North, flight.East, flight.Feet, flight.Heading, flight.FuelPounds }.All(float.IsFinite) ? flight : null;
    }

    private (float North, float East)? Bullseye()
    {
        // For example NP:1,CB,1234567.0,2345678.0,0.0,12.0;
        foreach (var point in Strings(NavPointId))
        {
            var parts = point.Split(';')[0].Split(',');
            if (parts.Length >= 4 && parts[1] == "CB" && Number(parts[2]) is { } north && Number(parts[3]) is { } east) return (north, east);
        }
        return null;
    }

    private static float? Number(string text) =>
        float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && float.IsFinite(value) ? value : null;

    private IEnumerable<string> Strings(uint wanted)
    {
        if (read(StringArea) is not { Length: >= 12 } area) yield break;
        var count = BinaryPrimitives.ReadUInt32LittleEndian(area.AsSpan(4));
        var at = 12;
        for (var i = 0; i < count && at + 8 <= area.Length; i++)
        {
            var id = BinaryPrimitives.ReadUInt32LittleEndian(area.AsSpan(at));
            var length = BinaryPrimitives.ReadUInt32LittleEndian(area.AsSpan(at + 4));
            at += 8;
            if (length > area.Length - at) yield break;
            if (id == wanted) yield return Encoding.Latin1.GetString(area, at, (int)length);
            at += (int)length + 1; // Each string ends with a zero.
        }
    }

    [SupportedOSPlatform("windows")]
    private static byte[]? ReadArea(string name)
    {
        try
        {
            using var file = MemoryMappedFile.OpenExisting(name, MemoryMappedFileRights.Read);
            using var view = file.CreateViewStream(0, 0, MemoryMappedFileAccess.Read);
            var bytes = new byte[view.Length];
            view.ReadExactly(bytes);
            return bytes;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
