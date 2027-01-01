// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Avalonia.Threading;
using Nordo.Core.Bms;
using Nordo.Core.Radio;
using Nordo.Core.Replies;
using Nordo.Core.Setup;

namespace Nordo.App;

/// <summary>Turns button presses into spoken replies. Use it from the UI thread.</summary>
public sealed class ReplyService : IDisposable
{
    private readonly AppController _app;
    private readonly ISpeechVoice _voice;
    private readonly BmsMemory _memory;
    private readonly ButtonWatcher _watcher;
    private readonly ReplyMenu _menu;
    private readonly ReplyQueue _queue;
    private readonly HeldReplies _held;
    private (long Id, ReplyState State) _recorded;
    private SpeechCache _speech;
    private CancellationTokenSource _preparing = new();
    private volatile IReplySender? _sender;
    private ReplySettings? _prepared;
    private string? _preparedCallsign;
    private bool _couldHold;

    public ReplyService(AppController app, ISpeechVoice voice, IButtonSource buttons, BmsMemory? memory = null)
    {
        _app = app;
        _voice = voice;
        _memory = memory ?? BmsMemory.Windows;
        _speech = new SpeechCache(voice);
        _menu = new ReplyMenu(() => app.Settings.Replies.Phrases, Value, canSay: p => app.Settings.UsesBms || !PhraseText.NeedsJet(p.Text));
        _menu.Changed += view => app.Overlay.Menu = view is null ? null
            : view with { Radio = On(view.Radio), RadioLabel = _sender?.RadioLabel(On(view.Radio)), PilotChoosesRadio = Held is not null };
        _menu.Chosen += request => Send(request.Radio, request.Text, request.Urgent, request.Picked);
        _queue = new ReplyQueue(text => _speech.Get(text), () => _sender, Show);
        _held = new HeldReplies(text => _speech.Get(text), () => Held, Show);
        _watcher = new ButtonWatcher(buttons, app.Log.Write);
        _watcher.Pressed += id => Dispatcher.UIThread.Post(() => Press(id));
        Apply();
    }

    /// <summary>Raised when <see cref="Connected"/> changes.</summary>
    public event Action? ConnectedChanged;

    public bool Connected => _sender is not null;

    internal IReplySender? Sender => _sender;

    internal void SetSender(IReplySender? sender)
    {
        _sender = sender;
        ConnectedChanged?.Invoke();
    }

    /// <summary>Null when NordoBMS should transmit by itself, because the pilot asked it to or the voice client can't do it the other way.</summary>
    internal IHeldSender? Held => _app.Settings.Replies.PressesKey ? null : _sender?.Held;

    private void Show(ReplyUpdate update) => Dispatcher.UIThread.Post(() =>
    {
        // Every word is an update, but the recording only needs the stages.
        if (_recorded != (update.Id, update.State)) _app.Recorder.Add(update);
        _recorded = (update.Id, update.State);
        _app.Overlay.Show(update);
    });

    /// <summary>Takes up changed settings, and a callsign from a new briefing.</summary>
    public void Apply()
    {
        var settings = _app.Settings.Replies;
        var enabled = _app.Settings.RepliesInUse;
        _watcher.SetBound(enabled ? settings.Binds.Select(b => b.Button.Id) : []);
        if (!enabled || (ReferenceEquals(settings, _prepared) && _preparedCallsign == Value("callsign"))) return;

        // A different voice or speed needs everything said again.
        if (_prepared?.Voice != settings.Voice || _prepared?.Speed != settings.Speed) _speech = new SpeechCache(_voice);
        (_prepared, _preparedCallsign) = (settings, Value("callsign"));
        _preparing.Cancel();
        _preparing = new CancellationTokenSource();
        var (speech, ct) = (_speech, _preparing.Token);
        _ = Task.Run(() =>
        {
            try { speech.Prepare(settings.Phrases, Value, ct); }
            catch (Exception e) { _app.Log.Write($"Speech couldn't be prepared: {e.GetType().Name}."); } // Shown when a reply is sent.
        }, CancellationToken.None);
    }

    public Task<Button?> CaptureAsync(TimeSpan within) => _watcher.CaptureAsync(within, CancellationToken.None);

    public void Press(string buttonId)
    {
        if (_app.Settings.Replies.Binds.FirstOrDefault(b => b.Button.Id == buttonId) is not { } bind) return;
        if (bind.Phrase is { } text)
        {
            var urgent = _app.Settings.Replies.Phrases.Layers.SelectMany(l => l.Phrases).Any(p => p.Text == text && p.Urgent);
            Send(bind.Radio, text, urgent);
        }
        // Stopping what's being said matters more than going back in the menu.
        else if (bind.Action == ReplyAction.Cancel && (_queue.IsBusy || _held.IsSpeaking || (_held.IsArmed && !_menu.IsOpen))) Cancel();
        // A second menu button, left from using BMS, does the same as the first.
        else if (bind.Action is { } action) _menu.Press(UsesSrs && action == ReplyAction.MenuVhf ? ReplyAction.MenuUhf : action);
    }

    public void Send(RadioName radio, string text, bool urgent, IReadOnlyDictionary<string, string>? picked = null) =>
        _ = Held is null ? _queue.SendAsync(On(radio), Fill(text, picked), urgent) : _held.ArmAsync(() => Fill(text, picked));

    private FilledPhrase Fill(string text, IReadOnlyDictionary<string, string>? picked) => PhraseText.Fill(text, name => picked?.GetValueOrDefault(name) ?? Value(name));

    public void Cancel()
    {
        _queue.Cancel();
        _held.Cancel();
    }

    private bool UsesSrs => _app.Settings.VoiceClient == VoiceClient.Srs;

    /// <summary>SimpleRadio talks on whichever radio is selected there.</summary>
    private RadioName On(RadioName radio) => UsesSrs ? RadioName.Unknown : radio;

    /// <summary>Called about once a second.</summary>
    public void Tick()
    {
        _menu.Tick();
        // OpenFreq only says that it can talk while the pilot transmits once it's connected.
        if (_couldHold == Held is not null) return;
        _couldHold = !_couldHold;
        ConnectedChanged?.Invoke();
    }

    public void Dispose()
    {
        _preparing.Cancel();
        Cancel();
        _watcher.Dispose();
    }

    private string? Value(string name) => name != "callsign" ? _memory.Flight()?.Value(name)
        : _app.Settings.OwnCallsign is { Length: > 0 } own ? own : _app.Briefing.Briefing?.Flight;
}
