// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Runtime.InteropServices;
using Avalonia.Controls;

namespace Nordo.App.Platform;

/// <summary>The parts of an overlay that Avalonia has no setting for. Does nothing outside Windows.</summary>
internal static class OverlayWindowStyle
{
    private const int ExtendedStyle = -20;
    private const long ClickThrough = 0x20;    // WS_EX_TRANSPARENT
    private const long ToolWindow = 0x80;      // Keeps it out of Alt+Tab.
    private const long Layered = 0x80000;      // Needed for clicks to reach other programs.
    private const long NeverActivate = 0x8000000;
    private static readonly IntPtr Topmost = -1;
    private const uint KeepPlaceSizeAndFocus = 0x1 | 0x2 | 0x10;

    /// <param name="clickThrough">False while the user is moving the overlay.</param>
    public static void Apply(Window window, bool clickThrough)
    {
        if (Handle(window) is not { } handle) return;
        var style = (long)GetWindowLongPtr(handle, ExtendedStyle) | ToolWindow | Layered | NeverActivate;
        style = clickThrough ? style | ClickThrough : style & ~ClickThrough;
        SetWindowLongPtr(handle, ExtendedStyle, (IntPtr)style);
        SetLayeredWindowAttributes(handle, 0, 255, 2);
    }

    /// <summary>Games can push other windows down when they start or regain focus, so this is repeated.</summary>
    public static void KeepOnTop(Window window)
    {
        if (Handle(window) is { } handle) SetWindowPos(handle, Topmost, 0, 0, 0, 0, KeepPlaceSizeAndFocus);
    }

    private static IntPtr? Handle(Window window) =>
        OperatingSystem.IsWindows() && window.TryGetPlatformHandle() is { } handle ? handle.Handle : null;

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr window, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr window, int index, IntPtr value);

    [DllImport("user32.dll")]
    private static extern bool SetLayeredWindowAttributes(IntPtr window, uint colour, byte alpha, uint flags);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
}
