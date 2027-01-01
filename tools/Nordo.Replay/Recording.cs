// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Text.Json;
using System.Text.RegularExpressions;
using Nordo.Core.Audio;
using Nordo.Core.Captions;
using Nordo.Core.Radio;
using Nordo.Core.Recording;
using Nordo.Core.Speech;

namespace Nordo.Replay;

/// <param name="Radio">In capitals, as in words.txt.</param>
internal sealed record Line(double At, string Radio, string Text);

/// <summary>A folder saved by NordoBMS's test recorder.</summary>
internal sealed class Recording
{
    private readonly string _folder;

    public Recording(string folder)
    {
        _folder = folder;
        // The last line can be cut short if the app was closed suddenly.
        Events = File.ReadLines(Path.Combine(folder, TestRecorder.EventsFile)).Select(Parse).OfType<RecordedEvent>().ToList();
    }

    public IReadOnlyList<RecordedEvent> Events { get; }

    public HashSet<string> Callsigns => Events.Where(e => e.Session is not null)
        .SelectMany(e => e.Session!.Callsigns.Append(e.Session.OwnCallsign ?? ""))
        .SelectMany(c => Regex.Matches(c.ToLowerInvariant(), "[a-z]+").Select(m => m.Value)).ToHashSet(); // Scored a word at a time.

    /// <summary>The same captions with near misses put right, as the setting would.</summary>
    public List<Line> Fix(List<Line> lines)
    {
        var corrector = new CallsignCorrector(Events.Where(e => e.Session is not null).SelectMany(e => e.Session!.Callsigns).Distinct(StringComparer.OrdinalIgnoreCase));
        return lines.Select(l => l with { Text = corrector.Correct(l.Text) }).ToList();
    }

    /// <summary>What the pilot saw, in the order the calls started.</summary>
    public List<Line> Shown()
    {
        var started = Events.Where(e => e.Kind == "started").GroupBy(e => e.Call).ToDictionary(g => g.Key!.Value, g => g.First().At);
        return Events.Where(e => e is { Kind: "caption", State: CaptionState.Final })
            .Select(e => new Line(started.GetValueOrDefault(e.Call!.Value, e.At), Name(e.Radio!.Value), e.Text ?? "")).OrderBy(l => l.At).ToList();
    }

    /// <summary>Whether the pilot says words.txt is right.</summary>
    public bool Checked => File.Exists(Words) && !File.ReadLines(Words).Any(l => l.StartsWith(TestRecorder.NotChecked, StringComparison.Ordinal));

    private string Words => Path.Combine(_folder, TestRecorder.WordsFile);

    /// <summary>What was really said. If the app was closed suddenly there's no words.txt, so this makes one to correct.</summary>
    public List<Line> Said()
    {
        var path = Words;
        if (!File.Exists(path)) File.WriteAllText(path, TestRecorder.Words(Events));
        return File.ReadLines(path).Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith('#')).Select((l, i) =>
        {
            var colon = l.IndexOf(':');
            return new Line(i, colon < 0 ? "UNKNOWN" : l[..colon].Trim().ToUpperInvariant(), l[(colon + 1)..].Trim());
        }).ToList();
    }

    /// <summary>Captions the sound again with the app as it is now.</summary>
    public List<Line> Replay(string vadModel, Func<RecordedSession, IRecognizer> recognizer)
    {
        var lines = new List<Line>();
        RecordedSession? session = null;
        var sounds = Events.Where(e => e is { Kind: "sound", File: not null, Position: not null }).ToLookup(e => e.File!);
        var done = new HashSet<string>();
        foreach (var entry in Events)
        {
            session = entry.Session ?? session;
            if (entry is not { Kind: "sound", File: { } file } || session is null || !done.Add(file)) continue;
            lines.AddRange(Replay(file, [.. sounds[file]], session, vadModel, recognizer(session)));
        }
        return lines.OrderBy(l => l.At).ToList();
    }

    private List<Line> Replay(string file, List<RecordedEvent> sounds, RecordedSession session, string vadModel, IRecognizer recognizer)
    {
        var samples = WavReader.ReadStereo48k(Path.Combine(_folder, file));
        var starts = new System.Collections.Concurrent.ConcurrentDictionary<long, double>();
        var captions = new System.Collections.Concurrent.ConcurrentQueue<Caption>();
        // OpenFreq's sound has one person in each file, whose radio is known from the recording.
        var radio = session.Layout.Separated ? null : Events.FirstOrDefault(e => e.Kind == "sound" && e.File == file)?.Speaker?.Split(" on ")[^1].ToUpperInvariant();
        var position = 0.0;
        Task completion;
        using (var pipeline = new CaptionPipeline(recognizer, new WordMarker(session.OwnCallsign, session.UrgentWords), false, captions.Enqueue, _ => { }))
        using (var tracker = new CallTracker(vadModel, session.Layout, e =>
               {
                   var sound = sounds.LastOrDefault(s => s.Position <= position) ?? sounds[0];
                   if (e is CallStarted) starts[e.CallId] = sound.At + position - sound.Position!.Value;
                   pipeline.Accept(e);
               }))
        {
            completion = pipeline.Completion;
            const int block = 960;
            for (var at = 0; at < samples.Length; at += block)
            {
                position = at / 96_000.0;
                tracker.Accept(samples[at..Math.Min(at + block, samples.Length)]);
            }
            tracker.Flush();
        }
        completion.GetAwaiter().GetResult(); // Or a fault would look like missing captions.
        return captions.Where(c => c.State == CaptionState.Final)
            .Select(c => new Line(starts[c.Id], radio is "UHF" or "VHF" or "GUARD" ? radio : Name(c.Radio), c.Text)).ToList();
    }

    private static string Name(RadioName radio) => radio.ToString().ToUpperInvariant();

    private static RecordedEvent? Parse(string line)
    {
        try { return JsonSerializer.Deserialize<RecordedEvent>(line, TestRecorder.Json); }
        catch (JsonException) { return null; }
    }
}
