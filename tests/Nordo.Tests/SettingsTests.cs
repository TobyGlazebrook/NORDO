// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nordo.Core.Setup;
using Xunit;

namespace Nordo.Tests;

public sealed class SettingsTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory().FullName;
    private SettingsStore Store => new(Path.Combine(_folder, "settings.json"));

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
