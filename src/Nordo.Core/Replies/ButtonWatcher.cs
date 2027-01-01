// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Nordo.Core.Replies;

/// <param name="Id">Stays the same between restarts.</param>
/// <param name="Name">For showing, such as "F13" or "Throttle, button 12".</param>
public sealed record Button(string Id, string Name);

public interface IButtonSource : IDisposable
{
    /// <returns>The buttons held down now.</returns>
    /// <param name="wanted">Look only at these, or at every button if null.</param>
    IReadOnlyCollection<Button> Held(IReadOnlySet<string>? wanted);

    /// <summary>Looks for controllers plugged in since the last time. It can be slow, so don't call it during a flight.</summary>
    void FindControllers();
}

/// <summary>Notices button presses, even while the game has focus.</summary>
public sealed class ButtonWatcher : IDisposable
{
    private static readonly TimeSpan LookEvery = TimeSpan.FromMilliseconds(15);

    private readonly IButtonSource _source;
    private readonly Action<string> _onFault;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _running;
    private volatile IReadOnlySet<string> _bound = new HashSet<string>();
    private volatile TaskCompletionSource<Button>? _capture;

    /// <param name="onFault">Given a message that's safe to log.</param>
    public ButtonWatcher(IButtonSource source, Action<string> onFault)
    {
        _source = source;
        _onFault = onFault;
        _running = Task.Factory.StartNew(Watch, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    /// <summary>Raised on a background thread with the button's ID.</summary>
    public event Action<string>? Pressed;

    /// <summary>Only these are looked at, so NordoBMS never sees what else is typed.</summary>
    public void SetBound(IEnumerable<string> ids) => _bound = ids.ToHashSet();

    /// <returns>The next button pressed, or null if none was in time. That press does nothing else.</returns>
    public async Task<Button?> CaptureAsync(TimeSpan within, CancellationToken ct)
    {
        var capture = new TaskCompletionSource<Button>(TaskCreationOptions.RunContinuationsAsynchronously);
        _capture = capture;
        try { return await capture.Task.WaitAsync(within, ct); }
        catch (Exception e) when (e is TimeoutException or OperationCanceledException) { return null; }
        finally { Interlocked.CompareExchange(ref _capture, null, capture); }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _running.Wait(TimeSpan.FromSeconds(1));
        _source.Dispose();
    }

    private void Watch()
    {
        // HOTAS switches can be held down all the time, so what counts is a button going from up to down.
        HashSet<string>? before = null;
        TaskCompletionSource<Button>? capturing = null;
        IReadOnlySet<string>? bound = null;
        string? lastFault = null;
        while (!_stop.Token.WaitHandle.WaitOne(LookEvery))
        {
            try
            {
                // Looking at different buttons, so those already down aren't new presses.
                if (_capture != capturing || _bound != bound)
                {
                    if (_capture is not null && _capture != capturing) _source.FindControllers();
                    (capturing, bound, before) = (_capture, _bound, null);
                }
                if (capturing is null && bound.Count == 0) continue;

                var held = _source.Held(capturing is null ? bound : null);
                if (before is not null)
                {
                    foreach (var button in held.Where(b => !before.Contains(b.Id)))
                    {
                        if (capturing is null) Pressed?.Invoke(button.Id);
                        else
                        {
                            capturing.TrySetResult(button);
                            break;
                        }
                    }
                }
                before = held.Select(b => b.Id).ToHashSet();
            }
            catch (Exception e)
            {
                if (e.Message != lastFault) _onFault($"Buttons can't be read: {e.GetType().Name}: {e.Message}");
                lastFault = e.Message;
                before = null;
            }
        }
    }
}
