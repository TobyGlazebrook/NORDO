// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Nordo.App.Platform;
using Nordo.Core.Radio;
using Nordo.Core.Replies;
using Nordo.Core.Setup;

namespace Nordo.App.ViewModels;

/// <summary>One job, and the button that does it.</summary>
public sealed partial class BindRow(string label, Bind job, RepliesViewModel owner) : ObservableObject
{
    public string Label => label;
    public Bind Job => job;
    public bool IsPhrase => job.Phrase is not null;

    [ObservableProperty]
    public partial string ButtonName { get; set; } = "Not set";

    [RelayCommand]
    private Task Change() => owner.ChangeAsync(this);

    [RelayCommand]
    private void Clear() => owner.Clear(this);
}

public sealed partial class PhraseRow(Phrase phrase, LayerRow owner) : ObservableObject
{
    [ObservableProperty]
    public partial string Text { get; set; } = phrase.Text;

    [ObservableProperty]
    public partial bool Urgent { get; set; } = phrase.Urgent;

    [RelayCommand]
    private void MoveUp() => owner.Phrases.MoveUp(this);

    [RelayCommand]
    private void Remove() => owner.Phrases.Remove(this);
}

public sealed partial class LayerRow : ObservableObject
{
    private readonly RepliesViewModel _owner;

    public LayerRow(Layer layer, RepliesViewModel owner)
    {
        _owner = owner;
        Name = layer.Name;
        Phrases = new(layer.Phrases.Select(p => new PhraseRow(p, this)));
    }

    [ObservableProperty]
    public partial string Name { get; set; }

    public ObservableCollection<PhraseRow> Phrases { get; }

    [RelayCommand]
    private void AddPhrase() => Phrases.Add(new PhraseRow(new Phrase("{callsign}, "), this));

    [RelayCommand]
    private void MoveUp() => _owner.Layers.MoveUp(this);

    [RelayCommand]
    private void Remove() => _owner.Layers.Remove(this);

    public Layer ToLayer() => new(Name, Phrases.Select(p => new Phrase(p.Text, p.Urgent)).ToList());
}

public sealed partial class RepliesViewModel : ObservableObject
{
    public const string DefaultVoice = "Windows default";
    private static readonly TimeSpan PressWithin = TimeSpan.FromSeconds(10);

    private readonly AppController _app;
    private bool _loading;
    private bool _showedRadios;

    public RepliesViewModel(AppController app)
    {
        _app = app;
        ShowGames();
        Voices = [DefaultVoice, .. WindowsVoice.Installed()];
        Cable = new CableSetupViewModel(app, game => game == Game);
        Cable.Changed += RefreshStatus;
        Load();
        app.StatusChanged += RefreshStatus;
        if (app.Replies is { } replies) replies.ConnectedChanged += RefreshStatus;
        RefreshStatus();
    }

    /// <summary>The games that NordoBMS can talk in.</summary>
    public ObservableCollection<GameTab> Games { get; } = [];
    public bool ChoosesGame => Games.Count > 1;

    /// <summary>Whose buttons and keys are shown, which needn't be the game being played.</summary>
    [ObservableProperty]
    public partial GameTab? SelectedGame { get; set; }

    private Game Game => SelectedGame?.Game ?? _app.Settings.Game;
    private bool IsPlaying => Game == _app.Settings.Game;
    private Settings Edited => _app.Settings.For(Game);

    private void ShowGames()
    {
        var loading = _loading;
        _loading = true;
        Games.Clear();
        foreach (var game in _app.Settings.Games.Where(g => g != Game.Other)) Games.Add(new GameTab(game));
        SelectedGame = Games.FirstOrDefault(g => g.Game == _app.Settings.Game) ?? Games.FirstOrDefault();
        OnPropertyChanged(nameof(ChoosesGame));
        _loading = loading;
    }

    /// <summary>Changes to the game now being played, without losing any phrases being edited.</summary>
    public void Follow()
    {
        SelectedGame = Games.FirstOrDefault(g => g.Game == _app.Settings.Game) ?? SelectedGame;
        RefreshStatus();
    }

    partial void OnSelectedGameChanged(GameTab? value)
    {
        if (_loading || value is null) return;
        ShowButtons();
        Cable.Refresh();
        RefreshStatus();
    }

    public IReadOnlyList<string> Voices { get; }
    public CableSetupViewModel Cable { get; }
    public ObservableCollection<BindRow> Buttons { get; } = [];
    public ObservableCollection<LayerRow> Layers { get; } = [];

    /// <summary>The saved phrases, for giving one its own button.</summary>
    public ObservableCollection<string> Phrases { get; } = [];

    [ObservableProperty]
    public partial bool Enabled { get; set; }

    [ObservableProperty]
    public partial string Voice { get; set; } = DefaultVoice;

    [ObservableProperty]
    public partial double Speed { get; set; }

    /// <summary>The modified OpenFreq sends replies itself, so it needs none of that.</summary>
    [ObservableProperty]
    public partial bool NeedsCable { get; set; }

    [ObservableProperty]
    public partial string Status { get; set; } = "";

    [ObservableProperty]
    public partial string? Message { get; set; }

    [ObservableProperty]
    public partial string Typed { get; set; } = "";

    [ObservableProperty]
    public partial string? DirectPhrase { get; set; }

    partial void OnEnabledChanged(bool value)
    {
        if (_loading) return;
        Save(r => r with { Enabled = value });
        _ = _app.RestartAsync();
        RefreshStatus();
    }

    /// <summary>NordoBMS transmits by itself, instead of waiting for the pilot to.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WaitsForPilot))]
    public partial bool PressesKey { get; set; }

    public bool WaitsForPilot
    {
        get => !PressesKey;
        set => PressesKey = !value;
    }

    partial void OnPressesKeyChanged(bool value)
    {
        if (_loading) return;
        Save(r => r with { PressesKey = value });
        ShowButtons();
        Cable.Refresh();
        RefreshStatus();
    }

    partial void OnVoiceChanged(string value)
    {
        if (!_loading) Save(r => r with { Voice = value == DefaultVoice ? null : value });
    }

    partial void OnSpeedChanged(double value)
    {
        if (!_loading) Save(r => r with { Speed = (int)value });
    }

    /// <summary>BMS has a button for each radio. SimpleRadio talks on whichever is selected there, and a pilot who transmits for themselves has already chosen.</summary>
    public bool ChoosesRadio => !UsesSrs && !(WaitsForPilot && (Edited.VoiceClient == VoiceClient.Ivc || (IsPlaying && _app.Replies?.Held is not null)));
    public bool UsesSrs => Game == Game.Dcs;

    [RelayCommand]
    private void SendUhf() => Send(RadioName.Uhf);

    [RelayCommand]
    private void SendVhf() => Send(RadioName.Vhf);

    [RelayCommand]
    private void AddDirectUhf() => AddDirect(RadioName.Uhf);

    [RelayCommand]
    private void AddDirectVhf() => AddDirect(RadioName.Vhf);

    [RelayCommand]
    private void AddLayer() => Layers.Add(new LayerRow(new Layer("New layer", [new Phrase("{callsign}, ")]), this));

    [RelayCommand]
    private void SavePhrases()
    {
        Save(r => r with { Phrases = new PhraseSet(Layers.Select(l => l.ToLayer()).ToList()) });
        Load();
        Message = "Phrases saved.";
    }

    [RelayCommand]
    private void UseStarter()
    {
        ShowPhrases(PhraseSet.Starter);
        Message = "These are the starter phrases. Press Save phrases to keep them.";
    }

    public void Import(string path)
    {
        try
        {
            ShowPhrases(PhraseSet.Read(path));
            Message = "Look through these phrases, then press Save phrases to use them.";
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { Message = e.Message; }
    }

    public void Export(string path)
    {
        try
        {
            _app.Settings.Replies.Phrases.Write(path);
            Message = "Saved your phrases to a file you can share.";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Message = e.Message; }
    }

    internal async Task ChangeAsync(BindRow row)
    {
        if (_app.Replies is not { } replies) return;
        row.ButtonName = "Press a button or key now…";
        if (await replies.CaptureAsync(PressWithin) is { } button)
        {
            // NordoBMS would answer its own key press.
            if (UsesSrs && PressesKey && _app.Cable?.KeyFor(button) is { } key && key.Code == _app.Settings.Replies.SrsKey)
                Message = $"{button.Name} is SimpleRadio's transmit key. Choose another.";
            else Save(r => r.With(row.Job with { Button = button }));
        }
        ShowButtons();
    }

    internal void Clear(BindRow row)
    {
        Save(r => r.Without(row.Job));
        ShowButtons();
    }

    private void AddDirect(RadioName radio)
    {
        if (DirectPhrase is not { } phrase || Buttons.Any(b => b.Job.Phrase == phrase && b.Job.Radio == radio)) return;
        var row = Row(new Bind(new Button("", ""), Phrase: phrase, Radio: radio));
        Buttons.Add(row);
        _ = ChangeAsync(row);
    }

    private void Send(RadioName radio)
    {
        if (string.IsNullOrWhiteSpace(Typed)) return;
        if (!IsPlaying)
        {
            Message = $"NordoBMS is set to {Nordo.Core.Setup.Games.NameOf(_app.Settings.Game)} now, so this can't be said in {SelectedGame?.Name}.";
            return;
        }
        _app.Replies?.Send(radio, Typed.Trim(), urgent: false);
        Typed = "";
    }

    private void Save(Func<ReplySettings, ReplySettings> change) => _app.Update(Game, s => s with { Replies = change(s.Replies) });

    /// <summary>Setup can change these settings too.</summary>
    public void Reload()
    {
        ShowGames();
        Load();
        Cable.Refresh();
        RefreshStatus();
    }

    private void Load()
    {
        _loading = true;
        var replies = _app.Settings.Replies;
        Enabled = replies.Enabled;
        Voice = replies.Voice is { } voice && Voices.Contains(voice) ? voice : DefaultVoice;
        Speed = replies.Speed;
        PressesKey = replies.PressesKey;
        _loading = false;
        Phrases.Clear();
        foreach (var phrase in replies.Phrases.Layers.SelectMany(l => l.Phrases).Select(p => p.Text).Distinct()) Phrases.Add(phrase);
        ShowPhrases(replies.Phrases);
        ShowButtons();
    }

    private void ShowPhrases(PhraseSet phrases)
    {
        Layers.Clear();
        foreach (var layer in phrases.Layers) Layers.Add(new LayerRow(layer, this));
    }

    private void ShowButtons()
    {
        var binds = Edited.Replies.Binds;
        _showedRadios = ChoosesRadio;
        Buttons.Clear();
        foreach (var action in Enum.GetValues<ReplyAction>().Where(a => ChoosesRadio || a != ReplyAction.MenuVhf)) Buttons.Add(Row(new Bind(new Button("", ""), action)));
        foreach (var bind in binds.Where(b => b.Phrase is not null)) Buttons.Add(Row(bind));
        foreach (var row in Buttons)
            if ((row.IsPhrase ? row.Job : binds.FirstOrDefault(b => b.Action == row.Job.Action)) is { } bind) row.ButtonName = bind.Button.Name;
    }

    private BindRow Row(Bind job) => new(job.Action switch
    {
        ReplyAction.MenuUhf when !ChoosesRadio => "Open the menu",
        ReplyAction.MenuUhf => "Open the menu for UHF",
        ReplyAction.MenuVhf => "Open the menu for VHF",
        ReplyAction.Cancel => "Stop talking, or go back",
        { } direction => $"Menu {direction.ToString().ToLowerInvariant()}",
        null when !ChoosesRadio => job.Phrase!,
        null => $"{job.Radio.ToString().ToUpperInvariant()}: {job.Phrase}",
    }, job, this);

    private void RefreshStatus()
    {
        var direct = IsPlaying && _app.Replies?.Sender is OpenFreqAdapter;
        var client = Edited.VoiceClient switch { VoiceClient.Ivc => "IVC", VoiceClient.Srs => "SimpleRadio", _ => "OpenFreq" }; // Not shown for other apps.
        if (_showedRadios != ChoosesRadio) ShowButtons(); // Another voice client may have connected.
        OnPropertyChanged(nameof(ChoosesRadio));
        OnPropertyChanged(nameof(UsesSrs));
        NeedsCable = !direct;
        Status = true switch
        {
            _ when !_app.Settings.Replies.Enabled => "Spoken replies are off.",
            _ when direct => "✓ Connected to OpenFreq. Replies are ready.",
            _ when _app.Cable?.Find() is null => "✗ Replies need a virtual audio cable. Set it up below.",
            _ when UsesSrs && PressesKey && _app.Settings.Replies.SrsKey is null => "✗ NordoBMS needs to know SimpleRadio's transmit key. Set it up below.",
            _ when !IsPlaying => $"✓ Set up for {SelectedGame?.Name}. NordoBMS is set to {Nordo.Core.Setup.Games.NameOf(_app.Settings.Game)} now.",
            _ when _app.Replies?.Connected == true => $"✓ {client} is running. Replies go through the cable.",
            _ => $"Waiting for {client} to start.",
        };
    }
}

internal static class Reordering
{
    public static void MoveUp<T>(this ObservableCollection<T> items, T item)
    {
        var at = items.IndexOf(item);
        if (at > 0) items.Move(at, at - 1);
    }
}
