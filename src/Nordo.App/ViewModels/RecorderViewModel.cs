// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Nordo.App.Platform;

namespace Nordo.App.ViewModels;

/// <summary>Records a test flight, once the pilot says that everyone on the radio has agreed.</summary>
public sealed partial class RecorderViewModel : ObservableObject
{
    private readonly AppController _app;
    private readonly string _parent;

    public RecorderViewModel(AppController app, string? parent = null)
    {
        _app = app;
        _parent = parent ?? AppPaths.Recordings;
        app.Recorder.Changed += problem => Dispatcher.UIThread.Post(() => Refresh(problem));
    }

    /// <summary>Asked again for each recording, because different people may be flying.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ToggleCommand))]
    public partial bool EveryoneAgreed { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ToggleCommand))]
    public partial bool IsRecording { get; private set; }

    [ObservableProperty]
    public partial string ToggleText { get; private set; } = "Start recording";

    [ObservableProperty]
    public partial string? Message { get; private set; }

    /// <summary>The last recording, or null if there hasn't been one since the app started.</summary>
    [ObservableProperty]
    public partial string? Folder { get; private set; }

    private bool CanToggle => IsRecording || EveryoneAgreed;

    [RelayCommand(CanExecute = nameof(CanToggle))]
    private async Task ToggleAsync()
    {
        if (_app.Recorder.IsRecording)
        {
            await _app.Recorder.StopAsync();
            return;
        }
        try { _app.Recorder.Start(_parent); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Message = $"✗ Recording couldn't start. {e.Message}";
        }
    }

    private void Refresh(string? problem)
    {
        IsRecording = _app.Recorder.IsRecording;
        ToggleText = IsRecording ? "Stop recording" : "Start recording";
        Folder = _app.Recorder.Folder;
        if (!IsRecording) EveryoneAgreed = false;
        Message = problem is not null ? $"✗ {problem}"
            : IsRecording ? "● Recording. It stops by itself when you turn captions off, after three hours, or when NordoBMS closes."
            : "✓ Saved.";
    }
}
