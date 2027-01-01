// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Diagnostics;
using System.Runtime.InteropServices;
using Nordo.App.Platform;
using Nordo.Core.Replies;
using Xunit;

namespace Nordo.Tests;

/// <summary>Uses the real Windows voices and keyboard, so these run only there.</summary>
public class WindowsTests(ITestOutputHelper output)
{
    [Fact]
    public void Trims_silence_and_evens_out_volume()
    {
        var sound = new short[48000];
        for (var i = 20000; i < 30000; i++) sound[i] = (short)(i % 2 == 0 ? 5000 : -5000);
        var trimmed = WindowsVoice.Trim(sound);
        Assert.InRange(trimmed.Length, 10000, 15000);
        Assert.Equal(23000, trimmed.Max());
        Assert.Throws<InvalidOperationException>(() => WindowsVoice.Trim(new short[100]));
    }

    [Fact]
    public void Speaks_with_a_Windows_voice()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Needs Windows.");
        output.WriteLine($"Voices: {string.Join(", ", WindowsVoice.Installed())}");
        var clock = Stopwatch.StartNew();
        var normal = new WindowsVoice(() => new ReplySettings()).Render("Viper one two, copy");
        output.WriteLine($"{normal.Length / 48000.0:F2} seconds of speech, made in {clock.ElapsedMilliseconds} ms");
        Assert.InRange(normal.Length, 48000 / 2, 48000 * 5);
        var fast = new WindowsVoice(() => new ReplySettings { Speed = 8 }).Render("Viper one two, copy");
        Assert.True(fast.Length < normal.Length);
    }

    [Fact]
    public void Sees_keys_pressed_in_other_programs()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Needs Windows.");
        const int f13 = 0x7C;
        var log = new List<string>();
        using var buttons = new WindowsButtons(GetDesktopWindow(), log.Add);
        buttons.FindControllers(); // There are none on the build machine, but this loads and calls DirectInput.
        Assert.Contains("Controllers found", Assert.Single(log));
        keybd_event(f13, 0, 0, 0);
        try
        {
            Assert.Contains(new Button("key:124", "F13"), buttons.Held(null));
            Assert.Single(buttons.Held(new HashSet<string> { "key:124" }));
            Assert.Empty(buttons.Held(new HashSet<string> { "key:125" }));
        }
        finally { keybd_event(f13, 0, 2, 0); }
        Assert.DoesNotContain(buttons.Held(null), b => b.Id == "key:124");
    }

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte key, byte scan, uint flags, nuint extra);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDesktopWindow();
}
