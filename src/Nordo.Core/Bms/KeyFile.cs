// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Globalization;
using Nordo.Core.Radio;

namespace Nordo.Core.Bms;

[Flags]
public enum KeyModifiers { None = 0, Shift = 1, Ctrl = 2, Alt = 4 }

/// <param name="Code">A DirectInput key code: the keyboard's scan code, plus 0x80 for keys such as Home that send two.</param>
public readonly record struct KeyPress(int Code, KeyModifiers Modifiers = KeyModifiers.None);

/// <summary>Finds which keys BMS transmits on. Joystick buttons are in the same file, and are skipped.</summary>
public static class KeyFile
{
    private const int MaxKeyCode = 0xFF;

    public static string Callback(RadioName radio) => radio == RadioName.Vhf ? "SimTransmitCom2" : "SimTransmitCom1";

    /// <returns>Null if the pilot hasn't given that radio a key that can be pressed in one go.</returns>
    public static KeyPress? TransmitKey(IEnumerable<string> lines, RadioName radio)
    {
        KeyPress? found = null;
        foreach (var line in lines)
        {
            // Callback, sound, 0, key, modifiers, first key, its modifiers, shown, "description".
            var parts = line.Split((char[]?)null, 8, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 7 || parts[0] != Callback(radio)) continue;
            // Joystick lines have -2 or -3 here. A key that isn't set is 0xFFFFFFFF.
            if (Number(parts[3]) is not (> 0 and <= MaxKeyCode and var code)) continue;
            // Some keys need another pressed first. Holding those down for the pilot isn't supported.
            if (Number(parts[5]) is > 0 and <= MaxKeyCode) continue;
            if (Number(parts[4]) is not (>= 0 and <= 7 and var modifiers)) continue;
            found = new KeyPress((int)code, (KeyModifiers)modifiers);
        }
        return found;
    }

    private static long? Number(string text) =>
        text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            ? long.TryParse(text.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var hex) ? hex : null
            : long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value) ? value : null;
}
