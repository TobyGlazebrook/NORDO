// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Nordo.Core.Setup;

namespace Nordo.App.ViewModels;

/// <summary>Overlay changes show at once. The rest apply together, because they restart captions.</summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly AppController _app;
    private bool _loading;

    public SettingsViewModel(AppController app)
    {
        _app = app;
        Reload();
        // The overlay can also be resized with the mouse.
        app.Overlay.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(OverlayViewModel.Settings)) ReloadOverlay();
        };
    }

    [ObservableProperty]
    public partial double FontSize { get; set; }

    [ObservableProperty]
    public partial double Width { get; set; }

    /// <summary>A percentage.</summary>
    [ObservableProperty]
    public partial double Opacity { get; set; }

    [ObservableProperty]
    public partial double SecondsVisible { get; set; }

    [ObservableProperty]
    public partial double MaxLines { get; set; }

    [ObservableProperty]
    public partial string OwnCallsign { get; set; } = "";

    /// <summary>Whether there can be a briefing to take callsigns from.</summary>
    [ObservableProperty]
    public partial bool UsesBms { get; private set; }

    public string OwnCallsignHint => UsesBms ? "Leave empty to use the briefing" : "What people call you";

    [ObservableProperty]
    public partial bool UseBriefing { get; set; }

    [ObservableProperty]
    public partial bool FixCallsigns { get; set; }

    [ObservableProperty]
    public partial string Callsigns { get; set; } = "";

    [ObservableProperty]
    public partial string UrgentWords { get; set; } = "";

    [ObservableProperty]
    public partial bool ShowPartial { get; set; }

    [ObservableProperty]
    public partial bool CaptionPage { get; set; }

    public string PageAddress => Nordo.App.CaptionPage.Address;

    [ObservableProperty]
    public partial string? PageProblem { get; set; }

    [ObservableProperty]
    public partial double Threads { get; set; }

    [ObservableProperty]
    public partial string? Saved { get; set; }

    public void Reload()
    {
        _loading = true;
        var settings = _app.Settings;
        OwnCallsign = settings.OwnCallsign;
        UseBriefing = settings.UseBriefing;
        UsesBms = settings.UsesBms;
        OnPropertyChanged(nameof(OwnCallsignHint));
        FixCallsigns = settings.FixCallsigns;
        Callsigns = string.Join(Environment.NewLine, settings.Callsigns);
        UrgentWords = string.Join(Environment.NewLine, settings.UrgentWords);
        ShowPartial = settings.ShowPartial;
        Threads = settings.Threads;
        CaptionPage = settings.CaptionPage;
        _loading = false;
        ReloadOverlay();
    }

    private void ReloadOverlay()
    {
        _loading = true;
        var overlay = _app.Overlay.Settings;
        FontSize = overlay.FontSize;
        Width = overlay.Width;
        Opacity = overlay.Opacity * 100;
        SecondsVisible = overlay.SecondsVisible;
        MaxLines = overlay.MaxLines;
        _loading = false;
    }

    partial void OnFontSizeChanged(double value) => SaveOverlay();
    partial void OnWidthChanged(double value) => SaveOverlay();
    partial void OnOpacityChanged(double value) => SaveOverlay();
    partial void OnSecondsVisibleChanged(double value) => SaveOverlay();
    partial void OnMaxLinesChanged(double value) => SaveOverlay();

    partial void OnCaptionPageChanged(bool value)
    {
        if (_loading) return;
        _app.Update(s => s with { CaptionPage = value });
        PageProblem = _app.Page.Show(value);
    }

    private void SaveOverlay()
    {
        if (_loading) return;
        _app.Update(s => s with
        {
            Overlay = s.Overlay with
            {
                FontSize = FontSize,
                Width = Width,
                Opacity = Opacity / 100,
                SecondsVisible = (int)SecondsVisible,
                MaxLines = (int)MaxLines,
            },
        });
    }

    [RelayCommand]
    private async Task Save()
    {
        _app.Update(s => s with
        {
            OwnCallsign = OwnCallsign.Trim(),
            UseBriefing = UseBriefing,
            FixCallsigns = FixCallsigns,
            Callsigns = Split(Callsigns),
            UrgentWords = Split(UrgentWords),
            ShowPartial = ShowPartial,
            Threads = (int)Threads,
        });
        Reload();
        await _app.RestartAsync();
        Saved = "Saved.";
        await Task.Delay(3000);
        Saved = null;
    }

    private static IReadOnlyList<string> Split(string text) =>
        text.Split(['\r', '\n', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct().ToList();
}
