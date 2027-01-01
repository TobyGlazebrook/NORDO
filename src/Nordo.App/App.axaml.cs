// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Platform;
using Nordo.App.Platform;
using Nordo.App.ViewModels;
using Nordo.App.Views;
using Nordo.Core.Setup;
using Nordo.Core.Speech;

namespace Nordo.App;

public sealed class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop) Start(desktop);
        base.OnFrameworkInitializationCompleted();
    }

    private void Start(IClassicDesktopStyleApplicationLifetime desktop)
    {
        var log = new Log(AppPaths.Log);
        log.Write($"NordoBMS {AppInfo.Version} started on {Environment.OSVersion}.");
        var models = new ModelStore(AppPaths.Models, new HttpClient { Timeout = Timeout.InfiniteTimeSpan });
        var app = new AppController(new SettingsStore(AppPaths.Settings), models, log);
        var overlay = new OverlayWindow(app);
        overlay.Show();
        app.UseReplies(new WindowsVoice(() => app.Settings.Replies), new WindowsButtons(overlay.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero, log.Write), CableService.ForWindows(() => app.Settings.Replies));

        // Closing the window leaves captions running in the tray, so quitting has to be chosen.
        desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        desktop.ShutdownRequested += (_, _) => app.Recorder.Dispose(); // Windows is shutting down, so finish any recording.
        var main = new MainViewModel(app, new Updater(log));
        var window = new MainWindow(app) { DataContext = main };
        window.Closing += (_, e) =>
        {
            if (e.CloseReason != WindowCloseReason.WindowClosing) return;
            e.Cancel = true;
            window.Hide();
        };
        desktop.MainWindow = window;

        void Open()
        {
            window.Show();
            window.WindowState = WindowState.Normal;
            window.Activate();
        }
        var menu = new NativeMenu();
        menu.Add(Item("Open NordoBMS", Open));
        menu.Add(Item("Turn captions on or off", () => main.ToggleCommand.Execute(null)));
        menu.Add(new NativeMenuItemSeparator());
        menu.Add(Item("Quit", async () =>
        {
            await app.QuitAsync();
            desktop.Shutdown();
        }));
        var icon = new WindowIcon(AssetLoader.Open(new Uri("avares://NordoBMS/Assets/nordo.ico")));
        window.Icon = icon;
        var tray = new TrayIcon { Icon = icon, ToolTipText = "NordoBMS", Menu = menu };
        tray.Clicked += (_, _) => Open();
        TrayIcon.SetIcons(this, [tray]);

        if (app.Settings.SetupComplete && models.Ready) app.Start();
        else _ = app.RestartAsync(); // Spoken replies work without captions.
        app.Page.Show(app.Settings.CaptionPage);
        _ = app.WatchBriefingAsync(CancellationToken.None);
        _ = app.FollowGamesAsync(CancellationToken.None);
        _ = main.CheckForUpdatesAsync();
    }

    private static NativeMenuItem Item(string text, Action action)
    {
        var item = new NativeMenuItem(text);
        item.Click += (_, _) => action();
        return item;
    }
}
