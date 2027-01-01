// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Buffers.Binary;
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
/// The layouts come from OpenFreq (MPL-2.0), whose authors checked them against BMS 4.38.
/// </summary>
/// <param name="read">Gives the bytes of a named area, or null if BMS isn't sharing it.</param>
public sealed class BmsMemory(Func<string, byte[]?> read)
{
    public const string RadioArea = "FalconRccSharedMemoryArea";
    public const string StringArea = "FalconSharedMemoryAreaString";

    private const int RadiosAt = 196;
    private const int RadioBytes = 12;
    private const int InFlightAt = 235;
    private const int IntercomAt = 240;
    private const uint KeyFileId = 1;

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
    public string? KeyFile()
    {
        if (read(StringArea) is not { Length: >= 12 } area) return null;
        var count = BinaryPrimitives.ReadUInt32LittleEndian(area.AsSpan(4));
        var at = 12;
        for (var i = 0; i < count && at + 8 <= area.Length; i++)
        {
            var id = BinaryPrimitives.ReadUInt32LittleEndian(area.AsSpan(at));
            var length = BinaryPrimitives.ReadUInt32LittleEndian(area.AsSpan(at + 4));
            at += 8;
            if (length > area.Length - at) return null;
            if (id == KeyFileId) return length == 0 ? null : Encoding.Latin1.GetString(area, at, (int)length);
            at += (int)length + 1; // Each string ends with a zero.
        }
        return null;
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
