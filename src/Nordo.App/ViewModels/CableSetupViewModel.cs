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

    private readonly Func<Game, bool> _shows;

    /// <param name="shows">Which games to set up.</param>
    public CableSetupViewModel(AppController app, Func<Game, bool> shows)
    {
        _app = app;
        _shows = shows;
        Refresh();
    }

    public bool IsIvc => IsBms && _app.Settings.For(Game.Bms).VoiceClient == VoiceClient.Ivc;
    public bool IsOpenFreq => IsBms && !IsIvc;
    public bool IsSrs => _shows(Game.Dcs);
    public bool IsBms => _shows(Game.Bms);
    /// <summary>A pilot who transmits for themselves has no keys to set up.</summary>
    public bool PressesKey => _app.Settings.Replies.PressesKey;
    public bool ShowsBmsKeys => IsBms && PressesKey;
    public bool ShowsSrsKey => IsSrs && PressesKey;

    public string Explanation => PressesKey
        ? "NordoBMS talks by holding the transmit key and playing the reply into a virtual audio cable, which your voice client uses as its microphone."
        : "While you hold your transmit key, NordoBMS plays the reply into a virtual audio cable, which your voice client uses as its microphone.";

    public string SrsHeading => $"{(IsBms ? 4 : 3)}. SimpleRadio's transmit key";

    /// <summary>Raised when what replies need may have changed.</summary>
    public event Action? Changed;

    [ObservableProperty]
    public partial string SrsAdvice { get; set; } = "";

    [ObservableProperty]
    public partial string SrsKeyStatus { get; set; } = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ChooseSrsKeyCommand), nameof(SetSpareKeyCommand))]
    public partial bool IsSettingKey { get; set; }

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
        OpenFreqAdvice = Microphone is null ? "" : $"For ordinary OpenFreq, open its settings and choose \"{Microphone}\" as the microphone.";
        IvcMessage = IvcFile is { } file && Microphone is { } microphone && MicrophoneIn(file) == microphone
            ? "✓ IVC is set to use the cable."
            : "";
        KeyStatus = service.TransmitKeys() is not { } keys ? "Start BMS, then press Check again to see which keys it uses."
            : $"{KeyLine("UHF", keys.Uhf)}\n{KeyLine("VHF", keys.Vhf)}";
        OnPropertyChanged(nameof(IsIvc));
        OnPropertyChanged(nameof(IsOpenFreq));
        OnPropertyChanged(nameof(IsSrs));
        OnPropertyChanged(nameof(IsBms));
        OnPropertyChanged(nameof(SrsHeading));
        OnPropertyChanged(nameof(Explanation));
        OnPropertyChanged(nameof(ShowsBmsKeys));
        OnPropertyChanged(nameof(ShowsSrsKey));
        SrsAdvice = $"In SimpleRadio, choose {(Microphone is null ? "the cable" : $"\"{Microphone}\"")} as the microphone. It won't hear your own microphone until you change it back.";
        if (!IsSettingKey) ShowSrsKey();
        Changed?.Invoke();
    }

    private void ShowSrsKey() => SrsKeyStatus = _app.Settings.Replies.SrsKey is { } code
        ? $"✓ NordoBMS will press {KeyName(code)}. It must also be SimpleRadio's Push To Talk key."
        : "✗ NordoBMS doesn't know the key yet.";

    private static string KeyName(int code) => WindowsKeys.Name(new KeyPress(code));

    private bool CanSetKey => !IsSettingKey;

    /// <summary>For a pilot who already talks with a keyboard key.</summary>
    [RelayCommand(CanExecute = nameof(CanSetKey))]
    private async Task ChooseSrsKey()
    {
        if (_app.Replies is not { } replies || _app.Cable is not { } service) return;
        IsSettingKey = true;
        SrsKeyStatus = "Press SimpleRadio's Push To Talk key now…";
        var button = await replies.CaptureAsync(TimeSpan.FromSeconds(10));
        IsSettingKey = false;
        if (button is null) ShowSrsKey();
        else if (service.KeyFor(button) is not { } key) SrsKeyStatus = $"✗ NordoBMS can't press {button.Name}. It has to be a key on the keyboard.";
        else if (IsReplyButton(service, key)) SrsKeyStatus = $"✗ {button.Name} is one of your reply buttons. Choose another.";
        else SaveSrsKey(key);
    }

    // SimpleRadio saves a key's place in its list, then shows the name of the key with that number. F13 is 87th, and F11 is number 87.
    private const string SpareKeyPressed =
        "✓ NordoBMS pressed F13. SimpleRadio should now show F11 beside Push To Talk - PTT. That's F13: SimpleRadio shows the wrong name for it. If it shows anything else, try again.";

    /// <summary>SimpleRadio takes the next key it sees, so NordoBMS can press one that isn't on the keyboard.</summary>
    [RelayCommand(CanExecute = nameof(CanSetKey))]
    private async Task SetSpareKey()
    {
        if (_app.Cable is not { } service) return;
        if (IsReplyButton(service, CableService.SpareKey))
        {
            SrsKeyStatus = "✗ F13 is one of your reply buttons. Give that reply another button first.";
            return;
        }
        IsSettingKey = true;
        try
        {
            for (var left = SecondsToSwitch; left > 0; left--)
            {
                SrsKeyStatus = $"In SimpleRadio's Controls, press Set beside Push To Talk - PTT. NordoBMS will press F13 in {left}…";
                await Task.Delay(TimeSpan.FromSeconds(1));
            }
            await service.PressSpareKeyAsync();
            SaveSrsKey(CableService.SpareKey);
            SrsKeyStatus = SpareKeyPressed;
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or IOException) { SrsKeyStatus = $"✗ F13 couldn't be pressed. {e.Message}"; }
        finally { IsSettingKey = false; }
    }

    /// <summary>Long enough to find the button in SimpleRadio. Tests don't wait.</summary>
    internal int SecondsToSwitch { get; init; } = 10;

    private bool IsReplyButton(CableService service, KeyPress key) => _app.Settings.For(Game.Dcs).Replies.Binds.Any(b => service.KeyFor(b.Button) == key);

    private void SaveSrsKey(KeyPress key)
    {
        _app.Update(s => s with { Replies = s.Replies with { SrsKey = key.Code } });
        ShowSrsKey();
        Changed?.Invoke();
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
