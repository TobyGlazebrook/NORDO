// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Diagnostics;
using System.Runtime.InteropServices;
using Nordo.Core.Bms;
using Nordo.Core.Replies;
using Nordo.Core.Setup;

namespace Nordo.App.Platform;

/// <summary>Presses keys by scan code, because BMS reads the keyboard through DirectInput and ignores virtual keys.</summary>
internal static class WindowsKeys
{
    private const uint Keyboard = 1;
    private const uint Extended = 0x1, Up = 0x2, ScanCode = 0x8;
    private static readonly (KeyModifiers Modifier, int Code)[] Modifiers = [(KeyModifiers.Shift, 0x2A), (KeyModifiers.Ctrl, 0x1D), (KeyModifiers.Alt, 0x38)];

    /// <returns>Whether the key is now where it was asked to be.</returns>
    public static bool Set(KeyPress key, bool down)
    {
        if (!OperatingSystem.IsWindows()) return false;
        var codes = Modifiers.Where(m => key.Modifiers.HasFlag(m.Modifier)).Select(m => m.Code).Append(key.Code).ToList();
        // Modifiers go down first and come up last.
        var inputs = (down ? codes : codes.AsEnumerable().Reverse()).Select(code => new Input
        {
            Type = Keyboard,
            Scan = (ushort)(code & 0x7F),
            Flags = ScanCode | ((code & 0x80) != 0 ? Extended : 0) | (down ? 0 : Up),
        }).ToArray();
        if (SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>()) != inputs.Length) return false;
        // Windows doesn't say when it blocks a key meant for a program running as administrator, so look.
        for (var looks = 0; !down && codes.Any(IsDown); looks++)
        {
            if (looks == 10) return false;
            Thread.Sleep(5); // It takes Windows a moment to notice.
        }
        return true;
    }

    private static bool IsDown(int code)
    {
        var key = MapVirtualKey((uint)((code & 0x7F) | ((code & 0x80) != 0 ? 0xE000 : 0)), 3);
        return key != 0 && GetAsyncKeyState((int)key) < 0;
    }

    /// <summary>The key as it's written on the pilot's own keyboard.</summary>
    public static string Name(KeyPress key)
    {
        var modifiers = string.Concat(Modifiers.Where(m => key.Modifiers.HasFlag(m.Modifier)).Select(m => $"{m.Modifier} + "));
        if (key.Code is >= 0x64 and <= 0x66) return $"{modifiers}F{key.Code - 0x64 + 13}"; // Windows has no names for these.
        if (!OperatingSystem.IsWindows()) return $"{modifiers}key 0x{key.Code:X2}";
        var name = new char[64];
        var length = GetKeyNameText((key.Code & 0x7F) << 16 | ((key.Code & 0x80) != 0 ? 1 << 24 : 0), name, name.Length);
        return modifiers + (length > 0 ? new string(name, 0, length) : $"key 0x{key.Code:X2}");
    }

    /// <returns>Null for a mouse or controller button, and for the few keys that one scan code can't press.</returns>
    public static KeyPress? For(Button button)
    {
        if (!OperatingSystem.IsWindows() || !button.Id.StartsWith("key:", StringComparison.Ordinal) || !uint.TryParse(button.Id.AsSpan(4), out var key)) return null;
        if (key is 0x13 or (>= 0x29 and <= 0x2C)) return null; // Pause and Print Screen send several codes.
        var scan = MapVirtualKey(key, 4); // With 0xE0 in front for keys that share a scan code with another.
        // But for these Windows gives the number pad's key: Page Up to Down, Insert, Delete, and the pad's own divide.
        if (key is (>= 0x21 and <= 0x28) or 0x2D or 0x2E or 0x6F) scan |= 0xE000;
        return (scan >> 8) switch
        {
            0 when scan is > 0 and < 0x80 => new KeyPress((int)scan),
            0xE0 when (scan & 0xFF) < 0x80 => new KeyPress((int)(scan & 0xFF) | 0x80),
            _ => null,
        };
    }

    public static bool InFront(Game game) => game switch { Game.Bms => BmsInFront(), Game.Dcs => DcsInFront(), _ => false };

    public static bool BmsInFront() => InFront(name => Games.IsProgram(Game.Bms, name));

    /// <summary>SimpleRadio's own window counts too, because controllers use it without DCS in front.</summary>
    public static bool DcsInFront() => InFront(name => Games.IsProgram(Game.Dcs, name) || name.Equals(VoiceApp.Srs, StringComparison.OrdinalIgnoreCase));

    private static bool InFront(Func<string, bool> wanted)
    {
        if (!OperatingSystem.IsWindows()) return false;
        _ = GetWindowThreadProcessId(GetForegroundWindow(), out var id);
        try
        {
            using var process = Process.GetProcessById((int)id);
            return wanted(process.ProcessName);
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { return false; }
    }

    /// <summary>INPUT, with room for its largest kind.</summary>
    [StructLayout(LayoutKind.Explicit, Size = 40)]
    private struct Input
    {
        [FieldOffset(0)] public uint Type;
        [FieldOffset(8)] public ushort Virtual;
        [FieldOffset(10)] public ushort Scan;
        [FieldOffset(12)] public uint Flags;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, Input[] inputs, int size);

    [DllImport("user32.dll", EntryPoint = "MapVirtualKeyW")]
    private static extern uint MapVirtualKey(uint code, uint type);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetKeyNameTextW")]
    private static extern int GetKeyNameText(int position, [Out] char[] name, int size);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
}
