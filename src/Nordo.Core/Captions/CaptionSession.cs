// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.Concurrent;
using System.Diagnostics;
using Nordo.Core.Audio;
using Nordo.Core.Bms;
using Nordo.Core.Radio;
using Nordo.Core.Replies;
using Nordo.Core.Recording;
using Nordo.Core.Setup;
using Nordo.Core.Speech;

namespace Nordo.Core.Captions;

/// <summary><see cref="RepliesOnly"/> is when the pilot wants spoken replies without captions.</summary>
public enum SessionState { Stopped, Loading, WaitingForClient, Listening, RepliesOnly, Failed }

/// <param name="Warning">Something that will make captions worse, and what to do about it.</param>
public sealed record SessionStatus(SessionState State, string Message, string? Warning = null);

/// <summary>
/// Keeps captions running: waits for the voice client to start, listens to it, and waits again when it closes.
/// </summary>
/// <param name="captions">False to connect only for spoken replies, which needs no speech model.</param>
/// <param name="recorder">Given everything, and saves it only while the pilot is recording a test.</param>
/// <param name="throughSrs">The same for SimpleRadio, which says itself who is talking.</param>
/// <param name="throughBms">Makes something that can send replies through any voice client. It's given a way to tell whether someone is talking.</param>
internal sealed class CaptionSession(Settings settings, ModelStore models, Log log, bool captions = true,
    Func<Func<RadioName, bool>, IReplySender>? throughBms = null, BmsMemory? memory = null, TestRecorder? recorder = null,
    Func<SrsTransmissions, IReplySender>? throughSrs = null)
{
    public const string StoppedMessage = "Turn them on before you start playing. NordoBMS then waits for your voice app and starts by itself.";
    private static readonly TimeSpan RadiosEvery = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan LookEvery = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan OpenFreqStartup = TimeSpan.FromSeconds(10);

    /// <summary>All of these are raised on background threads.</summary>
    public event Action<SessionStatus>? StatusChanged;
    public event Action<Caption>? CaptionChanged;
    public event Action<long>? CaptionRemoved;
    /// <summary>What can send replies now, or null if nothing can.</summary>
    public event Action<IReplySender?>? ReplySenderChanged;
    /// <summary>Someone talked over the pilot. Says where, and who if that's known.</summary>
    public event Action<Transmission, Speaker?>? PilotSteppedOn;

    private readonly BmsMemory _memory = memory ?? BmsMemory.Windows;

    private BmsInstall? Bms => settings.BmsFolder is { } folder ? new BmsInstall(folder) : null;

    /// <summary>Runs until cancelled. Faults are reported through <see cref="StatusChanged"/> and retried.</summary>
    public async Task RunAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                Report(SessionState.WaitingForClient, $"Waiting for {settings.ClientName} to {(UsesDevice ? "be connected" : "start")}.");
                var process = await WaitForClientAsync(ct);
                await Task.Run(() => Listen(process, ct), CancellationToken.None);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            catch (Exception e)
            {
                log.Write($"Session failed: {e.GetType().Name}: {e.Message}");
                Report(SessionState.Failed, $"Captions stopped: {e.Message} Trying again shortly.");
                try { await Task.Delay(TimeSpan.FromSeconds(10), ct); }
                catch (OperationCanceledException) { }
            }
        }
        Report(SessionState.Stopped, StoppedMessage);
    }

    private bool UsesDevice => settings.VoiceClient == VoiceClient.Device;

    /// <returns>The process to listen to, or null for a sound device.</returns>
    private async Task<int?> WaitForClientAsync(CancellationToken ct)
    {
        while (true)
        {
            if (UsesDevice && OperatingSystem.IsWindows() && AudioDevice.Find(AudioDirection.Playback, settings.ListenDevice) is not null) return null;
            if (FindProcess(settings.ProcessName) is { } id) return id;
            await Task.Delay(LookEvery, ct);
        }
    }

    private void Listen(int? processId, CancellationToken ct)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (!captions && processId is { } client) // There are no replies through a device.
        {
            ListenForReplies(client, stop, ct);
            return;
        }
        Report(SessionState.Loading, "Loading the speech model.");
        var briefingTime = BriefingTime(); // Before reading it, so a change during the read is noticed.
        var briefing = BriefingStatus.Check(settings.BmsFolder, settings.BriefingInUse, null, DateTime.Now).Briefing;

        var (adapter, layout, layoutProblem) = CreateAdapter(processId, ct);
        using var closing = adapter;
        using var pipeline = CreatePipeline(briefing, layout);
        _ = pipeline.Completion.ContinueWith(_ => Cancel(stop), TaskScheduler.Default);
        // A device stops by itself when it goes away.
        if (processId is { } watched) _ = Task.Run(() => WatchAsync(watched, briefingTime, stop), CancellationToken.None);

        var listening = adapter is OpenFreqAdapter ? "Connected to OpenFreq's NordoBMS link. Captions show who is talking."
            : settings.VoiceClient == VoiceClient.OpenFreq ? "Listening to OpenFreq without the NordoBMS link, so captions can't show who is talking."
            : $"Listening to {settings.ClientName}.";
        Report(SessionState.Listening, listening, layoutProblem);
        var last = layoutProblem;
        var recorded = new Dictionary<RadioName, CockpitRadio>();
        void Check(IReadOnlyList<CockpitRadio> radios)
        {
            if (recorder is not { IsRecording: true }) recorded.Clear();
            else foreach (var radio in radios)
            {
                if (recorded.GetValueOrDefault(radio.Radio) == radio) continue;
                recorded[radio.Radio] = radio;
                recorder.Add(radio);
            }
            var problem = CockpitRadio.Problem(radios) ?? layoutProblem;
            if (problem == last) return;
            last = problem;
            Report(SessionState.Listening, listening, problem);
        }
        // The modified OpenFreq says which radios are on. For ordinary clients, ask BMS.
        if (adapter is OpenFreqAdapter openFreq)
        {
            openFreq.RadiosChanged += Check;
            openFreq.PilotSteppedOn += (on, by) => PilotSteppedOn?.Invoke(on, by);
            if (recorder is not null) openFreq.VoiceHeard += recorder.AddAudio;
        }
        else if (settings.UsesBms) _ = Task.Run(() => WatchRadiosAsync(Check, stop), CancellationToken.None);
        // A device's name can hold its owner's.
        log.Write($"Listening to {(UsesDevice ? "a sound device" : settings.ProcessName)}. Adapter: {adapter.GetType().Name}. Radio labels: {adapter.Capabilities.HasFlag(RadioCapabilities.RadioLabels)}. Briefing: {briefing is not null}.");

        var talking = new ConcurrentDictionary<long, RadioName>();
        ReplySenderChanged?.Invoke(adapter as IReplySender ?? (adapter is SrsAdapter srs ? SrsSender(srs.Heard) : Sender(radio => talking.Values.Any(r => r == radio || r == RadioName.Unknown))));
        try
        {
            adapter.Run(radioEvent =>
            {
                if (radioEvent is CallStarted started) talking[started.CallId] = started.Radio;
                else if (radioEvent is CallEnded or CallCancelled) talking.TryRemove(radioEvent.CallId, out _);
                recorder?.Add(radioEvent);
                pipeline.Accept(radioEvent);
            }, stop.Token);
        }
        finally { ReplySenderChanged?.Invoke(null); }
        if (pipeline.Completion.IsFaulted) pipeline.Completion.GetAwaiter().GetResult();
        log.Write("Stopped listening.");
    }

    private void ListenForReplies(int processId, CancellationTokenSource stop, CancellationToken ct)
    {
        _ = Task.Run(() => WatchAsync(processId, BriefingTime(), stop), CancellationToken.None);
        using var adapter = ConnectCompanion(processId, null, ct);
        if (adapter is null)
        {
            var heard = new SrsTransmissions();
            var usesSrs = settings.VoiceClient == VoiceClient.Srs;
            using var feed = usesSrs ? SrsFeed.TryOpen(heard) : null;
            Report(SessionState.RepliesOnly, "Spoken replies are on.", usesSrs && feed is null ? PortInUse("Replies can't be sent") : null);
            ReplySenderChanged?.Invoke(usesSrs ? SrsSender(heard) : Sender(_ => false)); // Without captions, nothing hears other people talking.
            try { stop.Token.WaitHandle.WaitOne(); }
            finally { ReplySenderChanged?.Invoke(null); }
            return;
        }
        Report(SessionState.RepliesOnly, "Spoken replies are ready.");
        log.Write("Connected for replies only.");
        ReplySenderChanged?.Invoke(adapter);
        adapter.PilotSteppedOn += (on, by) => PilotSteppedOn?.Invoke(on, by);
        try { adapter.Run(_ => { }, stop.Token); }
        finally { ReplySenderChanged?.Invoke(null); }
    }

    private IReplySender? Sender(Func<RadioName, bool> busy) => settings.RepliesInUse ? throughBms?.Invoke(busy) : null;

    private IReplySender? SrsSender(SrsTransmissions heard) => settings.RepliesInUse ? throughSrs?.Invoke(heard) : null;

    private static string PortInUse(string effect) =>
        $"{effect}, because another program is using SimpleRadio's port for cockpit panels ({SrsFeed.Port}). Close it, then turn captions off and on here.";

    private async Task WatchRadiosAsync(Action<IReadOnlyList<CockpitRadio>> check, CancellationTokenSource stop)
    {
        try
        {
            while (!stop.IsCancellationRequested)
            {
                // The menus don't say what the cockpit will be like, and IVC can keep this memory after BMS has closed.
                check(_memory.KeyFile() is not null && _memory.Cockpit() is { InCockpit: true } cockpit ? cockpit.Radios : []);
                await Task.Delay(RadiosEvery, stop.Token);
            }
        }
        catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException) { }
    }

    /// <returns>Null if this OpenFreq doesn't have the companion link.</returns>
    private OpenFreqAdapter? ConnectCompanion(int processId, string? vadModel, CancellationToken ct)
    {
        if (settings.VoiceClient != VoiceClient.OpenFreq) return null;
        while (true)
        {
            if (OpenFreqAdapter.TryConnectAsync(vadModel, ct).GetAwaiter().GetResult() is { } companion) return companion;
            // It may still be starting up.
            if (StartTime(processId) is not { } started || DateTime.UtcNow - started > OpenFreqStartup) return null;
            ct.ThrowIfCancellationRequested();
        }
    }

    /// <summary>Prefers OpenFreq's companion link, because it knows who is talking.</summary>
    private (IRadioAdapter Adapter, StereoLayout Layout, string? Problem) CreateAdapter(int? processId, CancellationToken ct)
    {
        if (processId is { } client && ConnectCompanion(client, models.Vad, ct) is { } companion) return (companion, StereoLayout.Mixed, null);

        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Listening to a voice client needs Windows.");
        var (layout, problem) = processId is { } played ? Layout(played) : (StereoLayout.Mixed, null);
        IAudioSource source = processId is { } process ? new ProcessLoopback(process) : new DeviceLoopback(settings.ListenDevice);
        if (recorder is not null) source = new RecordedSource(source, recorder);
        if (settings.VoiceClient != VoiceClient.Srs) return (new GenericAdapter(source, models.Vad, layout), layout, problem);

        var heard = new SrsTransmissions();
        var feed = SrsFeed.TryOpen(heard);
        return (new SrsAdapter(source, models.Vad, heard, feed), layout, feed is not null ? null
            : PortInUse($"Captions can't show which radio a call is on or who is talking{(settings.RepliesInUse ? ", and replies can't be sent" : "")}"));
    }

    private (StereoLayout Layout, string? Problem) Layout(int processId)
    {
        if (settings.VoiceClient == VoiceClient.OpenFreq)
        {
            var layout = OpenFreqSettings.ReadLayout(ProgramFolder(processId));
            return (layout, layout.Separated ? null
                : "Captions can't show which radio a call came from. In OpenFreq's settings, move Radio 1 Pan fully left and Radio 2 Pan fully right. Then turn captions off and on here.");
        }
        // Other apps only move voices around for effect, if at all.
        if (!settings.UsesBms || Bms is not { } bms) return (StereoLayout.Mixed, null);

        return ChooseLayout(IvcSettings.ReadLayout(bms.IvcSettingsFile), File.GetLastWriteTimeUtc(bms.IvcSettingsFile), StartTime(processId));
    }

    private static DateTime? StartTime(int processId)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            return process.StartTime.ToUniversalTime();
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    private static string? ProgramFolder(int processId)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            return Path.GetDirectoryName(process.MainModule?.FileName);
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    /// <summary>IVC reads its settings only when it starts, so a later change can't be trusted: every call would look like Guard.</summary>
    internal static (StereoLayout Layout, string? Problem) ChooseLayout(StereoLayout saved, DateTime savedAt, DateTime? clientStarted)
    {
        if (savedAt > clientStarted)
            return (StereoLayout.Mixed, "IVC's settings changed after it started. Close IVC and start it again so captions can show which radio each call is on.");
        return saved.Separated
            ? (saved, null)
            : (saved, "IVC is playing every radio in both ears, so captions can't show which radio a call came from. Run setup again to fix this.");
    }

    private CaptionPipeline CreatePipeline(Briefing? briefing, StereoLayout layout)
    {
        var own = settings.OwnCallsign.Length > 0 ? settings.OwnCallsign : briefing?.Flight;
        var words = new RecordedSession(layout, [.. settings.Callsigns, .. briefing?.Flights ?? [], .. own is null ? Array.Empty<string>() : [own]], own, settings.UrgentWords);
        recorder?.SetSession(words);
        var recognizer = new ParakeetRecognizer(models.Parakeet, words.Callsigns, settings.Threads, settings.FixCallsigns);
        return new CaptionPipeline(recognizer, new WordMarker(words.OwnCallsign, words.UrgentWords), settings.ShowPartial,
            caption =>
            {
                recorder?.Add(caption);
                CaptionChanged?.Invoke(caption);
            },
            id =>
            {
                recorder?.AddRemoved(id);
                CaptionRemoved?.Invoke(id);
            });
    }

    /// <summary>Ends this round when the client closes or a new briefing is printed, so the next one picks up the change.</summary>
    private async Task WatchAsync(int processId, DateTime? briefingTime, CancellationTokenSource stop)
    {
        try
        {
            while (IsRunning(processId) && BriefingTime() == briefingTime) await Task.Delay(LookEvery, stop.Token);
        }
        catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException) { return; }
        Cancel(stop);
    }

    private DateTime? BriefingTime() =>
        settings.BriefingInUse && Bms is { } bms && File.Exists(bms.BriefingFile) ? File.GetLastWriteTimeUtc(bms.BriefingFile) : null;

    /// <summary>Some programs, such as those run as administrator, don't let others watch for them closing. They can still be looked up.</summary>
    private static bool IsRunning(int processId)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            return true;
        }
        catch (ArgumentException) { return false; }
    }

    /// <summary>
    /// Discord and browsers run as many processes with one name, and sound can come from any of them. The first to
    /// start is the one that started the rest, and capturing it includes them.
    /// </summary>
    public static int? FindProcess(string name)
    {
        if (name.Length == 0) return null; // Otherwise this would match every program.
        var found = Process.GetProcessesByName(name);
        try
        {
            return found.Length == 0 ? null : found.MinBy(p => StartTime(p.Id) ?? DateTime.MaxValue)!.Id;
        }
        finally
        {
            foreach (var process in found) process.Dispose();
        }
    }

    private void Report(SessionState state, string message, string? warning = null) =>
        StatusChanged?.Invoke(new SessionStatus(state, message, warning));

    private static void Cancel(CancellationTokenSource source)
    {
        try { source.Cancel(); }
        catch (ObjectDisposedException) { } // Already finished.
    }
}
