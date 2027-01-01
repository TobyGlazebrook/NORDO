// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.IO.Compression;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Nordo.App;
using Nordo.App.Platform;
using Nordo.App.ViewModels;
using Nordo.App.Views;
using Nordo.Core.Captions;
using Nordo.Core.Radio;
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

    private string FakeBms(string ivcSettings)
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
        var folder = FakeBms("tone = 0\r\n#offset = 0\r\n");
        var app = Create();
        var main = new MainViewModel(app);
        var window = new MainWindow(app) { DataContext = main };
        window.Show();
        var wizard = Assert.IsType<WizardViewModel>(main.Wizard);
        Picture(window, "1-welcome");

        wizard.NextCommand.Execute(null);
        wizard.UseFolder(_folder);
        Assert.NotNull(wizard.FindProblem);
        wizard.UseFolder(folder);
        Assert.Null(wizard.FindProblem);
        Picture(window, "2-find-bms");

        wizard.NextCommand.Execute(null);
        Picture(window, "3-voice-client");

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
        wizard.ShowResult(new CaptureTestResult("Viper 2, bandit, 040, 25 miles, hot.", "Falcon 3, break left.", null));
        Picture(window, "7-test");
        window.Close();
    }, TestContext.Current.CancellationToken);

    [Fact]
    public Task OpenFreq_skips_the_IVC_step() => Session.Dispatch(() =>
    {
        var folder = FakeBms("");
        var wizard = new WizardViewModel(Create(), () => { });
        wizard.UseFolder(folder);
        wizard.UseOpenFreq = true;
        wizard.Step = WizardStep.VoiceClient;
        wizard.NextCommand.Execute(null);
        Assert.Equal(WizardStep.SpeechModel, wizard.Step);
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
        tabs.SelectedIndex = 2;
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
        app.Update(s => s with { OwnCallsign = "Secretname1", Callsigns = ["hiddenname"] });
        app.Log.Write("Something failed.");
        using var file = new MemoryStream();
        await app.ExportDiagnosticsAsync(file);

        using var zip = new ZipArchive(file);
        var all = string.Concat(zip.Entries.Select(e => new StreamReader(e.Open()).ReadToEnd()));
        Assert.Contains("Something failed.", all);
        Assert.DoesNotContain("Secretname", all);
        Assert.DoesNotContain("hiddenname", all);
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
