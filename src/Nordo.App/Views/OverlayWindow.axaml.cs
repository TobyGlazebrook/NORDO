// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Nordo.App.Platform;
using Nordo.App.ViewModels;

namespace Nordo.App.Views;

/// <summary>Floats over the game. It never takes focus, and lets clicks through unless it's being moved.</summary>
public sealed partial class OverlayWindow : Window
{
    private readonly AppController _app;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };

    public OverlayWindow(AppController app)
    {
        _app = app;
        InitializeComponent();
        DataContext = app.Overlay;
        Width = app.Settings.Overlay.Width;
        app.Overlay.PropertyChanged += OnOverlayChanged;
        _timer.Tick += (_, _) =>
        {
            _app.Overlay.Tidy();
            OverlayWindowStyle.KeepOnTop(this);
        };
        Opened += (_, _) =>
        {
            Place();
            OverlayWindowStyle.Apply(this, clickThrough: !_app.Overlay.IsMoving);
            _timer.Start();
        };
        Closed += (_, _) =>
        {
            _timer.Stop();
            app.Overlay.PropertyChanged -= OnOverlayChanged;
        };
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (_app.Overlay.IsMoving && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) BeginMoveDrag(e);
    }

    private void OnOverlayChanged(object? sender, PropertyChangedEventArgs e)
    {
        Width = _app.Overlay.Settings.Width;
        if (e.PropertyName != nameof(OverlayViewModel.IsMoving)) return;

        var moving = _app.Overlay.IsMoving;
        Frame.BorderBrush = moving ? Brush.Parse("#56B4E9") : Brushes.Transparent;
        OverlayWindowStyle.Apply(this, clickThrough: !moving);
        if (!moving) _app.Update(s => s with { Overlay = s.Overlay with { X = Position.X, Y = Position.Y } });
    }

    private void Place()
    {
        var overlay = _app.Settings.Overlay;
        var size = new PixelSize((int)(Width * DesktopScaling), (int)(120 * DesktopScaling));
        // The saved place may be on a monitor that has since been unplugged.
        if (overlay is { X: { } x, Y: { } y } && Screens.All.Any(s => s.Bounds.Intersects(new PixelRect(new PixelPoint(x, y), size))))
        {
            Position = new PixelPoint(x, y);
            return;
        }
        if ((Screens.Primary ?? Screens.All.FirstOrDefault())?.Bounds is { } screen)
            Position = new PixelPoint(screen.X + (screen.Width - size.Width) / 2, screen.Y + screen.Height / 8);
    }
}
