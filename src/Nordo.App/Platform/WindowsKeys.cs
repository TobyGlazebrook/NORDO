// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Diagnostics;
using System.Runtime.InteropServices;
using Nordo.Core.Bms;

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
        if (!OperatingSystem.IsWindows()) return $"{modifiers}key 0x{key.Code:X2}";
        var name = new char[64];
        var length = GetKeyNameText((key.Code & 0x7F) << 16 | ((key.Code & 0x80) != 0 ? 1 << 24 : 0), name, name.Length);
        return modifiers + (length > 0 ? new string(name, 0, length) : $"key 0x{key.Code:X2}");
    }

    public static bool BmsInFront()
    {
        if (!OperatingSystem.IsWindows()) return false;
        _ = GetWindowThreadProcessId(GetForegroundWindow(), out var id);
        try
        {
            using var process = Process.GetProcessById((int)id);
            return process.ProcessName.StartsWith("Falcon BMS", StringComparison.OrdinalIgnoreCase);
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
