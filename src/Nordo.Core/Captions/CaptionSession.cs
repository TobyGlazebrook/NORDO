// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Diagnostics;
using Nordo.Core.Audio;
using Nordo.Core.Bms;
using Nordo.Core.Radio;
using Nordo.Core.Setup;
using Nordo.Core.Speech;

namespace Nordo.Core.Captions;

public enum SessionState { Stopped, Loading, WaitingForClient, Listening, Failed }

/// <param name="Warning">Something that will make captions worse, and what to do about it.</param>
public sealed record SessionStatus(SessionState State, string Message, string? Warning = null);

/// <summary>
/// Keeps captions running: waits for the voice client to start, listens to it, and waits again when it closes.
/// </summary>
public sealed class CaptionSession(Settings settings, ModelStore models, Log log)
{
    public const string StoppedMessage = "Turn them on before you fly. NordoBMS then waits for your voice client and starts by itself.";
    private static readonly TimeSpan LookEvery = TimeSpan.FromSeconds(2);

    /// <summary>All three are raised on background threads.</summary>
    public event Action<SessionStatus>? StatusChanged;
    public event Action<Caption>? CaptionChanged;
    public event Action<long>? CaptionRemoved;

    private BmsInstall? Bms => settings.BmsFolder is { } folder ? new BmsInstall(folder) : null;

    /// <summary>Runs until cancelled. Faults are reported through <see cref="StatusChanged"/> and retried.</summary>
    public async Task RunAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                Report(SessionState.WaitingForClient, $"Waiting for {settings.ProcessName} to start.");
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

    private async Task<int> WaitForClientAsync(CancellationToken ct)
    {
        while (true)
        {
            if (FindProcess(settings.ProcessName) is { } id) return id;
            await Task.Delay(LookEvery, ct);
        }
    }

    private void Listen(int processId, CancellationToken ct)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        Report(SessionState.Loading, "Loading the speech model.");
        var briefingTime = BriefingTime(); // Before reading it, so a change during the read is noticed.
        var briefing = BriefingStatus.Check(settings.BmsFolder, settings.UseBriefing, null, DateTime.Now).Briefing;

        var (adapter, layoutProblem) = CreateAdapter(processId, ct);
        using var closing = adapter;
        using var pipeline = CreatePipeline(briefing);
        _ = pipeline.Completion.ContinueWith(_ => Cancel(stop), TaskScheduler.Default);
        _ = Task.Run(() => WatchAsync(processId, briefingTime, stop), CancellationToken.None);

        Report(SessionState.Listening, $"Listening to {settings.ProcessName}.", layoutProblem);
        if (adapter is OpenFreqAdapter openFreq)
        {
            string? last = null;
            openFreq.RadiosChanged += radios =>
            {
                var problem = CockpitRadio.Problem(radios);
                if (problem == last) return;
                last = problem;
                Report(SessionState.Listening, $"Listening to {settings.ProcessName}.", problem);
            };
        }
        log.Write($"Listening to {settings.ProcessName}. Adapter: {adapter.GetType().Name}. Radio labels: {adapter.Capabilities.HasFlag(RadioCapabilities.RadioLabels)}. Briefing: {briefing is not null}.");

        adapter.Run(pipeline.Accept, stop.Token);
        if (pipeline.Completion.IsFaulted) pipeline.Completion.GetAwaiter().GetResult();
        log.Write("Stopped listening.");
    }

    /// <summary>Prefers OpenFreq's companion link, because it knows who is talking.</summary>
    private (IRadioAdapter Adapter, string? Problem) CreateAdapter(int processId, CancellationToken ct)
    {
        if (settings.VoiceClient == VoiceClient.OpenFreq
            && OpenFreqAdapter.TryConnectAsync(models.Vad, ct).GetAwaiter().GetResult() is { } companion)
            return (companion, null);

        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Listening to a voice client needs Windows.");
        var (layout, problem) = Layout(processId);
        return (new GenericAdapter(new ProcessLoopback(processId), models.Vad, layout), problem);
    }

    private (StereoLayout Layout, string? Problem) Layout(int processId)
    {
        if (settings.VoiceClient == VoiceClient.OpenFreq)
        {
            var layout = OpenFreqSettings.ReadLayout(ProgramFolder(processId));
            return (layout, layout.Separated ? null
                : "Captions can't show which radio a call came from. In OpenFreq's settings, move Radio 1 Pan fully left and Radio 2 Pan fully right. Then turn captions off and on here.");
        }
        if (Bms is not { } bms) return (StereoLayout.Mixed, null);

        DateTime? started = null;
        try
        {
            using var process = Process.GetProcessById(processId);
            started = process.StartTime.ToUniversalTime();
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
        return ChooseLayout(IvcSettings.ReadLayout(bms.IvcSettingsFile), File.GetLastWriteTimeUtc(bms.IvcSettingsFile), started);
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

    private CaptionPipeline CreatePipeline(Briefing? briefing)
    {
        var callsigns = settings.Callsigns.Concat(briefing?.Callsigns ?? []);
        var own = settings.OwnCallsign.Length > 0 ? settings.OwnCallsign : briefing?.Flight;
        var recognizer = new ParakeetRecognizer(models.Parakeet, callsigns, settings.Threads);
        return new CaptionPipeline(recognizer, new WordMarker(own, settings.UrgentWords), settings.ShowPartial,
            caption => CaptionChanged?.Invoke(caption), id => CaptionRemoved?.Invoke(id));
    }

    /// <summary>Ends this round when the client closes or a new briefing is printed, so the next one picks up the change.</summary>
    private async Task WatchAsync(int processId, DateTime? briefingTime, CancellationTokenSource stop)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            while (!process.HasExited && BriefingTime() == briefingTime) await Task.Delay(LookEvery, stop.Token);
        }
        catch (OperationCanceledException) { return; }
        catch (ObjectDisposedException) { return; }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
        Cancel(stop);
    }

    private DateTime? BriefingTime() =>
        settings.UseBriefing && Bms is { } bms && File.Exists(bms.BriefingFile) ? File.GetLastWriteTimeUtc(bms.BriefingFile) : null;

    public static int? FindProcess(string name)
    {
        var found = Process.GetProcessesByName(name);
        try
        {
            return found.Length == 0 ? null : found[0].Id;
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
