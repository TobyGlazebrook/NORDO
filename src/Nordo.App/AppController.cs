// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.IO.Compression;
using Avalonia.Threading;
using Nordo.App.Platform;
using Nordo.App.ViewModels;
using Nordo.Core.Bms;
using Nordo.Core.Captions;
using Nordo.Core.Recording;
using Nordo.Core.Replies;
using Nordo.Core.Setup;
using Nordo.Core.Speech;

namespace Nordo.App;

/// <summary>Owns what outlives any one screen: the settings, the overlay and the running captions. Use it from the UI thread.</summary>
public sealed class AppController
{
    private readonly SettingsStore _store;
    private readonly SemaphoreSlim _switching = new(1);
    private CancellationTokenSource? _stop;
    private Task _running = Task.CompletedTask;
    private bool _quitting;

    public AppController(SettingsStore store, ModelStore models, Log log)
    {
        _store = store;
        Models = models;
        Log = log;
        Settings = store.Load();
        Overlay = new OverlayViewModel(Settings.Overlay) { ShowRadios = Settings.ShowsRadios };
        Page = new CaptionPage(Overlay, log.Write);
        Recorder.Changed += problem => Dispatcher.UIThread.Post(() =>
        {
            Overlay.IsRecording = Recorder.IsRecording;
            if (problem is not null) Overlay.Notify($"✗ {problem}");
        });
    }

    public Settings Settings { get; private set; }
    public ModelStore Models { get; }
    public Log Log { get; }
    public OverlayViewModel Overlay { get; }
    public CaptionPage Page { get; }
    public TestRecorder Recorder { get; } = new();
    public SessionStatus Status { get; private set; } = new(SessionState.Stopped, CaptionSession.StoppedMessage);
    /// <summary>Whether captions are wanted. Spoken replies can be on without them.</summary>
    public bool IsRunning { get; private set; }

    /// <summary>Null until <see cref="UseReplies"/>.</summary>
    public ReplyService? Replies { get; private set; }

    /// <summary>Sends replies when the voice client can't be asked to directly.</summary>
    public CableService? Cable { get; private set; }

    public BriefingStatus Briefing { get; private set; } = new(BriefingState.NotUsed);

    public event Action? StatusChanged;
    public event Action? BriefingChanged;

    /// <summary>Saves the change. Captions need <see cref="RestartAsync"/> to notice anything but the overlay.</summary>
    public void Update(Func<Settings, Settings> change)
    {
        Settings = change(Settings).Checked();
        _store.Save(Settings);
        Overlay.Settings = Settings.Overlay;
        Overlay.ShowRadios = Settings.ShowsRadios;
        Replies?.Apply();
    }

    /// <summary>Looks for a newly printed briefing until cancelled, whether or not captions are running.</summary>
    public async Task WatchBriefingAsync(CancellationToken ct)
    {
        for (var first = true; !ct.IsCancellationRequested; first = false)
        {
            var settings = Settings;
            var found = await Task.Run(() => BriefingStatus.Check(settings.BmsFolder, settings.BriefingInUse, BriefingStatus.FindBmsStart(), DateTime.Now), ct);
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
        Replies?.Apply();
        BriefingChanged?.Invoke();
        if (!announce || !printed) return;
        if (found is { State: BriefingState.Ready, Briefing: { } briefing })
            Overlay.Notify($"✓ Briefing read: {briefing.Flight ?? "your flight"}, {briefing.Callsigns.Count} callsigns");
        else if (found.State == BriefingState.Unreadable)
            Overlay.Notify("✗ The briefing couldn't be read. See NordoBMS for why.");
    }

    public void UseReplies(ISpeechVoice voice, IButtonSource buttons, CableService? cable = null, BmsMemory? memory = null)
    {
        Cable = cable;
        Replies = new ReplyService(this, voice, buttons, memory);
    }

    public void Start()
    {
        if (IsRunning) return;
        IsRunning = true;
        _ = RestartAsync();
    }

    public async Task StopAsync()
    {
        if (!IsRunning) return;
        IsRunning = false;
        await RestartAsync();
        await Recorder.StopAsync(); // The next flight may have different people, who haven't been asked.
        Overlay.Clear();
    }

    /// <summary>Stops what's running, then starts whatever the settings now ask for.</summary>
    public async Task RestartAsync()
    {
        await _switching.WaitAsync();
        try
        {
            if (_stop is { } stop)
            {
                _stop = null;
                await stop.CancelAsync();
                await _running;
                stop.Dispose();
            }
            if (!_quitting && (IsRunning || Settings.RepliesInUse)) Begin();
        }
        finally { _switching.Release(); }
    }

    /// <summary>Lets go of the radio if a reply is being sent, and stops everything.</summary>
    public async Task QuitAsync()
    {
        _quitting = true;
        Replies?.Dispose();
        await RestartAsync();
        Cable?.Dispose();
        Page.Dispose();
        await Recorder.StopAsync();
    }

    private void Begin()
    {
        var session = new CaptionSession(Settings, Models, Log, IsRunning, Cable is { } cable ? cable.CreateSender : null, recorder: Recorder,
            throughSrs: Cable is { } srsCable ? srsCable.CreateSrsSender : null);
        session.StatusChanged += status => Dispatcher.UIThread.Post(() => SetStatus(status));
        session.CaptionChanged += caption => Dispatcher.UIThread.Post(() => Overlay.Show(caption));
        session.CaptionRemoved += id => Dispatcher.UIThread.Post(() => Overlay.Remove(id));
        session.ReplySenderChanged += sender => Dispatcher.UIThread.Post(() => Replies?.SetSender(sender));
        _stop = new CancellationTokenSource();
        var ct = _stop.Token;
        _running = Task.Run(() => session.RunAsync(ct), CancellationToken.None);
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
            // Phrases can hold callsigns too, and a sound device's name can hold its owner's.
            copy.Save(Settings with { OwnCallsign = "", Callsigns = [], ListenDevice = Settings.ListenDevice.Length > 0 ? "(left out)" : "", Replies = Settings.Replies with { Phrases = new PhraseSet([]), Binds = Settings.Replies.Binds.Where(b => b.Phrase is null).ToList() } });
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
