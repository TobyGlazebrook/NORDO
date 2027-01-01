// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Nordo.Core.Captions;
using Nordo.Core.Radio;

namespace Nordo.App.Views;

/// <summary>Draws one caption. Every meaning has a word, weight or shape as well as a colour.</summary>
public sealed class CaptionText : TextBlock
{
    public static readonly StyledProperty<Caption?> CaptionProperty = AvaloniaProperty.Register<CaptionText, Caption?>(nameof(Caption));

    public static readonly StyledProperty<int> SpeakerColourProperty = AvaloniaProperty.Register<CaptionText, int>(nameof(SpeakerColour));

    public static readonly StyledProperty<bool> ShowRadioProperty = AvaloniaProperty.Register<CaptionText, bool>(nameof(ShowRadio), defaultValue: true);

    // Lightened to read well on a dark background, and apart from the radio colours. After four speakers they
    // repeat, which is safe because the name is always shown.
    private static readonly IBrush[] Speakers = [Brush.Parse("#4CD6A8"), Brush.Parse("#F0A6CF"), Brush.Parse("#FF8A4C"), Brush.Parse("#8FA8FF")];

    // From the Okabe-Ito palette, which stays distinct with colour-blindness.
    private static readonly IBrush Uhf = Brush.Parse("#56B4E9");
    private static readonly IBrush Vhf = Brush.Parse("#E69F00");
    private static readonly IBrush Guard = Brush.Parse("#F0E442");
    private static readonly IBrush Unknown = Brush.Parse("#C8D0D6");
    private static readonly IBrush Unfinished = Brush.Parse("#C8D0D6");
    private static readonly IBrush SteppedOn = Brush.Parse("#FF9B8F");
    private static readonly IBrush UrgentBack = Brush.Parse("#FFFFFF");
    private static readonly IBrush UrgentFront = Brush.Parse("#8A1C00");

    public CaptionText()
    {
        TextWrapping = TextWrapping.Wrap;
        Foreground = Brushes.White;
    }

    // Style it as an ordinary TextBlock.
    protected override Type StyleKeyOverride => typeof(TextBlock);

    public Caption? Caption
    {
        get => GetValue(CaptionProperty);
        set => SetValue(CaptionProperty, value);
    }

    public int SpeakerColour
    {
        get => GetValue(SpeakerColourProperty);
        set => SetValue(SpeakerColourProperty, value);
    }

    public bool ShowRadio
    {
        get => GetValue(ShowRadioProperty);
        set => SetValue(ShowRadioProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == CaptionProperty || change.Property == SpeakerColourProperty || change.Property == ShowRadioProperty) Draw();
    }

    private void Draw()
    {
        var inlines = Inlines ??= [];
        inlines.Clear();
        if (Caption is not { } caption) return;

        var (name, colour) = caption.Radio switch
        {
            RadioName.Uhf => ("UHF", Uhf),
            RadioName.Vhf => ("VHF", Vhf),
            RadioName.Guard => ("GUARD", Guard),
            _ => ("RADIO", Unknown),
        };
        if (ShowRadio) inlines.Add(new Run((caption.RadioLabel ?? name) + "  ") { Foreground = colour, FontWeight = FontWeight.Bold });
        if (caption.Speaker is { } speaker)
            inlines.Add(new Run(speaker.Name + ":  ") { Foreground = Speakers[SpeakerColour % Speakers.Length], FontWeight = FontWeight.Bold });

        switch (caption.State)
        {
            case CaptionState.Receiving:
                inlines.Add(new Run("● receiving…") { Foreground = colour });
                break;
            case CaptionState.NotUnderstood:
                inlines.Add(new Run("(call not understood)") { FontStyle = FontStyle.Italic, Foreground = Unfinished });
                break;
            default:
                foreach (var word in caption.Words) inlines.AddRange([Word(word, caption.State), new Run(" ")]);
                if (caption.State == CaptionState.Partial) inlines.Add(new Run("…") { Foreground = colour });
                break;
        }
        if (caption.SteppedOn) inlines.Add(new Run("  ⚠ stepped on") { Foreground = SteppedOn, FontWeight = FontWeight.Bold });
        AutomationProperties.SetName(this, $"{name}{(caption.Speaker is null ? "" : $", {caption.Speaker.Name}")}{(caption.SteppedOn ? ", stepped on" : "")}: {caption.Text}");
    }

    private static Run Word(CaptionWord word, CaptionState state)
    {
        var run = new Run(word.Text);
        if (state == CaptionState.Partial) (run.FontStyle, run.Foreground) = (FontStyle.Italic, Unfinished);
        if (word.Emphasis == Emphasis.OwnCallsign) (run.FontWeight, run.TextDecorations) = (FontWeight.Bold, Avalonia.Media.TextDecorations.Underline);
        if (word.Emphasis == Emphasis.Urgent)
        {
            run.Text = $" {word.Text} ";
            (run.FontWeight, run.Background, run.Foreground) = (FontWeight.Bold, UrgentBack, UrgentFront);
        }
        return run;
    }
}
