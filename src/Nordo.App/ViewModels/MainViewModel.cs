// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Nordo.App.Platform;
using Nordo.Core.Bms;
using Nordo.Core.Captions;
using Nordo.Core.Setup;

namespace Nordo.App.ViewModels;

/// <summary>The main window: the wizard until setup is finished, then the home screen and settings.</summary>
public sealed partial class MainViewModel : ObservableObject
{
    private readonly AppController _app;
    private readonly Updater? _updater;

    internal MainViewModel(AppController app, Updater? updater = null)
    {
        _app = app;
        _updater = updater;
        Settings = new SettingsViewModel(app);
        Replies = new RepliesViewModel(app);
        Recorder = new RecorderViewModel(app);
        app.StatusChanged += RefreshStatus;
        app.BriefingChanged += RefreshBriefing;
        app.GameChanged += RefreshGame;
        if (!app.Settings.SetupComplete) RunSetup();
        RefreshGame();
        RefreshBriefing();
    }

    public SettingsViewModel Settings { get; }
    public RepliesViewModel Replies { get; }
    public RecorderViewModel Recorder { get; }
    public string VersionText => $"Version {AppInfo.Version}, trial release";

    /// <summary>Null when setup isn't being shown.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowHome))]
    public partial WizardViewModel? Wizard { get; set; }

    public bool ShowHome => Wizard is null;

    /// <summary>False when listening to another voice app, which hides what only works with BMS.</summary>
    public bool UsesBms => _app.Settings.UsesBms;
    public bool CanReply => _app.Settings.Games.Any(g => g != Game.Other);
    public bool UsesSrs => _app.Settings.VoiceClient == VoiceClient.Srs;
    public bool UsesOther => !UsesBms && !UsesSrs;

    public bool ChoosesGame => _app.Settings.Games.Count > 1;

    [ObservableProperty]
    public partial IReadOnlyList<GameChoice> GameChoices { get; private set; } = [];

    [ObservableProperty]
    public partial GameChoice? ChosenGame { get; set; }

    // The list picks something itself when it's replaced, which isn't the pilot choosing.
    private bool _refreshing;

    partial void OnChosenGameChanged(GameChoice? value)
    {
        if (!_refreshing && value is not null && value.Game != _app.Chosen) _ = _app.ChooseAsync(value.Game);
    }

    partial void OnWizardChanged(WizardViewModel? value) => _app.IsSettingUp = value is not null;

    private void RefreshGame()
    {
        var games = _app.Settings.Games;
        if (_app.Chosen is { } gone && !games.Contains(gone)) _ = _app.ChooseAsync(null);
        var choices = new List<GameChoice> { new(null, $"Follow the game I'm playing (now {Games.NameOf(_app.Settings.Game)})") };
        choices.AddRange(games.Select(g => new GameChoice(g, $"Always {Games.NameOf(g)}, until NordoBMS restarts")));
        _refreshing = true;
        GameChoices = choices;
        ChosenGame = choices.First(c => c.Game == _app.Chosen);
        _refreshing = false;
        OnPropertyChanged(nameof(ChoosesGame));
        OnPropertyChanged(nameof(UsesBms));
        OnPropertyChanged(nameof(UsesSrs));
        OnPropertyChanged(nameof(CanReply));
        OnPropertyChanged(nameof(UsesOther));
        Settings.Follow();
        Replies.Follow();
        RefreshStatus();
    }

    [ObservableProperty]
    public partial string StatusTitle { get; set; } = "";

    [ObservableProperty]
    public partial string StatusDetail { get; set; } = "";

    [ObservableProperty]
    public partial string? Warning { get; set; }

    [ObservableProperty]
    public partial string BriefingTitle { get; set; } = "";

    [ObservableProperty]
    public partial string BriefingDetail { get; set; } = "";

    [ObservableProperty]
    public partial string ToggleText { get; set; } = "";

    [ObservableProperty]
    public partial bool IsListening { get; set; }

    [ObservableProperty]
    public partial bool IsFailed { get; set; }

    [ObservableProperty]
    public partial string MoveText { get; set; } = "Move or resize the overlay";

    /// <summary>Set when a new version has been downloaded.</summary>
    [ObservableProperty]
    public partial string? NewVersion { get; set; }

    public async Task CheckForUpdatesAsync()
    {
        if (_updater is not null) NewVersion = await _updater.FetchAsync();
    }

    [RelayCommand]
    private async Task InstallUpdate()
    {
        await _app.QuitAsync(); // Finishes any recording, and lets go of the radio.
        _updater?.InstallAndRestart();
    }

    [RelayCommand]
    private async Task Toggle()
    {
        if (_app.IsRunning) await _app.StopAsync();
        else _app.Start();
        RefreshStatus();
    }

    [RelayCommand]
    private void MoveOverlay()
    {
        var overlay = _app.Overlay;
        overlay.IsMoving = !overlay.IsMoving;
        if (overlay.IsMoving) overlay.ShowSamples();
        else overlay.Clear();
        MoveText = overlay.IsMoving ? "Done" : "Move or resize the overlay";
    }

    [RelayCommand]
    private void RunSetup()
    {
        if (_app.Overlay.IsMoving) MoveOverlay();
        Wizard = new WizardViewModel(_app, FinishSetup);
    }

    private void FinishSetup()
    {
        Wizard = null;
        if (!_app.IsRunning) _app.Start();
        Settings.ShowGames();
        Replies.Reload();
        RefreshGame();
    }

    private void RefreshBriefing()
    {
        var status = _app.Briefing;
        var flight = status.Briefing?.Flight ?? "your flight";
        var printed = status.PrintedAt is not { } at ? "" : at.Date == DateTime.Today ? $"today at {at:HH:mm}" : $"on {at:d MMMM} at {at:HH:mm}";
        (BriefingTitle, BriefingDetail) = status.State switch
        {
            BriefingState.Ready => ($"✓ Briefing printed for {flight}",
                $"Printed {printed}. Listening for: {string.Join(", ", status.Briefing!.Callsigns.Select(c => char.ToUpperInvariant(c[0]) + c[1..]))}."),
            BriefingState.Old => ("⚠ This briefing looks old",
                $"It was printed for {flight} {printed}. Press Print on the BMS briefing screen to use this mission's callsigns."),
            BriefingState.NotPrinted => ("⚠ No briefing printed yet",
                "Press Print on the BMS briefing screen, so NordoBMS knows the callsigns in your package."),
            BriefingState.Unreadable => ("✗ The briefing couldn't be read", status.Problem ?? ""),
            _ => ("Briefing not in use", _app.Settings.BmsFolder is null
                ? "NordoBMS doesn't know where Falcon BMS is. Run setup again to choose its folder."
                : "You can turn this on in Settings, so NordoBMS knows the callsigns in your package."),
        };
    }

    private void RefreshStatus()
    {
        var status = _app.Status;
        StatusTitle = status.State switch
        {
            SessionState.Listening => "Captions are on",
            SessionState.Loading => "Getting ready",
            SessionState.WaitingForClient => "Waiting for your voice app",
            SessionState.Failed => "Captions have stopped",
            _ => "Captions are off",
        };
        StatusDetail = status.State == SessionState.WaitingForClient && ChoosesGame && _app.Chosen is null
            ? $"{status.Message} If you start another of your games, NordoBMS changes to it."
            : status.Message;
        Warning = status.Warning;
        IsListening = status.State == SessionState.Listening;
        IsFailed = status.State == SessionState.Failed;
        ToggleText = _app.IsRunning ? "Turn captions off" : "Turn captions on";
    }
}
