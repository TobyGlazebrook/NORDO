// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Diagnostics;
using System.Threading.Channels;

namespace Nordo.Spike;

/// <summary>Transcribes calls on a background thread, so slow recognition never holds up audio capture.</summary>
internal sealed class Captioner : IDisposable
{
    private readonly Channel<(Call Call, long ReceivedAt)> _queue =
        System.Threading.Channels.Channel.CreateUnbounded<(Call, long)>();
    private readonly List<Stats> _stats;
    private readonly bool _live;
    private readonly Task _worker;

    public Captioner(IReadOnlyList<IEngine> engines, bool live)
    {
        _stats = engines.Select(e => new Stats(e)).ToList();
        _live = live;
        _worker = Task.Run(WorkAsync);
    }

    public IReadOnlyList<Stats> Results => _stats;
    public List<Call> Calls { get; } = [];

    public void Add(Call call) => _queue.Writer.TryWrite((call, Stopwatch.GetTimestamp()));

    /// <summary>Ends early only if recognition fails.</summary>
    public Task Completion => _worker;

    /// <summary>What an engine heard, in the order people started speaking. Overlapping calls can finish in another order.</summary>
    public string Transcript(Stats stats) =>
        string.Join(' ', Calls.Zip(stats.Text).OrderBy(x => x.First.Start).Select(x => x.Second));

    public Task FinishAsync()
    {
        _queue.Writer.TryComplete();
        return _worker;
    }

    public void Dispose()
    {
        foreach (var s in _stats) s.Engine.Dispose();
    }

    private async Task WorkAsync()
    {
        await foreach (var (call, receivedAt) in _queue.Reader.ReadAllAsync())
        {
            Calls.Add(call);
            Console.WriteLine();
            Console.WriteLine($"{TimeSpan.FromSeconds(call.Start):mm\\:ss\\.f}  [{Label(call.Radio)}]  " +
                              $"{call.Seconds:F1} s, ears differ by {Math.Min(call.Separation, 99):F1} dB");

            foreach (var s in _stats)
            {
                var clock = Stopwatch.StartNew();
                var text = s.Engine.Transcribe(call.Audio);
                var decodeMs = clock.Elapsed.TotalMilliseconds;

                s.Text.Add(text);
                s.DecodeMs.Add(decodeMs);
                s.AudioSeconds += call.Seconds;

                var delay = "";
                // With several engines, later ones wait their turn, so only one alone gives a true delay.
                if (_live && _stats.Count == 1)
                {
                    var total = call.WaitedMs + Stopwatch.GetElapsedTime(receivedAt).TotalMilliseconds;
                    s.DelayMs.Add(total);
                    delay = $", on screen {total:F0} ms after speech ended";
                }
                Console.WriteLine($"  {s.Engine.Name,-15} {(text.Length > 0 ? text : "(call not understood)")}");
                Console.WriteLine($"  {"",-15} decoded in {decodeMs:F0} ms{delay}");
            }
        }
    }

    private static string Label(Radio radio) => radio switch
    {
        Radio.Uhf => "UHF",
        Radio.Vhf => "VHF",
        _ => "CENTRE",
    };

    internal sealed class Stats(IEngine engine)
    {
        public IEngine Engine { get; } = engine;
        public List<string> Text { get; } = [];
        public List<double> DecodeMs { get; } = [];
        public List<double> DelayMs { get; } = [];
        public double AudioSeconds { get; set; }
    }
}
