// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Nordo.Core.Captions;
using Nordo.Core.Radio;
using Nordo.Core.Replies;
using Nordo.Core.Setup;

namespace Nordo.App.ViewModels;

public sealed partial class CaptionLine(Caption caption, DateTime changed, int speakerColour = 0) : ObservableObject
{
    /// <summary>Counts up with each new speaker, and stays with them.</summary>
    public int SpeakerColour { get; } = speakerColour;

    [ObservableProperty]
    public partial Caption Caption { get; set; } = caption;

    public DateTime Changed { get; set; } = changed;
}

/// <summary>How a spoken reply is getting on.</summary>
public sealed partial class ReplyLine(ReplyUpdate update, DateTime changed) : ObservableObject
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Text), nameof(Lead), nameof(Said), nameof(Unsaid), nameof(Trail))]
    public partial ReplyUpdate Update { get; set; } = update;

    public DateTime Changed { get; set; } = changed;

    internal static string Name(RadioName radio) => radio == RadioName.Unknown ? "the selected radio" : radio.ToString().ToUpperInvariant();

    private string Radio => Update.RadioLabel ?? Name(Update.Radio);

    public string Lead => Update.State switch
    {
        ReplyState.Waiting => $"… Waiting to say on {Radio}: ",
        ReplyState.Ready => "● Hold your transmit key to say: ",
        ReplyState.Sending when Update.Held => $"▶ Keep holding {Radio}: ",
        ReplyState.Sending => $"▶ Saying on {Radio}: ",
        ReplyState.Sent when Update.Held => $"✓ Let go. Said on {Radio}: ",
        ReplyState.Sent => $"✓ Sent on {Radio}: ",
        ReplyState.Partial when Update.Said == 0 => $"✗ You let go too early on {Radio}. Not said: ",
        ReplyState.Partial => $"✗ You let go early on {Radio}. Said only: ",
        ReplyState.Cancelled => "✗ Stopped: ",
        _ when Update.Held => "✗ Not said: ",
        _ => $"✗ Not sent on {Radio}: ",
    };

    private bool ShowsProgress => Update.State is ReplyState.Sending or ReplyState.Partial;

    /// <summary>What the voice has reached, which the overlay marks.</summary>
    public string Said => ShowsProgress ? Update.Text[..Update.Said] : "";

    public string Unsaid => Update.State == ReplyState.Partial && Update.Said > 0 ? "" : ShowsProgress ? Update.Text[Update.Said..] : Update.Text;

    public string Trail => Update.Problem is null ? "" : $". {Update.Problem}";

    public string Text => Lead + Said + Unsaid + Trail;
}

/// <summary>Which captions are on screen, and for how long.</summary>
public sealed partial class OverlayViewModel : ObservableObject
{
    // Nobody talks for this long, so something has gone wrong and the line shouldn't stay for ever.
    private static readonly TimeSpan UnfinishedLimit = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan NoticeTime = TimeSpan.FromSeconds(8);

    private readonly Func<DateTime> _now;
    private DateTime _noticeEnds;
    private readonly Dictionary<string, int> _speakers = [];

    public OverlayViewModel(OverlaySettings settings, Func<DateTime>? now = null)
    {
        Settings = settings;
        _now = now ?? (() => DateTime.UtcNow);
    }

    public ObservableCollection<CaptionLine> Lines { get; } = [];
    public ObservableCollection<ReplyLine> Replies { get; } = [];

    /// <summary>The reply menu, or null while it's closed.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MenuTitle))]
    public partial MenuView? Menu { get; set; }

    public string? MenuTitle => Menu is null ? null : $"Reply{(Menu.PilotChoosesRadio ? "" : $" on {Menu.RadioLabel ?? ReplyLine.Name(Menu.Radio)}")}   {Menu.Title}";

    [ObservableProperty]
    public partial OverlaySettings Settings { get; set; }

    /// <summary>Whether to label each caption with its radio. Other voice apps don't have them.</summary>
    [ObservableProperty]
    public partial bool ShowRadios { get; set; } = true;

    /// <summary>While true the overlay can be dragged, shows a frame and doesn't let clicks through.</summary>
    [ObservableProperty]
    public partial bool IsMoving { get; set; }

    /// <summary>Shown the whole time, so nobody forgets that a test is being recorded.</summary>
    [ObservableProperty]
    public partial bool IsRecording { get; set; }

    /// <summary>A short message from the app itself, not a radio call.</summary>
    [ObservableProperty]
    public partial string? Notice { get; private set; }

    public void Notify(string message)
    {
        Notice = message;
        _noticeEnds = _now() + NoticeTime;
    }

    public void SteppedOn(Transmission on, Speaker? by) =>
        Notify($"⚠ {by?.Name ?? "Someone"} talked over you on {on.Label ?? ReplyLine.Name(on.Radio)}. Others may have missed your call.");

    public void Show(Caption caption)
    {
        if (Lines.FirstOrDefault(l => l.Caption.Id == caption.Id) is { } line)
        {
            line.Caption = caption;
            line.Changed = _now();
            return;
        }
        // A late update must not bring back a line that has already gone.
        if (caption.State == CaptionState.Partial) return;
        Lines.Add(new CaptionLine(caption, _now(), ColourFor(caption.Speaker)));
        while (Lines.Count > Settings.MaxLines) Lines.RemoveAt(0);
    }

    // By name, so a pilot who reconnects keeps their colour.
    private int ColourFor(Speaker? speaker)
    {
        if (speaker is null) return 0;
        if (!_speakers.TryGetValue(speaker.Name, out var colour)) _speakers[speaker.Name] = colour = _speakers.Count;
        return colour;
    }

    public void Show(ReplyUpdate update)
    {
        if (update.State == ReplyState.Replaced)
        {
            if (Replies.FirstOrDefault(r => r.Update.Id == update.Id) is { } old) Replies.Remove(old);
        }
        else if (Replies.FirstOrDefault(r => r.Update.Id == update.Id) is { } line) (line.Update, line.Changed) = (update, _now());
        else Replies.Add(new ReplyLine(update, _now()));
    }

    public void Remove(long id)
    {
        if (Lines.FirstOrDefault(l => l.Caption.Id == id) is { } line) Lines.Remove(line);
    }

    public void Clear() => Lines.Clear();

    /// <summary>Takes away lines that have been up long enough. Called about once a second.</summary>
    public void Tidy()
    {
        if (_now() >= _noticeEnds) Notice = null;
        foreach (var reply in Replies.Where(r => r.Update.State is ReplyState.Sent or ReplyState.Partial or ReplyState.Failed or ReplyState.Cancelled && _now() - r.Changed >= NoticeTime).ToList())
            Replies.Remove(reply);
        for (var i = Lines.Count - 1; i >= 0; i--)
        {
            var finished = Lines[i].Caption.State is CaptionState.Final or CaptionState.NotUnderstood;
            var limit = finished ? TimeSpan.FromSeconds(Settings.SecondsVisible) : UnfinishedLimit;
            if (_now() - Lines[i].Changed >= limit) Lines.RemoveAt(i);
        }
    }

    /// <summary>One line of each kind, so the overlay can be placed and sized without a real call.</summary>
    public void ShowSamples()
    {
        Clear();
        var marker = new WordMarker("Viper2", ["break", "missile"]);
        Lines.Add(Sample(-4, RadioName.Uhf, CaptionState.Final, marker.Mark("Viper 2, bandit, 040, 25 miles, hot.")));
        Lines.Add(Sample(-3, RadioName.Vhf, CaptionState.Final, marker.Mark("Falcon 3, break left, missile 6 o'clock.")));
        Lines.Add(Sample(-2, RadioName.Guard, CaptionState.Partial, marker.Mark("Mayday, Cowboy 3, bullseye")));
        Lines.Add(Sample(-1, RadioName.Uhf, CaptionState.Receiving, []));
    }

    private static CaptionLine Sample(long id, RadioName radio, CaptionState state, IReadOnlyList<CaptionWord> words) =>
        new(new Caption(id, radio, state, words), DateTime.MaxValue);
}
