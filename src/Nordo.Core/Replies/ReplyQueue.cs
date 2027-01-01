// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nordo.Core.Radio;

namespace Nordo.Core.Replies;

public enum ReplyState { Waiting, Sending, Sent, Failed, Cancelled }

/// <param name="Text">What was said, for showing on the overlay. Never log it.</param>
/// <param name="Problem">Why it failed.</param>
/// <param name="RadioLabel">What to call the radio, when the voice client has more to say than <paramref name="Radio"/>.</param>
public sealed record ReplyUpdate(long Id, RadioName Radio, string Text, ReplyState State, string? Problem = null, string? RadioLabel = null);

/// <summary>
/// Sends replies one at a time. Each radio has its own line, so a busy radio doesn't hold up the other one.
/// </summary>
public sealed class ReplyQueue(Func<string, short[]> speech, Func<IReplySender?> sender, Action<ReplyUpdate> onUpdate)
{
    // Long enough for most calls to end, and short enough that the reply still makes sense.
    private static readonly TimeSpan WaitForClear = TimeSpan.FromSeconds(6);
    private static readonly TimeSpan LookEvery = TimeSpan.FromMilliseconds(50);

    private readonly Dictionary<RadioName, SemaphoreSlim> _lines = new() { [RadioName.Uhf] = new(1), [RadioName.Vhf] = new(1), [RadioName.Guard] = new(1),
        [RadioName.Unknown] = new(1) }; // Whichever one is selected in the voice client.
    private readonly SemaphoreSlim _voice = new(1);
    private readonly Lock _lock = new();
    private CancellationTokenSource _cancel = new();
    private int _pending;
    private long _lastId;

    public bool IsBusy => Volatile.Read(ref _pending) > 0;

    /// <summary>Stops the reply being sent, and drops those waiting.</summary>
    public void Cancel()
    {
        lock (_lock)
        {
            _cancel.Cancel();
            _cancel = new CancellationTokenSource();
        }
    }

    /// <returns>When the reply has been sent, has failed or was cancelled. It never throws.</returns>
    public async Task SendAsync(RadioName radio, FilledPhrase phrase, bool urgent)
    {
        var id = Interlocked.Increment(ref _lastId);
        string? label = null;
        void Report(ReplyState state, string? problem = null)
        {
            // Once it's on its way, the pilot may choose another radio, which isn't the one it went out on.
            if (state is ReplyState.Waiting or ReplyState.Sending) label = sender()?.RadioLabel(radio) ?? label;
            onUpdate(new ReplyUpdate(id, radio, phrase.Shown, state, problem, label));
        }

        if (phrase.Missing.Count > 0)
        {
            Report(ReplyState.Failed, $"{string.Join(" and ", phrase.Missing)} isn't known, so it wasn't sent.");
            return;
        }

        CancellationToken ct;
        lock (_lock) ct = _cancel.Token;
        Interlocked.Increment(ref _pending);
        try
        {
            Report(ReplyState.Waiting);
            var rendering = Task.Run(() => speech(phrase.Spoken), CancellationToken.None);
            // An urgent phrase doesn't queue behind others waiting for a clear channel.
            if (!urgent) await _lines[radio].WaitAsync(ct);
            try
            {
                if (!urgent) await WaitUntilClearAsync(radio, ct);
                var audio = await rendering.WaitAsync(ct);
                await _voice.WaitAsync(ct);
                try
                {
                    if (sender() is not { } connected)
                    {
                        Report(ReplyState.Failed, "NordoBMS isn't connected to your voice client.");
                        return;
                    }
                    Report(ReplyState.Sending);
                    var sent = await connected.SendAsync(radio, audio, ct);
                    if (sent) Report(ReplyState.Sent);
                    else if (ct.IsCancellationRequested) Report(ReplyState.Cancelled);
                    else Report(ReplyState.Failed, "The radio is off, or you were already transmitting.");
                }
                finally { _voice.Release(); }
            }
            finally { if (!urgent) _lines[radio].Release(); }
        }
        catch (OperationCanceledException) { Report(ReplyState.Cancelled); }
        catch (ReplyRefusedException e) { Report(ReplyState.Failed, e.Message); }
        catch (Exception e) { Report(ReplyState.Failed, $"The reply couldn't be spoken. {e.Message}"); }
        finally { Interlocked.Decrement(ref _pending); }
    }

    private async Task WaitUntilClearAsync(RadioName radio, CancellationToken ct)
    {
        for (var waited = TimeSpan.Zero; waited < WaitForClear && sender()?.IsBusy(radio) == true; waited += LookEvery)
            await Task.Delay(LookEvery, ct);
    }
}
