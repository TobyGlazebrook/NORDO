// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Nordo.App.Platform;
using Nordo.Core.Audio;
using Nordo.Core.Bms;
using Nordo.Core.Captions;
using Nordo.Core.Setup;
using Nordo.Core.Speech;

namespace Nordo.App.ViewModels;

public enum WizardStep { Welcome, VoiceClient, FindBms, PrepareIvc, SpeechModel, Overlay, Replies, Test }

/// <summary>Walks through setup. Each step can be repeated safely, and every result is shown rather than heard.</summary>
public sealed partial class WizardViewModel : ObservableObject
{
    private readonly AppController _app;
    private readonly Action _finished;
    private readonly Func<IReadOnlyList<VoiceApp>> _runningApps;
    private readonly Func<IReadOnlyList<string>> _soundDevices;
    private CancellationTokenSource? _work;

    /// <param name="runningApps">Only tests pretend, here and with the sound devices.</param>
    public WizardViewModel(AppController app, Action finished, Func<IReadOnlyList<VoiceApp>>? runningApps = null,
        Func<IReadOnlyList<string>>? soundDevices = null)
    {
        _app = app;
        _finished = finished;
        _runningApps = runningApps ?? VoiceApp.Running;
        _soundDevices = soundDevices ?? (() => OperatingSystem.IsWindows() ? AudioDevice.Names(AudioDirection.Playback) : []);
        foreach (var install in BmsInstall.Find()) Installs.Add(install);
        if (app.Settings.BmsFolder is { } folder && BmsInstall.IsValid(folder) && Installs.All(i => i.Folder != folder))
            Installs.Insert(0, new BmsInstall(folder));
        SelectedInstall = Installs.FirstOrDefault(i => i.Folder == app.Settings.BmsFolder) ?? Installs.FirstOrDefault();
        PlaysBms = app.Settings.Games.Contains(Game.Bms);
        PlaysDcs = app.Settings.Games.Contains(Game.Dcs);
        PlaysOther = app.Settings.Games.Contains(Game.Other);
        BmsClient = app.Settings.For(Game.Bms).VoiceClient;
        OtherClient = app.Settings.For(Game.Other).VoiceClient;
        OtherProcess = app.Settings.OtherProcess;
        SelectedDevice = app.Settings.ListenDevice is { Length: > 0 } device ? device : null;
        FindDevices();
        OpenFreqProcess = app.Settings.OpenFreqProcess;
        FontSize = app.Settings.Overlay.FontSize;
        WantsReplies = app.Settings.Replies.Enabled;
        Cable = new CableSetupViewModel(app, game => app.Settings.Games.Contains(game));
        ModelReady = app.Models.Ready;
        // The overlay's text size can also be changed by scrolling over it.
        app.Overlay.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(OverlayViewModel.Settings)) FontSize = app.Overlay.Settings.FontSize;
        };
    }

    public CableSetupViewModel Cable { get; }

    [ObservableProperty]
    public partial bool WantsReplies { get; set; }

    public ObservableCollection<BmsInstall> Installs { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsWelcome), nameof(IsFindBms), nameof(IsVoiceClient), nameof(IsPrepareIvc),
        nameof(IsSpeechModel), nameof(IsOverlay), nameof(IsReplies), nameof(IsTest), nameof(Progress), nameof(NextText), nameof(StepTitle))]
    [NotifyCanExecuteChangedFor(nameof(NextCommand), nameof(BackCommand))]
    public partial WizardStep Step { get; set; }

    public bool IsWelcome => Step == WizardStep.Welcome;
    public bool IsFindBms => Step == WizardStep.FindBms;
    public bool IsVoiceClient => Step == WizardStep.VoiceClient;
    public bool IsPrepareIvc => Step == WizardStep.PrepareIvc;
    public bool IsSpeechModel => Step == WizardStep.SpeechModel;
    public bool IsOverlay => Step == WizardStep.Overlay;
    public bool IsReplies => Step == WizardStep.Replies;
    public bool IsTest => Step == WizardStep.Test;

    private List<WizardStep> Steps =>
        Enum.GetValues<WizardStep>().Where(s => s switch
        {
            WizardStep.PrepareIvc => PlaysBms && UseIvc && (SelectedInstall is not null || Step < WizardStep.FindBms),
            WizardStep.FindBms => PlaysBms, // Only BMS has a briefing.
            WizardStep.Replies => PlaysBms || PlaysDcs, // The others have no transmit key that NordoBMS can press.
            _ => true,
        }).ToList();

    public string Progress => $"Step {Steps.IndexOf(Step) + 1} of {Steps.Count}";
    public string NextText => Step == WizardStep.Test ? "Finish" : "Next";

    public string StepTitle => Step switch
    {
        WizardStep.Welcome => "Welcome to NordoBMS",
        WizardStep.FindBms => "Find Falcon BMS",
        WizardStep.VoiceClient => "Choose your games",
        WizardStep.PrepareIvc => "Show which radio is talking",
        WizardStep.SpeechModel => "Download the speech model",
        WizardStep.Overlay => "Place the captions",
        WizardStep.Replies => "Talk without a microphone (optional)",
        _ => "Test everything",
    };

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Progress), nameof(InstallsFound))]
    public partial BmsInstall? SelectedInstall { get; set; }

    public bool InstallsFound => Installs.Count > 0;

    [ObservableProperty]
    public partial string? FindProblem { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Progress))]
    [NotifyCanExecuteChangedFor(nameof(NextCommand))]
    public partial bool PlaysBms { get; set; }

    /// <summary>With SimpleRadio, the only voice client for it that NordoBMS knows.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Progress))]
    [NotifyCanExecuteChangedFor(nameof(NextCommand))]
    public partial bool PlaysDcs { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(NextCommand))]
    public partial bool PlaysOther { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Progress), nameof(UseIvc), nameof(UseOpenFreq))]
    public partial VoiceClient BmsClient { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UseOther), nameof(UseDevice))]
    [NotifyCanExecuteChangedFor(nameof(NextCommand))]
    public partial VoiceClient OtherClient { get; set; }

    private Dictionary<Game, VoiceClient> Clients
    {
        get
        {
            var clients = new Dictionary<Game, VoiceClient>();
            if (PlaysBms) clients[Game.Bms] = BmsClient;
            if (PlaysDcs) clients[Game.Dcs] = VoiceClient.Srs;
            if (PlaysOther) clients[Game.Other] = OtherClient;
            return clients;
        }
    }

    // One for each radio button, which also says when it's been turned off.
    public bool UseIvc { get => BmsClient == VoiceClient.Ivc; set { if (value) BmsClient = VoiceClient.Ivc; } }
    public bool UseOpenFreq { get => BmsClient == VoiceClient.OpenFreq; set { if (value) BmsClient = VoiceClient.OpenFreq; } }
    public bool UseOther { get => OtherClient == VoiceClient.Other; set { if (value) OtherClient = VoiceClient.Other; } }
    public bool UseDevice { get => OtherClient == VoiceClient.Device; set { if (value) OtherClient = VoiceClient.Device; } }

    public ObservableCollection<VoiceApp> Apps { get; } = [];

    [ObservableProperty]
    public partial VoiceApp? SelectedApp { get; set; }

    /// <summary>Filled in by choosing from the list, or typed if the app isn't running.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(NextCommand))]
    public partial string OtherProcess { get; set; }

    public ObservableCollection<string> Devices { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(NextCommand))]
    public partial string? SelectedDevice { get; set; }

    [ObservableProperty]
    public partial string OpenFreqProcess { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SeparateRadiosCommand))]
    public partial bool RadiosSeparated { get; set; }

    [ObservableProperty]
    public partial string IvcMessage { get; set; } = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(NextCommand), nameof(DownloadCommand))]
    public partial bool ModelReady { get; set; }

    [ObservableProperty]
    public partial string ModelMessage { get; set; } = "";

    [ObservableProperty]
    public partial double ModelProgress { get; set; }

    [ObservableProperty]
    public partial bool ModelProgressUnknown { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(NextCommand), nameof(BackCommand), nameof(DownloadCommand), nameof(RunTestCommand))]
    public partial bool IsBusy { get; set; }

    [ObservableProperty]
    public partial double FontSize { get; set; }

    [ObservableProperty]
    public partial string TestMessage { get; set; } = "";

    public ObservableCollection<TestLine> TestLines { get; } = [];

    /// <summary>Checks a folder the user picked by hand.</summary>
    public void UseFolder(string folder)
    {
        if (!BmsInstall.IsValid(folder))
        {
            FindProblem = "That doesn't look like a Falcon BMS folder. Choose the one that contains the Bin and User folders.";
            return;
        }
        FindProblem = null;
        var install = Installs.FirstOrDefault(i => i.Folder == folder) ?? new BmsInstall(folder);
        if (!Installs.Contains(install)) Installs.Add(install);
        SelectedInstall = install;
        OnPropertyChanged(nameof(InstallsFound));
    }

    private bool CanGoNext => !IsBusy && Step switch
    {
        WizardStep.SpeechModel => ModelReady,
        WizardStep.VoiceClient when PlaysOther => UseOther ? ProgramName(OtherProcess).Length > 0 : SelectedDevice is not null,
        WizardStep.VoiceClient => PlaysBms || PlaysDcs,
        _ => true,
    };
    private bool CanGoBack => !IsBusy && Step != WizardStep.Welcome;

    [RelayCommand(CanExecute = nameof(CanGoNext))]
    private void Next()
    {
        Leave();
        if (Step == WizardStep.Test)
        {
            _app.Overlay.Clear();
            _app.Update(s => s with { SetupComplete = true });
            _finished();
            return;
        }
        var steps = Steps;
        Step = steps[steps.IndexOf(Step) + 1];
        Enter();
    }

    [RelayCommand(CanExecute = nameof(CanGoBack))]
    private void Back()
    {
        Leave();
        var steps = Steps;
        Step = steps[steps.IndexOf(Step) - 1];
        Enter();
    }

    private void Leave()
    {
        // Going back with nothing chosen changes nothing.
        var clients = Clients;
        _app.Update(s => (clients.Count > 0 ? s.Playing(clients) : s) with
        {
            BmsFolder = SelectedInstall?.Folder,
            OtherProcess = ProgramName(OtherProcess),
            ListenDevice = SelectedDevice ?? "",
            Replies = s.Replies with { Enabled = WantsReplies },
            OpenFreqProcess = ProgramName(OpenFreqProcess) is { Length: > 0 } name ? name : s.OpenFreqProcess,
        });
        if (Step != WizardStep.Overlay) return;
        _app.Overlay.IsMoving = false;
        _app.Overlay.Clear();
    }

    private static string ProgramName(string typed) =>
        typed.Trim() is var name && name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;

    private async void Enter()
    {
        switch (Step)
        {
            case WizardStep.VoiceClient:
                FindApps();
                FindDevices();
                break;
            case WizardStep.PrepareIvc:
                RefreshIvc();
                break;
            case WizardStep.Overlay:
                // Real captions would get in the way of the samples and the test.
                await _app.StopAsync();
                _app.Overlay.ShowSamples();
                _app.Overlay.IsMoving = true;
                break;
            case WizardStep.Replies:
                Cable.Refresh();
                break;
        }
    }

    [RelayCommand]
    private void FindApps()
    {
        Apps.Clear();
        foreach (var app in _runningApps()) Apps.Add(app);
        SelectedApp = Apps.FirstOrDefault(a => a.Process.Equals(ProgramName(OtherProcess), StringComparison.OrdinalIgnoreCase));
    }

    [RelayCommand]
    private void FindDevices()
    {
        var chosen = SelectedDevice; // Emptying the list can clear it.
        Devices.Clear();
        foreach (var device in _soundDevices()) Devices.Add(device);
        // It may only be unplugged for now.
        if (chosen is not null && !Devices.Contains(chosen)) Devices.Add(chosen);
        SelectedDevice = chosen;
    }

    partial void OnSelectedAppChanged(VoiceApp? value)
    {
        if (value is not null) OtherProcess = value.Process;
    }

    partial void OnFontSizeChanged(double value)
    {
        if (Step == WizardStep.Overlay) _app.Update(s => s with { Overlay = s.Overlay with { FontSize = value } });
    }

    private void RefreshIvc()
    {
        RadiosSeparated = SelectedInstall is { } bms && IvcSettings.ReadLayout(bms.IvcSettingsFile).Separated;
        IvcMessage = RadiosSeparated ? "IVC is already set up to do this. You don't need to change anything." : "";
    }

    private bool CanSeparate => !RadiosSeparated;

    [RelayCommand(CanExecute = nameof(CanSeparate))]
    private void SeparateRadios()
    {
        if (SelectedInstall is not { } bms) return;
        try
        {
            var original = IvcSettings.Apply(bms.IvcSettingsFile);
            // Keep the first original, in case this is run again after the pilot has changed it.
            _app.Update(s => s with { IvcOriginalOffset = s.IvcOriginalOffset ?? original });
            RefreshIvc();
            IvcMessage = CaptionSession.FindProcess("IVC Client") is null
                ? "Done. IVC will use this the next time it starts."
                : "Done. IVC is running now, so close it and start it again to use this.";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _app.Log.Write($"IVC settings couldn't be changed: {e.Message}");
            IvcMessage = $"Windows didn't allow this file to be changed. You can do it yourself: open {bms.IvcSettingsFile} and add the line offset = 2. You can also skip this step.";
        }
    }

    private bool CanDownload => !IsBusy && !ModelReady;

    [RelayCommand(CanExecute = nameof(CanDownload))]
    private async Task Download()
    {
        IsBusy = true;
        _work = new CancellationTokenSource();
        var progress = new Progress<DownloadProgress>(p =>
        {
            if (!IsBusy) return;
            ModelMessage = p.Step;
            ModelProgressUnknown = p.Fraction is null;
            ModelProgress = (p.Fraction ?? 0) * 100;
        });
        try
        {
            ModelMessage = "Starting the download.";
            await Task.Run(() => _app.Models.EnsureAsync(progress, _work.Token));
            ModelMessage = "";
        }
        catch (OperationCanceledException)
        {
            ModelMessage = "Cancelled.";
        }
        catch (Exception e) when (e is HttpRequestException or IOException or InvalidDataException or UnauthorizedAccessException)
        {
            _app.Log.Write($"Model download failed: {e.Message}");
            ModelMessage = e is HttpRequestException ? "The download failed. Check your internet connection, then try again." : e.Message;
        }
        finally
        {
            _work.Dispose();
            _work = null;
            ModelProgressUnknown = false;
            ModelReady = _app.Models.Ready;
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void Cancel() => _work?.Cancel();

    private bool CanTest => !IsBusy;

    [RelayCommand(CanExecute = nameof(CanTest))]
    private async Task RunTest()
    {
        IsBusy = true;
        TestLines.Clear();
        TestMessage = "Playing three sample calls. Watch for captions on the overlay. This takes about 15 seconds.";
        _app.Overlay.Clear();
        _work = new CancellationTokenSource();
        try
        {
            var result = await CaptureTest.RunAsync(_app.Models, _app.Settings.Threads,
                c => Avalonia.Threading.Dispatcher.UIThread.Post(() => _app.Overlay.Show(c)),
                id => Avalonia.Threading.Dispatcher.UIThread.Post(() => _app.Overlay.Remove(id)), _work.Token);
            ShowResult(result);
        }
        finally
        {
            _work.Dispose();
            _work = null;
            IsBusy = false;
        }
    }

    internal void ShowResult(CaptureTestResult result)
    {
        TestLines.Clear();
        foreach (var (radio, text) in new[] { ("UHF", result.Uhf), ("VHF", result.Vhf), ("Guard", result.Guard) })
            TestLines.Add(new TestLine(radio, text is not null, text ?? "Nothing was captioned."));
        _app.Log.Write($"Capture test: passed {result.Passed}. {result.Error}");
        TestMessage = result.Passed
            ? "Everything works. Press Finish, then start your voice app."
            : result.Error is { } error
                ? $"The test couldn't run. {error}"
                : "Some calls weren't captioned. Check that NordoBMS isn't muted in the Windows volume mixer and that a sound device is connected, then try again.";
    }
}

public sealed record TestLine(string Radio, bool Passed, string Text)
{
    public string Result => Passed ? "✓ Pass" : "✗ Fail";
}
