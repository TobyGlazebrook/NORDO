// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Nordo.App.Platform;
using Nordo.Core.Audio;
using Nordo.Core.Bms;
using Nordo.Core.Setup;

namespace Nordo.App.ViewModels;

/// <summary>Sets up replies that go through a virtual audio cable. Used in the wizard and on the Replies tab.</summary>
public sealed partial class CableSetupViewModel : ObservableObject
{
    public const string FindIt = "Find it for me";

    private readonly AppController _app;
    private bool _loading;

    public CableSetupViewModel(AppController app)
    {
        _app = app;
        Refresh();
    }

    public bool IsIvc => _app.Settings.VoiceClient == VoiceClient.Ivc;
    public bool IsOpenFreq => !IsIvc;

    public ObservableCollection<string> Devices { get; } = [];

    [ObservableProperty]
    public partial string Device { get; set; } = FindIt;

    [ObservableProperty]
    public partial string CableStatus { get; set; } = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(UseCableInIvcCommand), nameof(TestCommand))]
    public partial string? Microphone { get; set; }

    [ObservableProperty]
    public partial string OpenFreqAdvice { get; set; } = "";

    [ObservableProperty]
    public partial string IvcMessage { get; set; } = "";

    [ObservableProperty]
    public partial string KeyStatus { get; set; } = "";

    [ObservableProperty]
    public partial string TestMessage { get; set; } = "";

    partial void OnDeviceChanged(string value)
    {
        if (_loading || value is null) return;
        _app.Update(s => s with { Replies = s.Replies with { Cable = value == FindIt ? null : value } });
        Refresh();
    }

    [RelayCommand]
    public void Refresh()
    {
        if (_app.Cable is not { } service) return;
        var chosen = _app.Settings.Replies.Cable;
        _loading = true;
        Devices.Clear();
        foreach (var name in service.PlaybackDevices.Prepend(FindIt)) Devices.Add(name);
        // Keep showing one that's gone, so the pilot can choose something else.
        if (chosen is not null && !Devices.Contains(chosen)) Devices.Add(chosen);
        Device = chosen ?? FindIt;
        _loading = false;

        var cable = service.Find();
        Microphone = cable?.Microphone;
        CableStatus = cable switch
        {
            null when chosen is not null => $"✗ {chosen} isn't connected.",
            null => "✗ There's no virtual audio cable yet.",
            { Microphone: null } => $"✗ Found {cable.Value.Playback}, but its microphone end is missing or turned off.",
            _ => $"✓ Found {cable.Value.Playback}.",
        };
        OpenFreqAdvice = Microphone is null ? "" : $"The modified OpenFreq needs none of this. For ordinary OpenFreq, open its settings and choose \"{Microphone}\" as the microphone.";
        IvcMessage = IvcFile is { } file && Microphone is { } microphone && MicrophoneIn(file) == microphone
            ? "✓ IVC is set to use the cable."
            : "";
        KeyStatus = service.TransmitKeys() is not { } keys ? "Start BMS, then press Check again to see which keys it uses."
            : $"{KeyLine("UHF", keys.Uhf)}\n{KeyLine("VHF", keys.Vhf)}";
        OnPropertyChanged(nameof(IsIvc));
        OnPropertyChanged(nameof(IsOpenFreq));
    }

    private static string? MicrophoneIn(string file)
    {
        try { return IvcSettings.ReadMicrophone(file); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    private string? IvcFile => _app.Settings.BmsFolder is { } folder && new BmsInstall(folder) is { HasIvc: true } bms ? bms.IvcSettingsFile : null;

    private static string KeyLine(string radio, KeyPress? key) =>
        key is { } found ? $"✓ {radio}: {WindowsKeys.Name(found)}" : $"✗ {radio}: no key set. Add one in BMS's controls.";

    private bool HasMicrophone => Microphone is not null;

    [RelayCommand(CanExecute = nameof(HasMicrophone))]
    private void UseCableInIvc()
    {
        if (IvcFile is not { } file)
        {
            IvcMessage = $"✗ NordoBMS doesn't know where BMS is. In the IVC window, choose \"{Microphone}\" under Capture.";
            return;
        }
        try
        {
            var change = IvcSettings.SetMicrophone(file, Microphone!, _app.Settings.IvcMicrophone);
            _app.Update(s => s with { IvcMicrophone = change });
            IvcMessage = "✓ Done. Close IVC and start it again. Your own microphone won't be heard until you undo this.";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            IvcMessage = $"✗ The file couldn't be changed. {e.Message}";
        }
    }

    [RelayCommand]
    private void UndoIvc()
    {
        if (_app.Settings.IvcMicrophone is not { } change) return;
        try
        {
            IvcSettings.UndoMicrophone(change);
            _app.Update(s => s with { IvcMicrophone = null });
            IvcMessage = "✓ IVC is back to the microphone it used before. Close IVC and start it again.";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            IvcMessage = $"✗ The file couldn't be changed. {e.Message}";
        }
    }

    [RelayCommand(CanExecute = nameof(HasMicrophone))]
    private async Task Test()
    {
        TestMessage = "Testing…";
        var (works, message) = await _app.Cable!.TestAsync();
        _app.Log.Write($"Cable test: {works}. {message}");
        TestMessage = $"{(works ? "✓" : "✗")} {message}";
    }
}
