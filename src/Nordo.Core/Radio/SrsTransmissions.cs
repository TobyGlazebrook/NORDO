// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Nordo.Core.Radio;

/// <summary>
/// Remembers who SimpleRadio was receiving and when, to say who a call came from. SRS plays everyone together, so
/// when two people talked for much of the same call, neither is named.
/// </summary>
internal sealed class SrsTransmissions
{
    private const long KeepMs = 60_000;
    // The sound of a call can carry someone else's first or last moment. More than this share, and it's both of them.
    private const double Mixed = 0.25;

    private readonly Lock _gate = new();
    // A few of SRS's reports. After this, it has closed or the pilot has left the aircraft.
    private const long CurrentMs = 1000;

    private readonly Queue<(long At, IReadOnlyList<SrsTransmission> Heard)> _moments = [];

    private (long At, SrsReport Report)? _latest;

    public void Report(long at, SrsReport report)
    {
        lock (_gate) _latest = (at, report);
        Add(at, report.Heard);
    }

    /// <summary>What SRS says now. Null if it isn't saying anything.</summary>
    public SrsReport? Now()
    {
        lock (_gate) return _latest is var (at, report) && Environment.TickCount64 - at <= CurrentMs ? report : null;
    }

    /// <param name="at">In milliseconds, never going backwards.</param>
    public void Add(long at, IReadOnlyList<SrsTransmission> heard)
    {
        lock (_gate)
        {
            _moments.Enqueue((at, heard));
            while (_moments.Peek().At < at - KeepMs) _moments.Dequeue();
        }
    }

    /// <returns>Who was last heard between these times. Null if nobody was, or there was more than one.</returns>
    public SrsTransmission? Latest(long from, long to)
    {
        lock (_gate)
        {
            var last = _moments.LastOrDefault(m => m.At >= from && m.At <= to && m.Heard.Count > 0).Heard;
            return last is null ? null : Main([last]);
        }
    }

    public bool Anyone(long from, long to)
    {
        lock (_gate) return _moments.Any(m => m.At >= from && m.At <= to && m.Heard.Count > 0);
    }

    /// <returns>Who the sound between these times came from, as far as that's clear. Null if it isn't.</returns>
    public SrsTransmission? During(long from, long to)
    {
        lock (_gate) return Main(_moments.Where(m => m.At >= from && m.At <= to).Select(m => m.Heard).ToList());
    }

    private static SrsTransmission? Main(IReadOnlyList<IReadOnlyList<SrsTransmission>> moments)
    {
        var all = moments.SelectMany(m => m).ToList();
        // Two people on one radio still leave the radio certain.
        if (Clear(all.GroupBy(t => t.Label)) is not { } radio) return null;
        return Clear(all.GroupBy(t => (t.Label, t.Speaker?.Id))) is { } one ? one : radio with { Speaker = null };
    }

    private static SrsTransmission? Clear<T>(IEnumerable<IGrouping<T, SrsTransmission>> groups)
    {
        var largest = groups.OrderByDescending(g => g.Count()).ToList();
        if (largest.Count == 0) return null;
        return largest.Skip(1).Sum(g => g.Count()) <= Mixed * largest.Sum(g => g.Count()) ? largest[0].Last() : null;
    }
}
