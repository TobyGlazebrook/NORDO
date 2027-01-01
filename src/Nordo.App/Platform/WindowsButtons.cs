// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Runtime.InteropServices;
using Nordo.Core.Replies;
using Vortice.DirectInput;

namespace Nordo.App.Platform;

/// <summary>
/// Reads keyboards and game controllers without taking them from BMS. DirectInput sees up to 128 buttons on each
/// controller, which large HOTAS sets need.
/// </summary>
/// <param name="window">Any window of this app. DirectInput needs one.</param>
internal sealed class WindowsButtons(IntPtr window, Action<string> log) : IButtonSource
{
    private const int FirstKey = 8; // Lower codes are mouse buttons.
    private static readonly string[] Directions = ["up", "right", "down", "left"];

    private readonly List<(string Id, string Name, IDirectInputDevice8 Device)> _controllers = [];
    private IDirectInput8? _input;

    public IReadOnlyCollection<Button> Held(IReadOnlySet<string>? wanted)
    {
        if (!OperatingSystem.IsWindows()) return [];
        if (_input is null) FindControllers();

        var held = new List<Button>();
        for (var key = FirstKey; key < 255; key++)
        {
            var id = $"key:{key}";
            // Shift, Ctrl and Alt also report a left or right key, which is the one to keep.
            if (key is 16 or 17 or 18 || wanted?.Contains(id) == false) continue;
            if ((GetAsyncKeyState(key) & 0x8000) != 0) held.Add(new Button(id, KeyName(key)));
        }

        foreach (var (id, name, device) in _controllers)
        {
            if (wanted?.Any(w => w.StartsWith(id, StringComparison.Ordinal)) == false) continue;
            if (Read(device) is not { } state) continue;
            for (var i = 0; i < state.Buttons.Length; i++)
                if (state.Buttons[i]) Add($"{id}:{i + 1}", $"{name}, button {i + 1}");
            for (var hat = 0; hat < state.PointOfViewControllers.Length; hat++)
            {
                // In hundredths of a degree, or -1 when centred. Diagonals count as the nearest of the four.
                var angle = state.PointOfViewControllers[hat];
                if (angle is < 0 or >= 36000) continue;
                var direction = Directions[(angle + 4500) / 9000 % 4];
                Add($"{id}:hat{hat + 1}:{direction}", $"{name}, hat {hat + 1} {direction}");
            }
        }
        return held;

        void Add(string id, string name)
        {
            if (wanted?.Contains(id) != false) held.Add(new Button(id, name));
        }
    }

    public void FindControllers()
    {
        if (!OperatingSystem.IsWindows()) return;
        Release();
        _input ??= DInput.DirectInput8Create();
        foreach (var found in _input.GetDevices(DeviceClass.GameControl, DeviceEnumerationFlags.AttachedOnly))
        {
            try
            {
                var device = _input.CreateDevice(found.InstanceGuid);
                device.SetDataFormat<RawJoystickState>();
                device.SetCooperativeLevel(window, CooperativeLevel.Background | CooperativeLevel.NonExclusive);
                _controllers.Add(($"pad:{found.InstanceGuid:N}", found.InstanceName.Trim(), device));
            }
            catch (Exception e)
            {
                log($"A controller couldn't be opened: {e.GetType().Name}: {e.Message}");
            }
        }
        log($"Controllers found: {_controllers.Count}.");
    }

    public void Dispose()
    {
        Release();
        _input?.Dispose();
    }

    private void Release()
    {
        foreach (var (_, _, device) in _controllers) device.Dispose();
        _controllers.Clear();
    }

    /// <returns>Null while it's unplugged.</returns>
    private static JoystickState? Read(IDirectInputDevice8 device)
    {
        if (device.Poll().Failure && (device.Acquire().Failure || device.Poll().Failure)) return null;
        try { return device.GetCurrentJoystickState(); }
        catch (SharpGen.Runtime.SharpGenException) { return null; }
    }

    private static string KeyName(int key)
    {
        if (key is >= 0x7C and <= 0x87) return $"F{key - 0x7C + 13}"; // Windows has no names for F13 to F24.
        // These share a scan code with the number pad, and need this flag to get their own name.
        var extended = key is >= 0x21 and <= 0x2E or 0x5B or 0x5C or 0x5D or 0x6F or 0x90 or 0xA3 or 0xA5 ? 1 << 24 : 0;
        var name = new char[64];
        var length = GetKeyNameText((int)MapVirtualKey((uint)key, 0) << 16 | extended, name, name.Length);
        return length > 0 ? new string(name, 0, length) : $"Key {key}";
    }

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);

    [DllImport("user32.dll")]
    private static extern uint MapVirtualKey(uint code, uint type);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetKeyNameTextW")]
    private static extern int GetKeyNameText(int code, [Out] char[] name, int size);
}
