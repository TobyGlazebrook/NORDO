// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nordo.Core.Radio;
using Nordo.Core.Speech;

namespace Nordo.Core.Captions;

/// <summary>
/// Turns radio events into captions on a background thread. Finished calls come first. Unfinished text is only
/// refreshed when there is time, so a slow PC falls back to captions at the end of each call.
/// </summary>
public sealed class CaptionPipeline : IDisposable
{
    private readonly IRecognizer _recognizer;
    private readonly WordMarker _marker;
    private readonly bool _showPartial;
    private readonly Action<Caption> _onCaption;
    private readonly Action<long> _onRemoved;

    private readonly object _gate = new();
    private readonly Dictionary<long, CallStarted> _live = [];
    private readonly Dictionary<long, Caption> _shown = []; // The latest for each live call.
    private readonly Queue<CallEnded> _ended = [];
    private readonly Dictionary<long, CallProgress> _progress = [];
    private readonly Task _worker;
    private bool _finishing;

    /// <param name="onCaption">Called for every change, from more than one thread. The same id replaces the earlier caption.</param>
    /// <param name="onRemoved">Called with the id of a caption that turned out not to be a call.</param>
    public CaptionPipeline(IRecognizer recognizer, WordMarker marker, bool showPartial, Action<Caption> onCaption, Action<long> onRemoved)
    {
        _recognizer = recognizer;
        _marker = marker;
        _showPartial = showPartial;
        _onCaption = onCaption;
        _onRemoved = onRemoved;
        _worker = Task.Factory.StartNew(Work, TaskCreationOptions.LongRunning);
    }

    /// <summary>Ends early only if recognition fails.</summary>
    public Task Completion => _worker;

    public void Accept(RadioEvent radioEvent)
    {
        lock (_gate)
        {
            switch (radioEvent)
            {
                case CallStarted started:
                    _live[started.CallId] = started;
                    Show(new Caption(started.CallId, started.Radio, CaptionState.Receiving, [], started.Speaker, started.RadioLabel) { SteppedOn = started.SteppedOn });
                    break;
                case CallIdentified identified when _live.TryGetValue(identified.CallId, out var unnamed):
                    _live[identified.CallId] = unnamed with { Radio = identified.Radio, Speaker = identified.Speaker, RadioLabel = identified.RadioLabel };
                    Show(_shown[identified.CallId] with { Radio = identified.Radio, Speaker = identified.Speaker, RadioLabel = identified.RadioLabel });
                    break;
                case CallSteppedOn stepped when _live.TryGetValue(stepped.CallId, out var covered):
                    _live[stepped.CallId] = covered with { SteppedOn = true };
                    Show(_shown[stepped.CallId] with { SteppedOn = true });
                    break;
                case CallProgress progress when _showPartial && _live.ContainsKey(progress.CallId):
                    _progress[progress.CallId] = progress; // Only the newest matters.
                    break;
                case CallEnded ended:
                    _live.Remove(ended.CallId);
                    _shown.Remove(ended.CallId);
                    _progress.Remove(ended.CallId);
                    _ended.Enqueue(ended);
                    break;
                case CallCancelled cancelled:
                    _live.Remove(cancelled.CallId);
                    _shown.Remove(cancelled.CallId);
                    _progress.Remove(cancelled.CallId);
                    _onRemoved(cancelled.CallId);
                    break;
            }
            Monitor.Pulse(_gate);
        }
    }

    private void Show(Caption caption)
    {
        _shown[caption.Id] = caption;
        _onCaption(caption);
    }

    /// <summary>Finishes the calls already received, then stops.</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            _finishing = true;
            Monitor.Pulse(_gate);
        }
        try { _worker.Wait(); }
        catch (AggregateException) { } // Already reported through Completion.
        _recognizer.Dispose();
    }

    private void Work()
    {
        while (true)
        {
            CallEnded? ended = null;
            CallProgress? progress = null;
            lock (_gate)
            {
                while (_ended.Count == 0 && _progress.Count == 0 && !_finishing) Monitor.Wait(_gate);
                if (_ended.Count > 0)
                {
                    ended = _ended.Dequeue();
                }
                else if (_finishing)
                {
                    return;
                }
                else
                {
                    progress = _progress.Values.MinBy(p => p.CallId)!;
                    _progress.Remove(progress.CallId);
                }
            }

            if (ended is not null)
            {
                var words = _marker.Mark(_recognizer.Transcribe(ended.Audio, final: true));
                _onCaption(new Caption(ended.CallId, ended.Radio, words.Count > 0 ? CaptionState.Final : CaptionState.NotUnderstood, words, ended.Speaker, ended.RadioLabel) { SteppedOn = ended.SteppedOn });
            }
            else if (progress is not null)
            {
                var words = _marker.Mark(_recognizer.Transcribe(progress.Audio, final: false));
                lock (_gate)
                {
                    // The call may have ended or been cancelled meanwhile.
                    if (words.Count > 0 && _live.TryGetValue(progress.CallId, out var started))
                        Show(new Caption(progress.CallId, started.Radio, CaptionState.Partial, words, started.Speaker, started.RadioLabel) { SteppedOn = started.SteppedOn });
                }
            }
        }
    }
}
