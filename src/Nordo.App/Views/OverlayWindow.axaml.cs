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
using Nordo.Core.Setup;

namespace Nordo.App.Views;

/// <summary>Floats over the game. It never takes focus, and lets clicks through unless it's being moved.</summary>
public sealed partial class OverlayWindow : Window
{
    private const double GripWidth = 16;
    private static readonly Cursor MoveCursor = new(StandardCursorType.SizeAll);
    private static readonly Cursor ResizeCursor = new(StandardCursorType.SizeWestEast);

    private readonly AppController _app;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private Resize? _resize;

    public OverlayWindow(AppController app)
    {
        _app = app;
        InitializeComponent();
        DataContext = app.Overlay;
        Width = app.Settings.Overlay.Width;
        app.Overlay.PropertyChanged += OnOverlayChanged;
        app.GameChanged += Place;
        _timer.Tick += (_, _) =>
        {
            _app.Overlay.Tidy();
            _app.Replies?.Tick();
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
            app.GameChanged -= Place;
        };
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!_app.Overlay.IsMoving || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        if (SideAt(e) is not { } left)
        {
            BeginMoveDrag(e);
            return;
        }
        _resize = new Resize(left, this.PointToScreen(e.GetPosition(this)).X, Width, Position);
        e.Pointer.Capture(this);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (!_app.Overlay.IsMoving) return;
        if (_resize is not { } start)
        {
            Cursor = SideAt(e) is null ? MoveCursor : ResizeCursor;
            return;
        }

        // Measure on the screen, because the window itself moves when its left side is dragged.
        var moved = (this.PointToScreen(e.GetPosition(this)).X - start.PointerX) / DesktopScaling;
        var width = Math.Round(Math.Clamp(start.Width + (start.Left ? -moved : moved), OverlaySettings.MinWidth, OverlaySettings.MaxWidth));
        _app.Overlay.Settings = _app.Overlay.Settings with { Width = width };
        if (start.Left) Position = start.Position.WithX(start.Position.X + (int)Math.Round((start.Width - width) * DesktopScaling));
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        e.Pointer.Capture(null);
    }

    // Also reached when something else takes the mouse away mid-drag.
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (_resize is null) return;
        _resize = null;
        Save();
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (!_app.Overlay.IsMoving || e.Delta.Y == 0) return;
        _app.Update(s => s with { Overlay = s.Overlay with { FontSize = s.Overlay.FontSize + Math.Sign(e.Delta.Y) } });
        e.Handled = true;
    }

    /// <returns>True for the left side, false for the right, null for anywhere else.</returns>
    private bool? SideAt(PointerEventArgs e)
    {
        var x = e.GetPosition(this).X;
        return x <= GripWidth ? true : x >= Bounds.Width - GripWidth ? false : null;
    }

    private void Save() => _app.Update(s => s with
    {
        Overlay = s.Overlay with { X = Position.X, Y = Position.Y, Width = _app.Overlay.Settings.Width },
    });

    private void OnOverlayChanged(object? sender, PropertyChangedEventArgs e)
    {
        Width = _app.Overlay.Settings.Width;
        if (e.PropertyName != nameof(OverlayViewModel.IsMoving)) return;

        var moving = _app.Overlay.IsMoving;
        Frame.BorderBrush = moving ? Brush.Parse("#56B4E9") : Brushes.Transparent;
        OverlayWindowStyle.Apply(this, clickThrough: !moving);
        if (moving) return;
        Cursor = null;
        _resize = null;
        Save();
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

    /// <summary>Where things were when the drag began.</summary>
    private sealed record Resize(bool Left, int PointerX, double Width, PixelPoint Position);
}
