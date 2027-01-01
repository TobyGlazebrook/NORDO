// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nordo.Core.Captions;
using Nordo.Core.Replies;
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
        Assert.Equal(VoiceClient.OpenFreq, new Settings { VoiceClient = VoiceClient.Other }.Checked().VoiceClient);
        Assert.Null(CaptionSession.FindProcess(""));
        Assert.Equal(VoiceClient.OpenFreq, new Settings { VoiceClient = VoiceClient.Device }.Checked().VoiceClient);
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

    private static readonly Settings Both = new Settings { OwnCallsign = "Viper 1", Callsigns = ["mako"], Overlay = new() { X = 5, FontSize = 30 }, Replies = new() { Binds = [new(new("pad:1", "Button 1"), ReplyAction.MenuVhf)] } }
        .Playing(new Dictionary<Game, VoiceClient> { [Game.Bms] = VoiceClient.OpenFreq, [Game.Dcs] = VoiceClient.Srs });

    [Fact]
    public void Keeps_each_games_settings_apart()
    {
        Assert.Equal((Game.Bms, VoiceClient.OpenFreq), (Both.Game, Both.VoiceClient));
        Assert.Equal([Game.Bms, Game.Dcs], Both.Games);
        var dcs = Both.For(Game.Dcs);
        // The same buttons and place to begin with, but never the other game's callsigns.
        Assert.Equal((VoiceClient.Srs, "", 5, 30), (dcs.VoiceClient, dcs.OwnCallsign, dcs.Overlay.X, dcs.Overlay.FontSize));
        Assert.Empty(dcs.Callsigns);
        Assert.Single(dcs.Replies.Binds);

        Store.Save(dcs with { OwnCallsign = "Cowboy 2", Overlay = dcs.Overlay with { X = 900, FontSize = 40 } });
        var loaded = Store.Load();
        Assert.Equal((Game.Dcs, "Cowboy 2"), (loaded.Game, loaded.OwnCallsign));
        var bms = loaded.For(Game.Bms);
        Assert.Equal((VoiceClient.OpenFreq, "Viper 1", 5, 40), (bms.VoiceClient, bms.OwnCallsign, bms.Overlay.X, bms.Overlay.FontSize));
        Assert.Equal(["mako"], bms.Callsigns);
    }

    [Fact]
    public void Remembers_a_game_that_was_given_up()
    {
        var only = Both.Playing(new Dictionary<Game, VoiceClient> { [Game.Dcs] = VoiceClient.Srs }).Checked();
        Assert.Equal([Game.Dcs], only.Games);
        var again = only.Playing(new Dictionary<Game, VoiceClient> { [Game.Bms] = VoiceClient.Ivc, [Game.Dcs] = VoiceClient.Srs });
        Assert.Equal((Game.Dcs, "Viper 1"), (again.Game, again.For(Game.Bms).OwnCallsign));
    }

    [Fact]
    public void Copes_with_other_games_edited_by_hand()
    {
        File.WriteAllText(Store.Path, """{ "voiceClient": "srs", "otherGames": { "dcs": {}, "bms": { "voiceClient": "srs", "callsigns": null, "binds": null }, "other": { "voiceClient": "device" } } }""");
        var loaded = Store.Load();
        Assert.Equal([Game.Bms, Game.Dcs], loaded.Games); // There's no device to listen to.
        Assert.Equal(VoiceClient.OpenFreq, loaded.For(Game.Bms).VoiceClient);
        Assert.Empty(loaded.For(Game.Bms).Replies.Binds);
    }

    [Fact]
    public void Diagnostics_leave_out_every_games_callsigns()
    {
        var both = Both.For(Game.Dcs) with { OwnCallsign = "Cowboy 2" };
        both = both.With(Game.Bms, s => s with { Replies = s.Replies.With(new(new("pad:2", "Button 2"), Phrase: "Falcon 9, copy")) });
        Store.Save(both.ForDiagnostics());
        var text = File.ReadAllText(Store.Path);
        foreach (var name in new[] { "Viper", "mako", "Cowboy", "Falcon 9" }) Assert.DoesNotContain(name, text);
        Assert.Contains("pad:1", text);
    }

    [Fact]
    public void Follows_the_game_being_played()
    {
        GameSighting none = default, voice = new(false, true, false), game = new(true, false, false), full = new(true, true, false);
        Game? After(Game current, GameSighting bms, GameSighting dcs)
        {
            var follower = new GameFollower();
            var seen = new Dictionary<Game, GameSighting> { [Game.Bms] = bms, [Game.Dcs] = dcs };
            Assert.Null(follower.Next(current, seen)); // Never on the first look.
            return follower.Next(current, seen);
        }
        Assert.Equal(Game.Dcs, After(Game.Bms, none, voice));
        Assert.Equal(Game.Bms, After(Game.Dcs, game, voice)); // SimpleRadio was left open.
        Assert.Null(After(Game.Dcs, none, none));
        Assert.Null(After(Game.Dcs, voice, voice));
        Assert.Null(After(Game.Dcs, full with { InFront = false }, full));
        Assert.Equal(Game.Bms, After(Game.Dcs, full with { InFront = true }, full));
        Assert.Null(After(Game.Dcs, game with { InFront = true }, full)); // BMS has no voice to caption.
        Assert.Null(After(Game.Dcs, voice, game)); // SimpleRadio closed in the middle of a flight.
    }

    [Fact]
    public void Sees_games_by_their_programs()
    {
        var seen = GameFollower.Look(Both, ["Falcon BMS 4.38", "sr-clientradio", "DCS_updater"], game => game == Game.Bms, _ => false);
        Assert.Equal(new GameSighting(true, false, true), seen[Game.Bms]);
        Assert.Equal(new GameSighting(false, true, false), seen[Game.Dcs]);
        Assert.NotEmpty(GameFollower.RunningProcesses());
    }

    /// <summary>OpenFreq is suggested to new pilots only.</summary>
    [Fact]
    public void An_IVC_pilot_stays_on_IVC()
    {
        Store.Save(new Settings { VoiceClient = VoiceClient.Ivc });
        Assert.Contains("\"voiceClient\": \"ivc\"", File.ReadAllText(Store.Path));
        Assert.Equal(VoiceClient.Ivc, Store.Load().VoiceClient);
        Assert.Equal(VoiceClient.OpenFreq, new Settings().VoiceClient);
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
