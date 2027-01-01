// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Nordo.App.Platform;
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
        app.StatusChanged += RefreshStatus;
        if (!app.Settings.SetupComplete) RunSetup();
        RefreshStatus();
    }

    public SettingsViewModel Settings { get; }
    public string VersionText => $"Version {AppInfo.Version}, trial release";

    /// <summary>Null when setup isn't being shown.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowHome))]
    public partial WizardViewModel? Wizard { get; set; }

    public bool ShowHome => Wizard is null;

    [ObservableProperty]
    public partial string StatusTitle { get; set; } = "";

    [ObservableProperty]
    public partial string StatusDetail { get; set; } = "";

    [ObservableProperty]
    public partial string? Warning { get; set; }

    [ObservableProperty]
    public partial string ToggleText { get; set; } = "";

    [ObservableProperty]
    public partial bool IsListening { get; set; }

    [ObservableProperty]
    public partial bool IsFailed { get; set; }

    [ObservableProperty]
    public partial string MoveText { get; set; } = "Move the overlay";

    /// <summary>Set when a new version has been downloaded.</summary>
    [ObservableProperty]
    public partial string? NewVersion { get; set; }

    public async Task CheckForUpdatesAsync()
    {
        if (_updater is not null) NewVersion = await _updater.FetchAsync();
    }

    [RelayCommand]
    private void InstallUpdate() => _updater?.InstallAndRestart();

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
        MoveText = overlay.IsMoving ? "Done moving" : "Move the overlay";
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
        Settings.Reload();
        if (!_app.IsRunning) _app.Start();
        RefreshStatus();
    }

    private void RefreshStatus()
    {
        var status = _app.Status;
        StatusTitle = status.State switch
        {
            SessionState.Listening => "Captions are on",
            SessionState.Loading => "Getting ready",
            SessionState.WaitingForClient => "Waiting for your voice client",
            SessionState.Failed => "Captions have stopped",
            _ => "Captions are off",
        };
        StatusDetail = status.Message;
        Warning = status.Warning;
        IsListening = status.State == SessionState.Listening;
        IsFailed = status.State == SessionState.Failed;
        ToggleText = _app.IsRunning ? "Turn captions off" : "Turn captions on";
    }
}
