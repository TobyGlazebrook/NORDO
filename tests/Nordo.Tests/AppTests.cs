// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.IO.Compression;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Nordo.App;
using Nordo.App.Platform;
using Nordo.App.ViewModels;
using Nordo.App.Views;
using Nordo.Core.Audio;
using Nordo.Core.Bms;
using Nordo.Core.Captions;
using Nordo.Core.Radio;
using Nordo.Core.Replies;
using Nordo.Core.Setup;
using Nordo.Core.Speech;
using Xunit;

namespace Nordo.Tests;

/// <summary>
/// Opens the real windows without a screen. Set NORDO_SCREENSHOTS to a folder to keep a picture of each.
/// </summary>
public sealed class AppTests : IDisposable
{
    private static readonly HeadlessUnitTestSession Session = HeadlessUnitTestSession.StartNew(typeof(TestApp));
    private readonly string _folder = Directory.CreateTempSubdirectory().FullName;

    private AppController Create() => new(new SettingsStore(Path.Combine(_folder, "settings.json")),
        new ModelStore(Path.Combine(_folder, "models"), new HttpClient()), new Log(Path.Combine(_folder, "nordo.log")));

    private CableService Cable()
    {
        var keys = Path.Combine(_folder, "BMS - Mine.key");
        File.WriteAllText(keys, FakeBms.Keys);
        var bms = new FakeBms(keys);
        var sounds = new FakeSounds
        {
            Names = { [AudioDirection.Playback] = ["CABLE Input (VB-Audio Virtual Cable)"], [AudioDirection.Recording] = ["CABLE Output (VB-Audio Virtual Cable)"] },
        };
        return new CableService(() => new ReplySettings(), sounds, bms.Memory, bms, () => true);
    }

    private string FakeBmsFolder(string ivcSettings)
    {
        var folder = Path.Combine(_folder, "Falcon BMS 4.38");
        Directory.CreateDirectory(Path.Combine(folder, "User", "Briefings"));
        Directory.CreateDirectory(Path.Combine(folder, "Bin", "x64", "IVC"));
        File.WriteAllText(Path.Combine(folder, "Bin", "x64", "IVC", "IVC Client.ini"), ivcSettings);
        return folder;
    }

    [Fact]
    public Task The_wizard_prepares_IVC_and_waits_for_the_model() => Session.Dispatch(() =>
    {
        var folder = FakeBmsFolder("tone = 0\r\n#capture = sound_device\r\n#offset = 0\r\n");
        var app = Create();
        app.UseReplies(new FakeVoice(), new FakeButtons(), Cable());
        var main = new MainViewModel(app);
        var window = new MainWindow(app) { DataContext = main };
        window.Show();
        var wizard = Assert.IsType<WizardViewModel>(main.Wizard);
        Picture(window, "1-welcome");

        wizard.NextCommand.Execute(null);
        Assert.Equal(WizardStep.VoiceClient, wizard.Step);
        Assert.True(wizard.UseOpenFreq); // Suggested, because it can do the most.
        Picture(window, "2-voice-client");
        wizard.UseIvc = true;

        wizard.NextCommand.Execute(null);
        wizard.UseFolder(_folder);
        Assert.NotNull(wizard.FindProblem);
        wizard.UseFolder(folder);
        Assert.Null(wizard.FindProblem);
        Picture(window, "3-find-bms");

        wizard.NextCommand.Execute(null);
        Assert.Equal(WizardStep.PrepareIvc, wizard.Step);
        Assert.False(wizard.RadiosSeparated);
        wizard.SeparateRadiosCommand.Execute(null);
        Assert.True(wizard.RadiosSeparated);
        Assert.Equal("#offset = 0", app.Settings.IvcOriginalOffset);
        Picture(window, "4-prepare-ivc");

        wizard.NextCommand.Execute(null);
        Assert.Equal(WizardStep.SpeechModel, wizard.Step);
        Assert.False(wizard.NextCommand.CanExecute(null));
        Picture(window, "5-speech-model");

        wizard.ModelReady = true;
        wizard.NextCommand.Execute(null);
        Assert.True(app.Overlay.IsMoving);
        Assert.NotEmpty(app.Overlay.Lines);
        Picture(window, "6-overlay");

        wizard.NextCommand.Execute(null);
        Assert.False(app.Overlay.IsMoving);
        Assert.Empty(app.Overlay.Lines);

        Assert.Equal(WizardStep.Replies, wizard.Step);
        wizard.WantsReplies = true;
        Picture(window, "18-wizard-replies");
        wizard.Cable.UseCableInIvcCommand.Execute(null);
        Assert.Contains("✓ Done", wizard.Cable.IvcMessage);
        wizard.Cable.UseCableInIvcCommand.Execute(null);
        Assert.Equal("#capture = sound_device", app.Settings.IvcMicrophone?.Original);
        Assert.Contains("capture = CABLE Output", File.ReadAllText(new BmsInstall(folder).IvcSettingsFile));
        wizard.Cable.UndoIvcCommand.Execute(null);
        Assert.DoesNotContain("CABLE", File.ReadAllText(new BmsInstall(folder).IvcSettingsFile));

        wizard.NextCommand.Execute(null);
        Assert.True(app.Settings.Replies.Enabled);
        wizard.ShowResult(new CaptureTestResult("Viper 2, bandit, 040, 25 miles, hot.", "Falcon 3, break left.", null));
        Picture(window, "7-test");
        window.Close();
    }, TestContext.Current.CancellationToken);

    [Fact]
    public Task OpenFreq_skips_the_IVC_step() => Session.Dispatch(() =>
    {
        var folder = FakeBmsFolder("");
        var wizard = new WizardViewModel(Create(), () => { });
        wizard.UseFolder(folder);
        wizard.UseOpenFreq = true;
        wizard.Step = WizardStep.VoiceClient;
        wizard.NextCommand.Execute(null);
        Assert.Equal(WizardStep.FindBms, wizard.Step);
        wizard.NextCommand.Execute(null);
        Assert.Equal(WizardStep.SpeechModel, wizard.Step);
    }, TestContext.Current.CancellationToken);

    [Fact]
    public Task SimpleRadio_shows_the_frequency_and_speaker() => Session.Dispatch(async () =>
    {
        var app = Create();
        var main = new MainViewModel(app);
        var window = new MainWindow(app) { DataContext = main };
        window.Show();
        var finished = false;
        var wizard = new WizardViewModel(app, () => finished = true, () => [], () => []) { ModelReady = true };
        main.Wizard = wizard;
        wizard.NextCommand.Execute(null);
        (wizard.PlaysBms, wizard.PlaysDcs) = (false, true);
        Picture(window, "21-simpleradio");
        while (!finished) wizard.NextCommand.Execute(null);
        Assert.Equal(VoiceClient.Srs, app.Settings.VoiceClient);
        window.Close();

        var home = new MainWindow(app) { DataContext = new MainViewModel(app) };
        home.Show();
        Picture(home, "22-simpleradio-home");
        home.Close();
        var overlay = new OverlayWindow(app);
        overlay.Show();
        var marker = new WordMarker(null, []);
        app.Overlay.Show(new Caption(1, RadioName.Uhf, CaptionState.Final, marker.Mark("Two's engaged, defensive."), new Speaker("a", "Viper 2"), "R1 251.000"));
        app.Overlay.Show(new Caption(2, RadioName.Uhf, CaptionState.Final, marker.Mark("Copy, pushing."), new Speaker("b", "Cowboy 1"), "R2 305.000"));
        app.Overlay.Show(new Caption(3, RadioName.Guard, CaptionState.Receiving, [], new Speaker("c", "Magic"), "R2 GUARD"));
        Picture(overlay, "23-simpleradio-overlay");

        using var page = new CaptionPage(app.Overlay, _ => { });
        Assert.Null(page.Show(true));
        using var http = new HttpClient();
        var now = await http.GetStringAsync(CaptionPage.Address + "now", TestContext.Current.CancellationToken);
        Assert.Contains("\"radioLabel\":\"R2 305.000\"", now);
        overlay.Close();
        return true; // Without a result, nothing waits for this.
    }, TestContext.Current.CancellationToken);

    [Fact]
    public Task A_sound_device_can_be_chosen() => Session.Dispatch(() =>
    {
        var app = Create();
        var main = new MainViewModel(app);
        var window = new MainWindow(app) { DataContext = main };
        window.Show();
        IReadOnlyList<string> devices = ["Headphones (USB Audio)"];
        var finished = false;
        var wizard = new WizardViewModel(app, () => finished = true, () => [], () => devices) { ModelReady = true };
        main.Wizard = wizard;
        wizard.NextCommand.Execute(null);
        (wizard.PlaysBms, wizard.PlaysOther, wizard.UseDevice) = (false, true, true);
        Assert.False(wizard.NextCommand.CanExecute(null));
        devices = [.. devices, "CABLE Input (VB-Audio Virtual Cable)"];
        wizard.FindDevicesCommand.Execute(null);
        wizard.SelectedDevice = devices[1];
        Picture(window, "18-sound-device");

        var steps = new List<WizardStep>();
        while (!finished)
        {
            wizard.NextCommand.Execute(null);
            if (!finished) steps.Add(wizard.Step);
        }
        Assert.Equal([WizardStep.SpeechModel, WizardStep.Overlay, WizardStep.Test], steps);
        Assert.Equal((VoiceClient.Device, devices[1]), (app.Settings.VoiceClient, app.Settings.ListenDevice));
        Assert.False(app.Settings.UsesBms);

        // Running setup again while it's unplugged keeps the choice.
        devices = ["Headphones (USB Audio)"];
        var again = new WizardViewModel(app, () => { }, () => [], () => devices) { ModelReady = true };
        main.Wizard = again;
        again.NextCommand.Execute(null);
        Picture(window, "18b-sound-device-unplugged");
        Assert.Equal("CABLE Input (VB-Audio Virtual Cable)", again.SelectedDevice);
        Assert.True(again.NextCommand.CanExecute(null));
        window.Close();
    }, TestContext.Current.CancellationToken);

    [Fact]
    public Task Another_voice_app_skips_everything_about_BMS() => Session.Dispatch(() =>
    {
        var app = Create();
        app.Update(s => s with { Replies = s.Replies with { Enabled = true } });
        var main = new MainViewModel(app);
        var window = new MainWindow(app) { DataContext = main };
        window.Show();
        var finished = false;
        IReadOnlyList<VoiceApp> running = [];
        var wizard = new WizardViewModel(app, () => finished = true, () => running) { ModelReady = true };
        main.Wizard = wizard;
        wizard.NextCommand.Execute(null);
        wizard.PlaysBms = false;
        Assert.False(wizard.NextCommand.CanExecute(null)); // Nothing is ticked.
        wizard.PlaysOther = true;
        Assert.True(wizard.UseOther);
        // Nothing to listen to yet.
        Assert.False(wizard.NextCommand.CanExecute(null));
        wizard.OtherProcess = " .exe ";
        Assert.False(wizard.NextCommand.CanExecute(null));
        running = [VoiceApp.For("discord"), new VoiceApp("SomeGame", "SomeGame")];
        wizard.FindAppsCommand.Execute(null);
        wizard.SelectedApp = running[0];
        Assert.Equal("Discord", wizard.OtherProcess);
        Picture(window, "17-another-voice-app");

        var steps = new List<WizardStep>();
        while (!finished)
        {
            wizard.NextCommand.Execute(null);
            if (!finished) steps.Add(wizard.Step);
        }
        Assert.Equal([WizardStep.SpeechModel, WizardStep.Overlay, WizardStep.Test], steps);
        Assert.Equal(("Discord", "Discord"), (app.Settings.ProcessName, app.Settings.ClientName));
        // Kept for going back to BMS, but not used.
        Assert.True(app.Settings.Replies.Enabled);
        Assert.False(app.Settings.RepliesInUse || app.Settings.BriefingInUse || app.Overlay.ShowRadios);

        var home = new MainWindow(app) { DataContext = new MainViewModel(app) };
        home.Show();
        Picture(home, "19-another-voice-app-home");
        home.Close();
        window.Close();
        var overlay = new OverlayWindow(app);
        overlay.Show();
        app.Overlay.Show(new Caption(1, RadioName.Unknown, CaptionState.Receiving, []));
        app.Overlay.Show(new Caption(1, RadioName.Unknown, CaptionState.Final, new WordMarker(null, []).Mark("I'm pushing left, cover me.")));
        app.Overlay.Show(new Caption(2, RadioName.Unknown, CaptionState.Receiving, []));
        Picture(overlay, "20-another-voice-app-overlay");
        overlay.Close();

        // Running setup again shows the same choice, even while the app is closed.
        running = [];
        var again = new WizardViewModel(app, () => { }, () => running);
        again.NextCommand.Execute(null);
        Assert.True(again.PlaysOther && again.UseOther && !again.PlaysBms);
        Assert.Equal("Discord", again.OtherProcess);
        Assert.True(again.NextCommand.CanExecute(null));
    }, TestContext.Current.CancellationToken);

    [Fact]
    public Task The_home_and_settings_screens_open() => Session.Dispatch(() =>
    {
        var app = Create();
        app.Update(s => s with { SetupComplete = true });
        var main = new MainViewModel(app);
        Assert.True(main.ShowHome);
        var window = new MainWindow(app) { DataContext = main };
        window.Show();
        Picture(window, "8-home");

        var tabs = Assert.IsType<TabControl>(((Panel)window.Content!).Children[1]);
        tabs.SelectedIndex = 1;
        Picture(window, "9-settings");
        main.Settings.FontSize = 30;
        Assert.Equal(30, app.Settings.Overlay.FontSize);
        tabs.SelectedIndex = 3;
        Picture(window, "10-help");
        window.Close();
    }, TestContext.Current.CancellationToken);

    [Fact]
    public Task The_overlay_shows_captions_and_grows_to_fit() => Session.Dispatch(() =>
    {
        var app = Create();
        var overlay = new OverlayWindow(app);
        overlay.Show();
        app.Overlay.ShowSamples();
        app.Overlay.Lines.Add(new CaptionLine(new Caption(9, RadioName.Unknown, CaptionState.NotUnderstood, []), DateTime.MaxValue));
        Picture(overlay, "11-overlay-window");
        Assert.True(overlay.Bounds.Height > 150);
        app.Overlay.IsMoving = true;
        Picture(overlay, "12-overlay-moving");
        overlay.Close();
    }, TestContext.Current.CancellationToken);

    [Fact]
    public Task The_overlay_shows_who_is_talking_and_keeps_their_colour() => Session.Dispatch(() =>
    {
        var app = Create();
        var overlay = new OverlayWindow(app);
        overlay.Show();
        Caption From(long id, string peer, string name, RadioName radio, string text) =>
            new(id, radio, CaptionState.Receiving, new WordMarker("Viper1", ["break"]).Mark(text), new Speaker(peer, name));
        Caption[] captions =
        [
            From(1, "a", "Viper 2", RadioName.Uhf, "Viper 2, tally two."),
            From(2, "b", "Cowboy 1", RadioName.Uhf, "Cowboy 1, break left!"),
            From(3, "reconnected", "Viper 2", RadioName.Vhf, "Viper 1, Viper 2, bingo fuel."),
        ];
        foreach (var caption in captions)
        {
            app.Overlay.Show(caption);
            app.Overlay.Show(caption with { State = CaptionState.Final });
        }
        Picture(overlay, "13-overlay-speakers");
        foreach (var caption in captions[..2]) app.Overlay.Show(caption with { State = CaptionState.Final, SteppedOn = true });
        app.Overlay.SteppedOn(new Transmission(RadioName.Uhf), new Speaker("b", "Cowboy 1"));
        Assert.Equal("⚠ Cowboy 1 talked over you on UHF. Others may have missed your call.", app.Overlay.Notice);
        Picture(overlay, "13b-overlay-stepped-on");
        Assert.Equal([0, 1, 0], app.Overlay.Lines.Select(l => l.SpeakerColour));
        overlay.Close();
    }, TestContext.Current.CancellationToken);

    /// <summary>From pressing real (pretend) buttons to OpenFreq getting the speech, with captions off and no speech model.</summary>
    [Fact]
    public Task Buttons_speak_a_reply_and_the_overlay_shows_it() => Session.Dispatch(async () =>
    {
        var app = Create();
        var buttons = new FakeButtons();
        app.UseReplies(new FakeVoice(), buttons);
        app.Update(s => s with { SetupComplete = true, VoiceClient = VoiceClient.OpenFreq, OwnCallsign = "Viper12" });
        var main = new MainViewModel(app);
        var window = new MainWindow(app) { DataContext = main };
        window.Show();
        var tabs = Assert.IsType<TabControl>(((Panel)window.Content!).Children[1]);
        tabs.SelectedIndex = 2;
        Picture(window, "14-replies");
        var overlay = new OverlayWindow(app);
        overlay.Show();

        // Bind a button to each of the seven jobs, in order.
        for (var i = 0; i < 7; i++)
        {
            var changing = main.Replies.Buttons[i].ChangeCommand.ExecuteAsync(null);
            await Task.Delay(60, TestContext.Current.CancellationToken);
            await buttons.PressAsync($"b{i}");
            await changing;
            Assert.Equal($"Button b{i}", main.Replies.Buttons[i].ButtonName);
        }
        app.Update(s => s with { Replies = s.Replies with { Enabled = true } });

        await using var openFreq = new FakeOpenFreq();
        var connecting = OpenFreqAdapter.TryConnectAsync(null, TestContext.Current.CancellationToken, openFreq.PipeName);
        await openFreq.ConnectedAsync();
        using var adapter = (await connecting)!;
        var running = Task.Run(() => adapter.Run(_ => { }, TestContext.Current.CancellationToken), TestContext.Current.CancellationToken);
        app.Replies!.SetSender(adapter);

        await buttons.PressAsync("b1"); // The menu for VHF.
        await Until(() => app.Overlay.Menu is not null);
        Picture(overlay, "15-overlay-menu");
        await buttons.PressAsync("b2"); // Up: Answers.
        await Until(() => app.Overlay.Menu!.Title == "Answers");
        Picture(overlay, "16-overlay-phrases");
        await buttons.PressAsync("b2"); // Up: "copy".
        var (type, header, samples) = await openFreq.ReadAsync();
        Assert.Equal(('R', "Radio2", FakeVoice.Length), (type, header!.Value.GetProperty("radio").GetString(), samples));
        await Until(() => app.Overlay.Replies.Count == 1 && app.Overlay.Replies[0].Update.State == ReplyState.Sending);
        Assert.Equal("▶ Saying on VHF: Viper12, copy", app.Overlay.Replies[0].Text);

        await buttons.PressAsync("b6"); // Stop.
        Assert.Equal('X', (await openFreq.ReadAsync()).Type);
        await openFreq.DoneAsync(header.Value.GetProperty("id").GetInt32(), false);
        await Until(() => app.Overlay.Replies[0].Update.State == ReplyState.Cancelled);

        main.Replies.Typed = "Hello";
        main.Replies.SendUhfCommand.Execute(null);
        header = (await openFreq.ReadAsync()).Header;
        await openFreq.DoneAsync(header!.Value.GetProperty("id").GetInt32(), true);
        await Until(() => app.Overlay.Replies.Count == 2 && app.Overlay.Replies[1].Update.State == ReplyState.Sent);
        Picture(overlay, "17-overlay-replies");

        overlay.Close();
        window.Close();
        await app.QuitAsync();
        await openFreq.DisposeAsync();
        await running;
        return true; // Without a result, Dispatch wouldn't wait for the end.
    }, TestContext.Current.CancellationToken);

    [Fact]
    public Task Phrases_can_be_edited_and_shared() => Session.Dispatch(() =>
    {
        var app = Create();
        var replies = new RepliesViewModel(app);
        replies.Layers[1].MoveUpCommand.Execute(null);
        replies.Layers[0].Name = "Seen";
        replies.Layers[0].Phrases[0].RemoveCommand.Execute(null);
        replies.Layers[1].AddPhraseCommand.Execute(null);
        replies.Layers[1].Phrases[^1].Text = "Mine";
        replies.SavePhrasesCommand.Execute(null);
        var saved = app.Settings.Replies.Phrases.Layers;
        Assert.Equal(("Seen", "{callsign}, no joy", "Answers", "Mine"), (saved[0].Name, saved[0].Phrases[0].Text, saved[1].Name, saved[1].Phrases[^1].Text));

        var file = Path.Combine(_folder, "phrases.json");
        replies.Export(file);
        replies.UseStarterCommand.Execute(null);
        Assert.Equal("Answers", replies.Layers[0].Name);
        replies.Import(file);
        Assert.Equal("Seen", replies.Layers[0].Name);
        File.WriteAllText(file, "not phrases");
        replies.Import(file);
        Assert.Contains("isn't a NordoBMS phrase file", replies.Message);
        Assert.Equal("Seen", replies.Layers[0].Name);
    }, TestContext.Current.CancellationToken);

    [Fact]
    public Task Recording_needs_consent_each_time_and_is_always_shown() => Session.Dispatch(async () =>
    {
        var app = Create();
        app.Update(s => s with { SetupComplete = true });
        var main = new MainViewModel(app);
        var recorder = new RecorderViewModel(app, _folder);
        Assert.False(recorder.ToggleCommand.CanExecute(null));
        recorder.EveryoneAgreed = true;
        recorder.ToggleCommand.Execute(null);
        await Until(() => app.Overlay.IsRecording && recorder.IsRecording);

        app.Overlay.ShowSamples();
        var overlay = new OverlayWindow(app);
        overlay.Show();
        Picture(overlay, "15-recording-overlay");
        overlay.Close();
        var window = new MainWindow(app) { DataContext = main, Height = 1100 };
        window.Show();
        Assert.IsType<TabControl>(((Panel)window.Content!).Children[1]).SelectedIndex = 3;
        Picture(window, "16-recording-help");
        window.Close();

        // Turning captions off ends it, because the next flight may have different people.
        app.Start();
        await app.StopAsync();
        await Until(() => !app.Overlay.IsRecording && !recorder.IsRecording);
        Assert.False(recorder.EveryoneAgreed);
        Assert.False(recorder.ToggleCommand.CanExecute(null));
        Assert.True(File.Exists(Path.Combine(recorder.Folder!, "words.txt")));
        return true;
    }, TestContext.Current.CancellationToken);

    /// <summary>With IVC and no captions: from typing a reply to BMS's key and the cable.</summary>
    [Fact]
    public Task Replies_go_through_IVC() => Session.Dispatch(async () =>
    {
        var keys = Path.Combine(_folder, "BMS - Mine.key");
        await File.WriteAllTextAsync(keys, FakeBms.Keys);
        var bms = new FakeBms(keys);
        var app = Create();
        app.UseReplies(new FakeVoice(), new FakeButtons(), new CableService(() => app.Settings.Replies, new FakeSounds(bms)
        {
            Names = { [AudioDirection.Playback] = ["CABLE Input (VB-Audio Virtual Cable)"], [AudioDirection.Recording] = ["CABLE Output (VB-Audio Virtual Cable)"] },
        }, bms.Memory, bms, () => true), bms.Memory);
        app.Update(s => s with { VoiceClient = VoiceClient.Ivc, Replies = s.Replies with { PressesKey = true } });
        var replies = new RepliesViewModel(app);
        Assert.Equal("Spoken replies are off.", replies.Status);
        replies.Enabled = true;
        Assert.Equal("Waiting for IVC to start.", replies.Status);

        using var ivc = FakeIvc.Start(_folder);
        await Until(() => app.Replies!.Connected);
        Assert.StartsWith("✓ IVC is running", replies.Status);
        Assert.True(replies.NeedsCable);
        replies.Typed = "Fuel {fuel}";
        replies.SendVhfCommand.Execute(null);
        await Until(() => app.Overlay.Replies is [{ Update.State: ReplyState.Sent }]);
        Assert.Equal("✓ Sent on VHF: Fuel 5.2", app.Overlay.Replies[0].Text);
        Assert.Equal(0x58, Assert.Single(bms.Pressed).Code);
        Assert.Equal(FakeVoice.Length, bms.Played);

        bms.InCockpit = false;
        replies.Typed = "Hello";
        replies.SendUhfCommand.Execute(null);
        await Until(() => app.Overlay.Replies.Count == 2 && app.Overlay.Replies[1].Update.State == ReplyState.Failed);
        Assert.EndsWith("Replies only work in the cockpit.", app.Overlay.Replies[1].Text);
        await app.QuitAsync();
        return true;
    }, TestContext.Current.CancellationToken);

    /// <summary>The page for VR shows the same things as the overlay.</summary>
    [Fact]
    public Task The_caption_page_shows_the_overlay() => Session.Dispatch(async () =>
    {
        var ct = TestContext.Current.CancellationToken;
        var app = Create();
        var settings = new SettingsViewModel(app) { CaptionPage = true };
        Assert.Null(settings.PageProblem);
        using var http = new HttpClient { BaseAddress = new Uri(CaptionPage.Address) };
        Assert.Contains("<html", await http.GetStringAsync("/", ct));
        Assert.Equal(System.Net.HttpStatusCode.NotFound, (await http.GetAsync("/settings.json", ct)).StatusCode);

        app.Overlay.ShowSamples();
        app.Overlay.Show(new Caption(9, RadioName.Vhf, CaptionState.Final, [new CaptionWord("Copy")], new Speaker("p", "<b>Cowboy 1</b>")) { SteppedOn = true });
        app.Overlay.Show(new ReplyUpdate(1, RadioName.Uhf, "Viper 2, copy", ReplyState.Sending) { Held = true, Said = 8 });
        app.Overlay.Notify("✓ Briefing read");
        app.Overlay.Menu = new MenuView(RadioName.Uhf, "Answers", "Copy", "Wilco", null, null);
        var now = await http.GetStringAsync("/now", ct);
        if (Environment.GetEnvironmentVariable("NORDO_SCREENSHOTS") is { } folder) await File.WriteAllTextAsync(Path.Combine(folder, "now.json"), now, ct);
        using var json = System.Text.Json.JsonDocument.Parse(now);
        Assert.Equal(5, json.RootElement.GetProperty("lines").GetArrayLength());
        Assert.True(json.RootElement.GetProperty("lines")[4].GetProperty("steppedOn").GetBoolean());
        var reply = json.RootElement.GetProperty("replies")[0];
        Assert.Equal(("▶ Keep holding UHF: ", "Viper 2,", " copy"), (reply.GetProperty("lead").GetString(), reply.GetProperty("said").GetString(), reply.GetProperty("unsaid").GetString()));
        Assert.Equal("vhf", json.RootElement.GetProperty("lines")[4].GetProperty("radio").GetString());
        Assert.Equal("ownCallsign", json.RootElement.GetProperty("lines")[0].GetProperty("words")[0].GetProperty("emphasis").GetString());

        // Another website could point its own name at this PC, so any name but localhost is refused.
        using var disguised = new HttpRequestMessage(HttpMethod.Get, "/now") { Headers = { Host = "example.com" } };
        Assert.False((await http.SendAsync(disguised, ct)).IsSuccessStatusCode);

        settings.CaptionPage = false;
        await Assert.ThrowsAsync<HttpRequestException>(() => http.GetStringAsync("/", ct));
        return true;
    }, TestContext.Current.CancellationToken);

    private static async Task Until(Func<bool> ready)
    {
        for (var i = 0; i < 250 && !ready(); i++) await Task.Delay(20);
        Assert.True(ready());
    }

    private sealed class FakeVoice : ISpeechVoice
    {
        public const int Length = 4800;
        public Speech Render(string text) => new(new short[Length], []);
    }

    private static Dictionary<Game, GameSighting> Seen(GameSighting bms, GameSighting dcs) => new() { [Game.Bms] = bms, [Game.Dcs] = dcs };

    private static Settings BothGames(Settings settings) =>
        settings.Playing(new Dictionary<Game, VoiceClient> { [Game.Bms] = VoiceClient.Ivc, [Game.Dcs] = VoiceClient.Srs }) with { SetupComplete = true };

    [Fact]
    public Task Setup_asks_about_every_game() => Session.Dispatch(() =>
    {
        var app = Create();
        app.UseReplies(new FakeVoice(), new FakeButtons(), Cable());
        var main = new MainViewModel(app);
        var window = new MainWindow(app) { DataContext = main, Height = 1300 };
        window.Show();
        var wizard = new WizardViewModel(app, () => { }, () => [], () => []) { ModelReady = true, WantsReplies = true };
        main.Wizard = wizard;
        Assert.True(app.IsSettingUp);
        wizard.NextCommand.Execute(null);
        wizard.PlaysDcs = wizard.UseIvc = true;
        Picture(window, "26-two-games");
        var steps = new List<WizardStep>();
        while (wizard.Step != WizardStep.Replies)
        {
            wizard.NextCommand.Execute(null);
            steps.Add(wizard.Step);
        }
        Assert.Contains(WizardStep.FindBms, steps);
        Assert.True(wizard.Cable is { IsIvc: true, IsSrs: true });
        Picture(window, "27-two-games-replies");
        Assert.Equal([Game.Bms, Game.Dcs], app.Settings.Games);
        window.Close();
    }, TestContext.Current.CancellationToken);

    [Fact]
    public Task Changes_to_the_game_being_played() => Session.Dispatch(async () =>
    {
        var app = Create();
        app.Update(s => BothGames(s) with { OwnCallsign = "Viper 1", Overlay = s.Overlay with { X = 10, Y = 20 } });
        app.Update(Game.Dcs, s => s with { OwnCallsign = "Cowboy 2", Overlay = s.Overlay with { X = 300, Y = 40 } });
        var main = new MainViewModel(app);
        var window = new MainWindow(app) { DataContext = main };
        window.Show();
        var overlay = new OverlayWindow(app);
        overlay.Show();
        Assert.Equal(new PixelPoint(10, 20), overlay.Position);
        Picture(window, "28-two-games-home");

        var dcs = Seen(default, new(Running: true, VoiceRunning: false, InFront: true));
        await app.SeeAsync(dcs);
        Assert.Equal(Game.Bms, app.Settings.Game); // It might only be starting.
        main.Settings.Callsigns = "mako"; // Typed, but not saved.
        await app.SeeAsync(dcs);
        Assert.Equal((Game.Dcs, "Cowboy 2"), (app.Settings.Game, app.Settings.OwnCallsign));
        Assert.Equal(new PixelPoint(300, 40), overlay.Position);
        Assert.Equal(["mako"], app.Settings.For(Game.Bms).Callsigns);
        Assert.Empty(app.Settings.Callsigns);
        Assert.True(main.UsesSrs && !main.UsesBms);
        Assert.Equal((Game.Dcs, Game.Dcs), (main.Settings.SelectedGame?.Game, main.Replies.SelectedGame?.Game));

        // Chosen by hand, it stays.
        await app.ChooseAsync(Game.Bms);
        for (var i = 0; i < 3; i++) await app.SeeAsync(dcs);
        Assert.Equal(Game.Bms, app.Settings.Game);
        await app.ChooseAsync(null);
        await app.SeeAsync(dcs);
        Assert.Equal(Game.Dcs, app.Settings.Game);

        // Nor does it change during setup, or while the overlay is being placed.
        var bms = Seen(new(true, true, true), default);
        app.IsSettingUp = true;
        for (var i = 0; i < 3; i++) await app.SeeAsync(bms);
        app.IsSettingUp = false;
        app.Overlay.IsMoving = true;
        for (var i = 0; i < 3; i++) await app.SeeAsync(bms);
        Assert.Equal(Game.Dcs, app.Settings.Game);
        app.Overlay.IsMoving = false;
        window.Close();
        overlay.Close();
        return true;
    }, TestContext.Current.CancellationToken);

    /// <summary>With programs that have the real names, and replies, because captions would need the speech model.</summary>
    [Fact]
    public Task Starting_a_game_connects_to_its_voice_app() => Session.Dispatch(async () =>
    {
        var app = Create();
        app.UseReplies(new FakeVoice(), new FakeButtons(), Cable());
        app.Update(s => BothGames(s) with { OwnCallsign = "Viper 1" });
        app.Update(s => s with { Replies = s.Replies with { Enabled = true } });
        using var stop = new CancellationTokenSource();
        var following = app.FollowGamesAsync(stop.Token);
        await app.RestartAsync();
        using (FakeIvc.Start(_folder, "SR-ClientRadio"))
        {
            await Until(() => app.Settings.Game == Game.Dcs && app.Replies!.Connected);
            Assert.Equal("", app.Settings.OwnCallsign);
            // SimpleRadio is still open when BMS starts.
            using var bms = FakeIvc.Start(_folder, "Falcon BMS");
            using var ivc = FakeIvc.Start(_folder);
            await Until(() => app.Settings.Game == Game.Bms && app.Replies!.Connected);
            Assert.Equal("Viper 1", app.Settings.OwnCallsign);
        }
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => following);
        await app.QuitAsync();
        return true;
    }, TestContext.Current.CancellationToken);

    [Fact]
    public Task Says_over_the_game_when_its_voice_app_is_not_running() => Session.Dispatch(async () =>
    {
        var app = Create();
        app.Update(s => s with { VoiceClient = VoiceClient.Srs, SetupComplete = true });
        var alone = new Dictionary<Game, GameSighting> { [Game.Dcs] = new(Running: true, VoiceRunning: false, InFront: true) };
        for (var i = 0; i < 20; i++) await app.SeeAsync(alone);
        Assert.Null(app.Overlay.Notice); // Captions are off, so the pilot isn't expecting any.
        app.Start();
        for (var i = 0; i < 14; i++) await app.SeeAsync(alone);
        Assert.Null(app.Overlay.Notice);
        await app.SeeAsync(alone);
        Assert.Equal("⚠ DCS World is running, but SimpleRadio isn't. Nothing is captioned until it starts.", app.Overlay.Notice);
        await app.QuitAsync();
        return true;
    }, TestContext.Current.CancellationToken);

    [Fact]
    public Task Each_game_has_its_own_tabs() => Session.Dispatch(() =>
    {
        var app = Create();
        app.UseReplies(new FakeVoice(), new FakeButtons(), Cable());
        app.Update(s => BothGames(s) with { OwnCallsign = "Viper 1" });
        var main = new MainViewModel(app);
        var window = new MainWindow(app) { DataContext = main, Height = 1300 };
        window.Show();
        var tabs = Assert.IsType<TabControl>(((Panel)window.Content!).Children[1]);

        tabs.SelectedIndex = 1;
        main.Settings.SelectedGame = main.Settings.Games[1];
        Assert.Equal("", main.Settings.OwnCallsign);
        main.Settings.OwnCallsign = "Cowboy 2";
        Dispatcher.UIThread.RunJobs();
        Picture(window, "29-two-games-settings");
        main.Settings.SelectedGame = main.Settings.Games[0];
        Assert.Equal("Viper 1", main.Settings.OwnCallsign);
        Assert.Equal((Game.Bms, "Cowboy 2"), (app.Settings.Game, app.Settings.For(Game.Dcs).OwnCallsign));

        tabs.SelectedIndex = 2;
        main.Replies.Enabled = true;
        Assert.DoesNotContain(main.Replies.Buttons, b => b.Label.Contains("VHF")); // The pilot's own key chooses the radio.
        main.Replies.PressesKey = true;
        Assert.Contains(main.Replies.Buttons, b => b.Label.Contains("VHF"));
        main.Replies.SelectedGame = main.Replies.Games[1];
        Assert.DoesNotContain(main.Replies.Buttons, b => b.Label.Contains("VHF"));
        Assert.True(main.Replies.Cable is { IsSrs: true, IsBms: false });
        main.Replies.Typed = "Hello";
        main.Replies.SendUhfCommand.Execute(null);
        Assert.Contains("set to Falcon BMS now", main.Replies.Message);
        Dispatcher.UIThread.RunJobs();
        Picture(window, "30-two-games-replies-tab");
        window.Close();
    }, TestContext.Current.CancellationToken);

    /// <summary>From choosing a key to a reply on the radio, with SimpleRadio's reports arriving on their real port.</summary>
    [Fact]
    public Task Replies_go_through_SimpleRadio() => Session.Dispatch(async () =>
    {
        using var srs = new FakeSrs(SrsFeed.Port);
        var keys = new SrsKeys(srs);
        var buttons = new FakeButtons();
        var app = Create();
        app.Update(s => s with { VoiceClient = VoiceClient.Srs, SetupComplete = true, OwnCallsign = "Viper 2", Replies = s.Replies with { PressesKey = true } });
        app.UseReplies(new FakeVoice(), buttons, new CableService(() => app.Settings.Replies, new FakeSounds(keys)
        {
            Names = { [AudioDirection.Playback] = ["CABLE Input (VB-Audio Virtual Cable)"], [AudioDirection.Recording] = ["CABLE Output (VB-Audio Virtual Cable)"] },
        }, new FakeBms("none").Memory, keys, () => false, () => true, button => button.Id.StartsWith("key:") ? new KeyPress(int.Parse(button.Id[4..])) : null));
        var main = new MainViewModel(app);
        Assert.True(main.CanReply);
        var replies = new RepliesViewModel(app) { Enabled = true };
        Assert.Contains("needs to know SimpleRadio's transmit key", replies.Status);
        Assert.Equal("Open the menu", replies.Buttons[0].Label);
        Assert.DoesNotContain(replies.Buttons, b => b.Label.Contains("VHF"));

        // A joystick button can't be pressed for the pilot, and a reply button would answer itself.
        var cable = new CableSetupViewModel(app, game => game == Game.Dcs) { SecondsToSwitch = 0 };
        async Task<string> Choose(string id)
        {
            var choosing = cable.ChooseSrsKeyCommand.ExecuteAsync(null);
            await buttons.PressAsync(id);
            await choosing;
            return cable.SrsKeyStatus;
        }
        Assert.Contains("can't press", await Choose("pad:1"));
        app.Update(s => s with { Replies = s.Replies.With(new Bind(new("key:30", "A"), ReplyAction.MenuUhf)).With(new Bind(new("pad:up", "Up"), ReplyAction.Up)) });
        Assert.Contains("one of your reply buttons", await Choose("key:30"));
        Assert.Contains("will press", await Choose("key:31"));
        Assert.Equal(31, app.Settings.Replies.SrsKey);
        await cable.SetSpareKeyCommand.ExecuteAsync(null);
        Assert.Equal(CableService.SpareKey.Code, app.Settings.Replies.SrsKey);
        Assert.Contains("pressed F13", cable.SrsKeyStatus);
        Assert.Contains("show F11", cable.SrsKeyStatus);
        Assert.Equal(1, keys.Presses);

        using var reports = FakeSrs.Repeat(() => srs.Send());
        using var client = FakeIvc.Start(_folder, "SR-ClientRadio");
        await Until(() => app.Replies!.Connected);
        replies.Reload();
        Assert.StartsWith("✓ SimpleRadio is running", replies.Status);
        await Until(() => app.Replies!.Sender!.RadioLabel(RadioName.Unknown) is not null);
        app.Replies!.Press("key:30");
        Assert.Equal("Reply on R1 251.000   Choose a layer", app.Overlay.MenuTitle);
        app.Replies.Press("pad:up");
        app.Replies.Press("pad:up");
        await Until(() => app.Overlay.Replies is [{ Update.State: ReplyState.Sent or ReplyState.Failed }]);
        Assert.StartsWith("✓ Sent on R1 251.000: ", app.Overlay.Replies[0].Text);
        Assert.Equal((2, FakeVoice.Length), (keys.Presses, keys.Played));

        // The pilot transmits instead, and NordoBMS presses nothing.
        replies.WaitsForPilot = true;
        main.Replies.Reload();
        Assert.Equal("Open the menu", replies.Buttons[0].Label);
        Assert.False(replies.Cable.ShowsSrsKey);
        app.Replies.Press("key:30");
        Assert.Equal("Reply   Choose a layer", app.Overlay.MenuTitle);
        app.Replies.Press("pad:up");
        app.Replies.Press("pad:up");
        await Until(() => app.Overlay.Replies.Any(r => r.Update.State == ReplyState.Ready));
        var held = app.Overlay.Replies.Single(r => r.Update.Held);
        Assert.StartsWith("● Hold your transmit key to say: Viper 2", held.Text);
        srs.Transmitting = true;
        await Until(() => held.Update.State is ReplyState.Sent or ReplyState.Partial);
        Assert.StartsWith("✓ Let go. Said on R1 251.000: Viper 2", held.Text);
        srs.Transmitting = false;
        Assert.Equal((2, 2 * FakeVoice.Length), (keys.Presses, keys.Played));

        var window = new MainWindow(app) { DataContext = main, Height = 1500 };
        window.Show();
        Assert.IsType<TabControl>(((Panel)window.Content!).Children[1]).SelectedIndex = 2;
        Dispatcher.UIThread.RunJobs();
        window.GetVisualDescendants().OfType<Expander>().First().IsExpanded = true;
        Picture(window, "24-simpleradio-replies");
        window.Close();
        app.Replies.Press("key:30");
        foreach (var (state, said) in new[] { (ReplyState.Ready, 0), (ReplyState.Sending, 11), (ReplyState.Sent, 0), (ReplyState.Partial, 8) })
            app.Overlay.Show(new ReplyUpdate(-said - (int)state, RadioName.Uhf, "Viper 2, tally two", state) { Held = true, Said = said });
        var overlay = new OverlayWindow(app);
        overlay.Show();
        Picture(overlay, "25-simpleradio-menu");
        overlay.Close();
        await app.QuitAsync();
        return true;
    }, TestContext.Current.CancellationToken);

    /// <summary>SimpleRadio transmits while its key is down.</summary>
    private sealed class SrsKeys(FakeSrs srs) : IKeys, IAudioOutput
    {
        public int Presses { get; private set; }
        public int Played { get; private set; }
        public void Prepare() { }

        public void Hold(KeyPress key, TimeSpan atMost)
        {
            Assert.Equal(CableService.SpareKey, key);
            (srs.Transmitting, Presses) = (true, Presses + 1);
        }

        public void Release(KeyPress key) => srs.Transmitting = false;

        public Task PlayAsync(short[] audio, CancellationToken ct)
        {
            Assert.True(srs.Transmitting);
            Played += audio.Length;
            return Task.CompletedTask;
        }
    }

    private sealed class FakeButtons : IButtonSource
    {
        private volatile string? _held;
        public IReadOnlyCollection<Nordo.Core.Replies.Button> Held(IReadOnlySet<string>? wanted) =>
            _held is { } id && wanted?.Contains(id) != false ? [new(id, $"Button {id}")] : [];
        public void FindControllers() { }
        public void Dispose() { }

        public async Task PressAsync(string id)
        {
            await Task.Delay(50);
            _held = id;
            await Task.Delay(50);
            _held = null;
        }
    }

    [Fact]
    public Task The_overlay_resizes_with_the_mouse() => Session.Dispatch(() =>
    {
        var app = Create();
        var main = new MainViewModel(app);
        var home = new MainWindow(app) { DataContext = main };
        home.Show();
        var overlay = new OverlayWindow(app);
        overlay.Show();

        void Drag(double from, double to)
        {
            overlay.MouseDown(new Point(from, 60), MouseButton.Left);
            overlay.MouseMove(new Point(to, 60));
            overlay.MouseUp(new Point(to, 60), MouseButton.Left);
        }

        Drag(615, 715);
        Assert.Equal(620, app.Settings.Overlay.Width); // Only while it's being moved.

        app.Overlay.ShowSamples();
        app.Overlay.IsMoving = true;
        overlay.CaptureRenderedFrame();
        Drag(615, 748);
        Assert.Equal((753, 753), (app.Settings.Overlay.Width, overlay.Width));

        overlay.CaptureRenderedFrame();
        var right = overlay.Position.X + 753;
        Drag(5, 58);
        Assert.Equal(700, app.Settings.Overlay.Width);
        Assert.Equal(right, overlay.Position.X + 700); // The other side stays put.

        overlay.CaptureRenderedFrame();
        Drag(695, 10);
        Assert.Equal(OverlaySettings.MinWidth, app.Settings.Overlay.Width);

        overlay.MouseWheel(new Point(100, 60), new Vector(0, 1));
        Assert.Equal(23, app.Settings.Overlay.FontSize);

        // The settings screen must follow, or its next change would undo this.
        main.Settings.MaxLines = 4;
        Assert.Equal((300, 23, 4), (app.Settings.Overlay.Width, app.Settings.Overlay.FontSize, app.Settings.Overlay.MaxLines));
        overlay.Close();
        home.Close();
    }, TestContext.Current.CancellationToken);

    [Fact]
    public Task The_app_shows_when_a_briefing_is_printed() => Session.Dispatch(() =>
    {
        var folder = FakeBmsFolder("");
        var file = Path.Combine(folder, "User", "Briefings", "briefing.txt");
        var app = Create();
        app.Update(s => s with { SetupComplete = true, BmsFolder = folder });
        var main = new MainViewModel(app);
        var window = new MainWindow(app) { DataContext = main };
        window.Show();
        var overlay = new OverlayWindow(app);
        overlay.Show();
        void Look(DateTime? bmsStarted, bool announce = true) =>
            app.SetBriefing(BriefingStatus.Check(folder, true, bmsStarted, DateTime.Now), announce);

        Look(null, announce: false);
        Assert.Contains("No briefing printed yet", main.BriefingTitle);

        File.Copy(Path.Combine(AppContext.BaseDirectory, "briefing.txt"), file);
        File.SetLastWriteTime(file, DateTime.Now.AddMinutes(-1));
        Look(DateTime.Now.AddMinutes(-10));
        Assert.Equal("✓ Briefing printed for Mako5", main.BriefingTitle);
        Assert.Contains("Mako, Cyborg, Gamble, Sentry, Copper", main.BriefingDetail);
        Assert.Equal("✓ Briefing read: Mako5, 5 callsigns", app.Overlay.Notice);
        Picture(window, "13-briefing");
        Picture(overlay, "14-briefing-notice");

        Look(DateTime.Now); // BMS was restarted after it was printed.
        Assert.Contains("looks old", main.BriefingTitle);

        File.WriteAllText(file, "<html></html>");
        Look(null);
        Assert.Contains("couldn't be read", main.BriefingTitle);
        Assert.StartsWith("✗", app.Overlay.Notice);
        window.Close();
        overlay.Close();
    }, TestContext.Current.CancellationToken);

    [Theory]
    [InlineData(11, BriefingState.Ready)]
    [InlineData(13, BriefingState.Old)]
    public void A_briefing_from_an_earlier_day_is_old(int hours, BriefingState expected)
    {
        var folder = FakeBmsFolder("");
        var file = Path.Combine(folder, "User", "Briefings", "briefing.txt");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "briefing.txt"), file);
        var now = DateTime.Now;
        File.SetLastWriteTime(file, now.AddHours(-hours));
        Assert.Equal(expected, BriefingStatus.Check(folder, true, null, now).State);
    }

    [Fact]
    public void A_notice_leaves_by_itself()
    {
        var now = DateTime.UnixEpoch;
        var overlay = new OverlayViewModel(new OverlaySettings(), () => now);
        overlay.Notify("Hello");
        overlay.Tidy();
        Assert.NotNull(overlay.Notice);
        now = now.AddSeconds(8);
        overlay.Tidy();
        Assert.Null(overlay.Notice);
    }

    [Fact]
    public void Captions_leave_after_their_time_and_late_words_do_not_bring_them_back()
    {
        var now = DateTime.UnixEpoch;
        var overlay = new OverlayViewModel(new OverlaySettings { SecondsVisible = 10, MaxLines = 2 }, () => now);
        Caption Line(long id, CaptionState state) => new(id, RadioName.Uhf, state, []);

        overlay.Show(Line(1, CaptionState.Receiving));
        now = now.AddSeconds(15);
        overlay.Tidy();
        Assert.Single(overlay.Lines); // Someone is still talking.

        overlay.Show(Line(1, CaptionState.Final));
        now = now.AddSeconds(10);
        overlay.Tidy();
        Assert.Empty(overlay.Lines);

        overlay.Show(Line(1, CaptionState.Partial));
        Assert.Empty(overlay.Lines);

        for (var id = 2; id < 5; id++) overlay.Show(Line(id, CaptionState.Final));
        Assert.Equal([3, 4], overlay.Lines.Select(l => l.Caption.Id));
    }

    [Fact]
    public async Task Diagnostics_leave_out_callsigns()
    {
        var app = Create();
        app.Update(s => s with { OwnCallsign = "Secretname1", Callsigns = ["hiddenname"], ListenDevice = "Headphones (Someone's earbuds)" });
        app.Log.Write("Something failed.");
        using var file = new MemoryStream();
        await app.ExportDiagnosticsAsync(file);

        using var zip = new ZipArchive(file);
        var all = string.Concat(zip.Entries.Select(e => new StreamReader(e.Open()).ReadToEnd()));
        Assert.Contains("Something failed.", all);
        Assert.DoesNotContain("Secretname", all);
        Assert.DoesNotContain("hiddenname", all);
        Assert.DoesNotContain("earbuds", all);
    }

    public void Dispose() => Directory.Delete(_folder, true);

    private static void Picture(Window window, string name)
    {
        var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        if (Environment.GetEnvironmentVariable("NORDO_SCREENSHOTS") is { Length: > 0 } folder)
            frame.Save(Path.Combine(folder, name + ".png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
    }

    private static class TestApp
    {
        public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<Nordo.App.App>().UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
    }
}
