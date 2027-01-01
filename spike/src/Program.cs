// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Diagnostics;
using Nordo.Spike;

const string usage = """
    NordoBMS spike: turns Falcon BMS radio audio into captions.

      nordo-spike live [--process "IVC Client"] [--engine NAME] [--record]
          Caption what the voice client plays, until you press Ctrl+C.

      nordo-spike file AUDIO.wav [--engine NAME] [--expect WORDS.txt]
          Caption a recording. With --expect, score callsigns and digits.

    Options:
      --engine     parakeet (default), parakeet-biased, whisper, zipformer, or all to compare them
      --process    process to listen to; use the OpenFreq client's process name for OpenFreq
      --leak       remove this much leak between the ears, in dB, as IVC separates the radios only partly
      --record     save the audio to recordings/ (get everyone's agreement first)
      --expect     text file of what was really said, in order
      --threads    CPU threads for recognition (default 2)
      --models     models folder (default ./models)
      --callsigns  callsign list for scoring and parakeet-biased (default ./callsigns.txt)
      --briefing   printed BMS briefing.txt to take callsigns from, instead of callsigns.txt;
                   add --callsigns as well to include people outside the package
      --bias       how hard parakeet-biased leans towards that list (default 1.5; 3 or more invents callsigns)
    """;

try
{
    var options = Options.Parse(args);
    if (options is null)
    {
        Console.WriteLine(usage);
        return 0;
    }

    if (options.Briefing is not null)
    {
        // Show which briefing this is, because forgetting to press Print leaves the last mission's file behind.
        var briefing = Briefing.Load(options.Briefing);
        Console.WriteLine($"Briefing for {briefing.Flight ?? "an unknown flight"}, printed {briefing.Printed}: {string.Join(", ", briefing.Callsigns)}");
    }

    using var stop = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
    return options.Command == "live"
        ? await RunLive(options, stop.Token)
        : await RunFile(options, stop.Token);
}
catch (OperationCanceledException)
{
    return 1;
}
catch (Exception e) when (e is ArgumentException or InvalidOperationException or IOException or InvalidDataException
                              or HttpRequestException or TimeoutException or PlatformNotSupportedException)
{
    Console.Error.WriteLine($"Error: {e.Message}");
    return 1;
}

static async Task<int> RunLive(Options options, CancellationToken ct)
{
    if (!OperatingSystem.IsWindows())
        throw new PlatformNotSupportedException("Live capture needs Windows. Use the file command here.");

    // Find the voice client first, so a missing one is reported before a long download.
    var processId = FindProcess(options.Process);
    var (models, engines) = await Load(options, ct);
    using var captioner = new Captioner(engines, live: true);
    using var splitter = new RadioSplitter(models.Vad, captioner.Add, options.Leak);
    using var loopback = new ProcessLoopback(processId);

    WavWriter? recording = null;
    if (options.Record)
    {
        Directory.CreateDirectory("recordings");
        var path = Path.Combine("recordings", $"{DateTime.Now:yyyyMMdd-HHmmss}.wav");
        recording = new WavWriter(path);
        Console.WriteLine($"Recording to {path}. Make sure everyone on the radio has agreed.");
    }

    var peak = 0;
    using (recording)
    {
        Console.WriteLine($"Listening to {options.Process} (process {processId}). Press Ctrl+C to stop.");
        // Process on another thread, so nothing delays the capture loop and drops audio.
        var blocks = System.Threading.Channels.Channel.CreateUnbounded<short[]>();
        var processing = Task.Run(async () =>
        {
            await foreach (var samples in blocks.Reader.ReadAllAsync())
            {
                foreach (var s in samples) peak = Math.Max(peak, Math.Abs((int)s));
                recording?.Write(samples);
                splitter.Accept(samples);
            }
        });
        // Stop at once if a background task fails, rather than listening on with no captions.
        using var running = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _ = Task.WhenAny(processing, captioner.Completion).ContinueWith(_ =>
        {
            try { running.Cancel(); }
            catch (ObjectDisposedException) { } // Already stopped normally.
        }, TaskScheduler.Default);
        try
        {
            loopback.Run(samples => blocks.Writer.TryWrite(samples), running.Token);
        }
        finally
        {
            blocks.Writer.TryComplete();
            await processing;
        }
    }

    splitter.Flush();
    await captioner.FinishAsync();
    if (peak == 0)
        Console.WriteLine("\nNo sound was captured at all. Check that this process is the one playing the radio.");
    Summarise(captioner);
    return 0;
}

static async Task<int> RunFile(Options options, CancellationToken ct)
{
    var audio = WavReader.ReadStereo48k(options.File!);
    var expected = options.Expect is null ? null : await File.ReadAllTextAsync(options.Expect, ct);
    var callsigns = options.Expect is null ? [] : options.LoadCallsigns();

    var (models, engines) = await Load(options, ct);
    using var captioner = new Captioner(engines, live: false);
    using var splitter = new RadioSplitter(models.Vad, captioner.Add, options.Leak);
    splitter.Accept(audio);
    splitter.Flush();
    await captioner.FinishAsync();
    Summarise(captioner);

    if (expected is not null)
    {
        Console.WriteLine("\nCallsigns and digits:");
        foreach (var s in captioner.Results)
        {
            var score = Score.Compare(expected, captioner.Transcript(s), callsigns);
            Console.WriteLine($"  {s.Engine.Name,-15} {score.All}. Callsigns {score.Callsigns}, {score.ExtraCallsigns} not said. Digits {score.Digits}, {score.ExtraDigits} not said");
        }
    }
    return 0;
}

static async Task<(Models, List<IEngine>)> Load(Options options, CancellationToken ct)
{
    var names = options.Engine == "all" ? Engines.Names : [options.Engine];
    var models = new Models(options.Models);
    await models.EnsureAsync(names, ct);
    Console.WriteLine($"Loading {string.Join(", ", names)}...");
    var engines = names.Select(n => Engines.Create(n, models, options)).ToList();
    // The first run of a model is slow, so get it out of the way before timing anything.
    foreach (var engine in engines) engine.Transcribe(new float[16_000]);
    return (models, engines);
}

static int FindProcess(string name)
{
    if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
    var found = Process.GetProcessesByName(name);
    if (found.Length == 0)
        throw new InvalidOperationException($"'{name}' is not running. Start the voice client first, or use --process.");
    var id = found[0].Id;
    foreach (var p in found) p.Dispose();
    return id;
}

static void Summarise(Captioner captioner)
{
    if (captioner.Calls.Count == 0)
    {
        Console.WriteLine("\nNo speech was found.");
        return;
    }

    Console.WriteLine("\nCalls per radio:");
    foreach (var group in captioner.Calls.GroupBy(c => c.Radio).OrderBy(g => g.Key))
        Console.WriteLine($"  {group.Key,-10} {group.Count()} calls, ears typically differ by {Math.Min(Median(group.Select(c => c.Separation)), 99):F1} dB");

    Console.WriteLine("\nSpeed:");
    foreach (var s in captioner.Results)
    {
        var line = $"  {s.Engine.Name,-15} median {Median(s.DecodeMs):F0} ms per call, {s.DecodeMs.Sum() / 1000 / s.AudioSeconds:F2}x real time";
        if (s.DelayMs.Count > 0) line += $", median {Median(s.DelayMs):F0} ms from end of speech to caption";
        var failed = s.Text.Count(t => t.Length == 0);
        if (failed > 0) line += $", {failed} of {s.Text.Count} calls not understood";
        Console.WriteLine(line);
    }
}

static double Median(IEnumerable<double> values)
{
    var sorted = values.Order().ToList();
    return sorted[sorted.Count / 2];
}
