// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.Concurrent;
using Nordo.Core.Audio;

namespace Nordo.Core.Radio;

/// <summary>
/// Captions SimpleRadio (SRS), which DCS pilots use. The words come from what its client plays, and the radio and
/// speaker from what it tells other programs on this PC.
/// </summary>
/// <param name="ownedFeed">Null if it couldn't be opened, which leaves calls without a radio or speaker.</param>
internal sealed class SrsAdapter(IAudioSource source, string vadModel, SrsTransmissions heard, IDisposable? ownedFeed) : IRadioAdapter
{
    private const int Rate = 16_000;
    // How long after someone stops talking a call ends, and how much sound from before it is kept.
    private const int EndsAfterMs = 400, LeadInMs = 500;
    // SRS reports five times a second, so its news can be this old.
    private const int ReportMs = 200;
    private const int RecentMs = 600;

    private readonly GenericAdapter _sound = new(source, vadModel, StereoLayout.Mixed);

    public SrsTransmissions Heard => heard;

    public RadioCapabilities Capabilities =>
        RadioCapabilities.Captions | (ownedFeed is null ? 0 : RadioCapabilities.RadioLabels | RadioCapabilities.SpeakerNames);

    public void Run(Action<RadioEvent> onEvent, CancellationToken ct)
    {
        var shown = new ConcurrentDictionary<long, SrsTransmission>();
        _sound.Run(radioEvent =>
        {
            var now = _sound.HeardAt;
            switch (radioEvent)
            {
                case CallStarted started:
                    if (heard.Latest(now - RecentMs, now) is not { } first) break;
                    shown[started.CallId] = first;
                    radioEvent = started with { Radio = first.Radio, Speaker = first.Speaker, RadioLabel = first.Label };
                    break;
                case CallProgress:
                    // SRS may not have said by the time the call started, or may have still been on the one before.
                    if (heard.Latest(now - RecentMs, now) is not { } latest || latest == shown.GetValueOrDefault(radioEvent.CallId)) break;
                    shown[radioEvent.CallId] = latest;
                    onEvent(new CallIdentified(radioEvent.CallId, latest.Radio, latest.Speaker, latest.Label));
                    break;
                case CallEnded ended:
                    var length = ended.Audio.Length * 1000L / Rate;
                    var from = now - EndsAfterMs - length + LeadInMs;
                    shown.TryRemove(ended.CallId, out var begun);
                    var main = heard.Anyone(from, now - ReportMs) ? heard.During(from, now - ReportMs) : begun;
                    if (main is not null) radioEvent = ended with { Radio = main.Radio, Speaker = main.Speaker, RadioLabel = main.Label };
                    break;
                case CallCancelled:
                    shown.TryRemove(radioEvent.CallId, out _);
                    break;
            }
            onEvent(radioEvent);
        }, ct);
    }

    public void Dispose()
    {
        _sound.Dispose();
        ownedFeed?.Dispose();
    }
}
