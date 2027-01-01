// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nordo.Core.Radio;

namespace Nordo.Core.Replies;

/// <summary>Keeps the chosen phrase until the pilot transmits, then says it while they hold on. Choosing another replaces it.</summary>
/// <param name="keepFor">After this, it's too late for the phrase to make sense.</param>
public sealed class HeldReplies(Func<string, Speech> speech, Func<IHeldSender?> sender, Action<ReplyUpdate> onUpdate, TimeSpan? keepFor = null)
{
    private static readonly TimeSpan LookEvery = TimeSpan.FromMilliseconds(20);
    private static readonly TimeSpan RefreshEvery = TimeSpan.FromMilliseconds(500);

    private readonly TimeSpan _keepFor = keepFor ?? TimeSpan.FromSeconds(30);
    private readonly SemaphoreSlim _turn = new(1);
    private readonly Lock _lock = new();
    private readonly List<Chosen> _chosen = [];

    public bool IsArmed { get { lock (_lock) return _chosen.Count > 0; } }
    public bool IsSpeaking { get { lock (_lock) return _chosen.Any(c => c.Speaking); } }

    /// <summary>Stops what's being said, and drops what's waiting.</summary>
    public void Cancel()
    {
        List<Chosen> all;
        lock (_lock) all = [.. _chosen];
        foreach (var chosen in all) chosen.Stop.Cancel(); // Outside the lock, because each one then takes itself off the list.
    }

    /// <param name="fill">Called again while it waits, so live values are right when it's said.</param>
    /// <returns>When it has been said, was dropped or has failed. It never throws.</returns>
    public async Task ArmAsync(Func<FilledPhrase> fill)
    {
        var id = ReplyQueue.NextId();
        var phrase = fill();
        Transmission? on = null;
        void Report(ReplyState state, string? problem = null, int said = 0) =>
            onUpdate(new ReplyUpdate(id, on?.Radio ?? RadioName.Unknown, phrase.Shown, state, problem, on?.Label) { Said = said, Held = true });

        if (phrase.Missing.Count > 0)
        {
            Report(ReplyState.Failed, $"{string.Join(" and ", phrase.Missing)} isn't known.");
            return;
        }
        if (sender() is not { } connected)
        {
            Report(ReplyState.Failed, NotConnected);
            return;
        }
        if (connected.NotReady is { } problem)
        {
            Report(ReplyState.Failed, problem);
            return;
        }

        var chosen = new Chosen();
        List<Chosen> replaced;
        lock (_lock)
        {
            replaced = _chosen.Where(c => !c.Speaking).ToList();
            foreach (var other in replaced) other.Replaced = true;
            _chosen.Add(chosen);
        }
        foreach (var other in replaced) other.Stop.Cancel();
        var ct = chosen.Stop.Token;
        try
        {
            Report(ReplyState.Ready);
            // Something else may still be being said.
            await _turn.WaitAsync(ct);
            try
            {
                var ready = await Task.Run(() => speech(phrase.Spoken), CancellationToken.None).WaitAsync(ct);
                (FilledPhrase Phrase, Task<Speech> Speech)? next = null;
                var clock = System.Diagnostics.Stopwatch.StartNew();
                var refreshed = clock.Elapsed;
                while (true)
                {
                    if (clock.Elapsed >= _keepFor)
                    {
                        Report(ReplyState.Cancelled, $"You didn't transmit within {_keepFor.TotalSeconds:0} seconds.");
                        return;
                    }
                    if (sender() is not { } now)
                    {
                        Report(ReplyState.Failed, NotConnected);
                        return;
                    }
                    if (now.Transmitting is { } transmission)
                    {
                        on = transmission;
                        // A short press before the first word changes nothing.
                        if (await SayAsync(now, chosen, ready, phrase, Report, ct)) return;
                        on = null;
                        Report(ReplyState.Ready);
                    }
                    // The old speech stays until the new one is made, so transmitting never has to wait.
                    if (next is { Speech.IsCompleted: true })
                    {
                        (phrase, ready, next) = (next.Value.Phrase, await next.Value.Speech, null);
                        Report(ReplyState.Ready);
                    }
                    else if (next is null && clock.Elapsed - refreshed >= RefreshEvery)
                    {
                        refreshed = clock.Elapsed;
                        var latest = fill();
                        if (latest.Missing.Count == 0 && latest.Spoken != phrase.Spoken) next = (latest, Task.Run(() => speech(latest.Spoken), CancellationToken.None));
                    }
                    await Task.Delay(LookEvery, ct);
                }
            }
            finally { _turn.Release(); }
        }
        catch (OperationCanceledException) { Report(chosen.Replaced ? ReplyState.Replaced : ReplyState.Cancelled); }
        catch (ReplyRefusedException e) { Report(ReplyState.Failed, e.Message); }
        catch (Exception e) { Report(ReplyState.Failed, $"The reply couldn't be spoken. {e.Message}"); }
        finally { lock (_lock) _chosen.Remove(chosen); }
    }

    private const string NotConnected = "NordoBMS isn't connected to your voice client.";

    /// <returns>False if the pilot let go before the first word.</returns>
    private async Task<bool> SayAsync(IHeldSender sender, Chosen chosen, Speech ready, FilledPhrase phrase, Action<ReplyState, string?, int> report, CancellationToken ct)
    {
        lock (_lock)
        {
            ct.ThrowIfCancellationRequested();
            chosen.Speaking = true;
        }
        using var ended = new CancellationTokenSource();
        Task? following = null;
        var finished = 0;
        try
        {
            report(ReplyState.Sending, null, 0);
            bool held;
            try
            {
                held = await sender.SayAsync(ready.Audio, () => following = ready.FollowAsync(phrase, (started, done) =>
                {
                    finished = done;
                    report(ReplyState.Sending, null, started);
                }, ended.Token), ct);
            }
            finally
            {
                await ended.CancelAsync();
                if (following is not null) await following; // So nothing is reported after the end.
            }
            if (held) report(ReplyState.Sent, null, phrase.Shown.Length);
            else if (following is not null) report(ReplyState.Partial, null, finished);
            return held || following is not null;
        }
        finally { lock (_lock) chosen.Speaking = false; }
    }

    private sealed class Chosen
    {
        public CancellationTokenSource Stop { get; } = new();
        public bool Speaking { get; set; }
        public bool Replaced { get; set; }
    }
}
