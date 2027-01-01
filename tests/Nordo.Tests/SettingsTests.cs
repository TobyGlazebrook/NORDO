// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nordo.Core.Captions;
using Nordo.Core.Setup;
using Xunit;

namespace Nordo.Tests;

public sealed class SettingsTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory().FullName;
    private SettingsStore Store => new(Path.Combine(_folder, "settings.json"));

    [Fact]
    public void Another_voice_app_needs_a_name()
    {
        // Looking for a program with no name would find every program.
        Assert.Equal(VoiceClient.Ivc, new Settings { VoiceClient = VoiceClient.Other }.Checked().VoiceClient);
        Assert.Null(CaptionSession.FindProcess(""));
        Assert.Equal(VoiceClient.Ivc, new Settings { VoiceClient = VoiceClient.Device }.Checked().VoiceClient);
        var device = new Settings { VoiceClient = VoiceClient.Device, ListenDevice = "Spare output", UseBriefing = true }.Checked();
        Assert.Equal((VoiceClient.Device, "Spare output", false), (device.VoiceClient, device.ClientName, device.BriefingInUse));
        var chosen = new Settings { VoiceClient = VoiceClient.Other, OtherProcess = "ts3client_win64" }.Checked();
        Assert.Equal(("ts3client_win64", "TeamSpeak 3"), (chosen.ProcessName, chosen.ClientName));
    }

    /// <summary>Discord is many processes with one name. Only the first includes the sound of the rest.</summary>
    [Fact]
    public async Task Listens_to_the_process_that_started_first()
    {
        var folder = Directory.CreateTempSubdirectory("nordo-").FullName;
        using (var first = FakeIvc.Start(folder, "Fake Voices"))
        {
            await Task.Delay(50, TestContext.Current.CancellationToken);
            using var second = FakeIvc.Start(folder, "Fake Voices");
            await Task.Delay(50, TestContext.Current.CancellationToken);
            using var third = FakeIvc.Start(folder, "Fake Voices");
            Assert.Equal(first.Id, CaptionSession.FindProcess("Fake Voices"));
        }
        Directory.Delete(folder, true);
    }

    [Fact]
    public void Saves_and_loads()
    {
        var saved = new Settings { VoiceClient = VoiceClient.OpenFreq, Callsigns = ["viper", "mako"], Overlay = new() { X = -5, FontSize = 30 } };
        Store.Save(saved);

        var loaded = Store.Load();
        Assert.Equal(VoiceClient.OpenFreq, loaded.VoiceClient);
        Assert.Equal(["viper", "mako"], loaded.Callsigns);
        Assert.Equal(saved.Overlay, loaded.Overlay);
    }

    [Fact]
    public void Starts_afresh_when_missing() => Assert.False(Store.Load().SetupComplete);

    [Fact]
    public void Keeps_a_copy_of_a_damaged_file()
    {
        File.WriteAllText(Store.Path, "{ not json");
        Assert.False(Store.Load().SetupComplete);
        Assert.Equal("{ not json", File.ReadAllText(Store.Path + ".damaged"));
    }

    [Fact]
    public void Brings_silly_values_into_range()
    {
        File.WriteAllText(Store.Path, """{ "threads": 900, "overlay": { "fontSize": 1, "opacity": 7 } }""");
        var loaded = Store.Load();
        Assert.Equal((8, 12, 1), (loaded.Threads, loaded.Overlay.FontSize, loaded.Overlay.Opacity));
    }

    public void Dispose() => Directory.Delete(_folder, true);
}
