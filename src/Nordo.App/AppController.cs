// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.IO.Compression;
using Avalonia.Threading;
using Nordo.App.Platform;
using Nordo.App.ViewModels;
using Nordo.Core.Bms;
using Nordo.Core.Captions;
using Nordo.Core.Setup;
using Nordo.Core.Speech;

namespace Nordo.App;

/// <summary>Owns what outlives any one screen: the settings, the overlay and the running captions. Use it from the UI thread.</summary>
public sealed class AppController
{
    private readonly SettingsStore _store;
    private CancellationTokenSource? _stop;
    private Task _running = Task.CompletedTask;

    public AppController(SettingsStore store, ModelStore models, Log log)
    {
        _store = store;
        Models = models;
        Log = log;
        Settings = store.Load();
        Overlay = new OverlayViewModel(Settings.Overlay);
    }

    public Settings Settings { get; private set; }
    public ModelStore Models { get; }
    public Log Log { get; }
    public OverlayViewModel Overlay { get; }
    public SessionStatus Status { get; private set; } = new(SessionState.Stopped, CaptionSession.StoppedMessage);
    public bool IsRunning => _stop is not null;

    public BriefingStatus Briefing { get; private set; } = new(BriefingState.NotUsed);

    public event Action? StatusChanged;
    public event Action? BriefingChanged;

    /// <summary>Saves the change. Captions need <see cref="RestartAsync"/> to notice anything but the overlay.</summary>
    public void Update(Func<Settings, Settings> change)
    {
        Settings = change(Settings).Checked();
        _store.Save(Settings);
        Overlay.Settings = Settings.Overlay;
    }

    /// <summary>Looks for a newly printed briefing until cancelled, whether or not captions are running.</summary>
    public async Task WatchBriefingAsync(CancellationToken ct)
    {
        for (var first = true; !ct.IsCancellationRequested; first = false)
        {
            var settings = Settings;
            var found = await Task.Run(() => BriefingStatus.Check(settings.BmsFolder, settings.UseBriefing, BriefingStatus.FindBmsStart(), DateTime.Now), ct);
            SetBriefing(found, announce: !first);
            await Task.Delay(TimeSpan.FromSeconds(2), ct);
        }
    }

    /// <param name="announce">Show new briefings on the overlay, because the pilot is probably looking at BMS.</param>
    internal void SetBriefing(BriefingStatus found, bool announce)
    {
        var printed = found.PrintedAt is not null && found.PrintedAt != Briefing.PrintedAt;
        var changed = printed || found.State != Briefing.State;
        Briefing = found;
        if (!changed) return;
        BriefingChanged?.Invoke();
        if (!announce || !printed) return;
        if (found is { State: BriefingState.Ready, Briefing: { } briefing })
            Overlay.Notify($"✓ Briefing read: {briefing.Flight ?? "your flight"}, {briefing.Callsigns.Count} callsigns");
        else if (found.State == BriefingState.Unreadable)
            Overlay.Notify("✗ The briefing couldn't be read. See NordoBMS for why.");
    }

    public void Start()
    {
        if (_stop is not null) return;
        _stop = new CancellationTokenSource();
        var session = new CaptionSession(Settings, Models, Log);
        session.StatusChanged += status => Dispatcher.UIThread.Post(() => SetStatus(status));
        session.CaptionChanged += caption => Dispatcher.UIThread.Post(() => Overlay.Show(caption));
        session.CaptionRemoved += id => Dispatcher.UIThread.Post(() => Overlay.Remove(id));
        var ct = _stop.Token;
        _running = Task.Run(() => session.RunAsync(ct), CancellationToken.None);
    }

    public async Task StopAsync()
    {
        if (_stop is null) return;
        var stop = _stop;
        _stop = null;
        await stop.CancelAsync();
        await _running;
        stop.Dispose();
        Overlay.Clear();
    }

    public async Task RestartAsync()
    {
        if (!IsRunning) return;
        await StopAsync();
        Start();
    }

    /// <summary>Settings and the log, for sending to whoever is helping. Callsigns and the user's Windows name are left out.</summary>
    public async Task ExportDiagnosticsAsync(Stream target)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string Clean(string text) => home.Length == 0 ? text
            : text.Replace(home.Replace("\\", "\\\\"), "%USERPROFILE%").Replace(home, "%USERPROFILE%");

        var folder = Directory.CreateTempSubdirectory("nordo-").FullName;
        try
        {
            var copy = new SettingsStore(Path.Combine(folder, "settings.json"));
            copy.Save(Settings with { OwnCallsign = "", Callsigns = [] });
            await File.WriteAllTextAsync(copy.Path, Clean(await File.ReadAllTextAsync(copy.Path)));
            if (File.Exists(Log.Path)) await File.WriteAllTextAsync(Path.Combine(folder, "nordo.log"), Clean(await File.ReadAllTextAsync(Log.Path)));
            await File.WriteAllTextAsync(Path.Combine(folder, "about.txt"),
                $"NordoBMS {AppInfo.Version}{Environment.NewLine}{Environment.OSVersion}{Environment.NewLine}{Environment.ProcessorCount} processor threads{Environment.NewLine}Speech model ready: {Models.Ready}{Environment.NewLine}");
            using var memory = new MemoryStream();
            ZipFile.CreateFromDirectory(folder, memory);
            memory.Position = 0;
            await memory.CopyToAsync(target);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private void SetStatus(SessionStatus status)
    {
        // Something changed while flying, so say it where the pilot is looking.
        if (Status.State == SessionState.Listening && status is { State: SessionState.Listening, Warning: { } warning }) Overlay.Notify($"✗ {warning}");
        Status = status;
        StatusChanged?.Invoke();
    }
}

internal static class AppInfo
{
    public static string Version { get; } = typeof(AppInfo).Assembly.GetName().Version?.ToString(3) ?? "unknown";
}
