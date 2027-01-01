// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.Concurrent;
using Nordo.Core.Audio;
using Nordo.Core.Captions;
using Nordo.Core.Radio;
using Nordo.Core.Speech;
using Xunit;

namespace Nordo.Tests;

/// <summary>Runs the real models on the sample calls. Skipped unless NORDO_MODELS names a folder holding them.</summary>
public class EndToEndTests
{
    internal static readonly string? Folder = Environment.GetEnvironmentVariable("NORDO_MODELS");

    // Downloads them the first time, the same way the wizard does.
    internal static readonly Lazy<ModelStore> Models = new(() =>
    {
        var store = new ModelStore(Folder!, new HttpClient { Timeout = Timeout.InfiniteTimeSpan });
        store.EnsureAsync(new Progress<DownloadProgress>(), CancellationToken.None).GetAwaiter().GetResult();
        return store;
    });

    [Theory]
    [InlineData(null)]
    [InlineData(StereoLayout.IvcLeak)]
    public void Captions_every_sample_call_on_the_right_radio(double? leak)
    {
        Assert.SkipWhen(Folder is null, "NORDO_MODELS is not set.");
        var (captions, removed) = Caption(leak is { } db ? Leak(Sample(), db) : Sample(), new StereoLayout(true, LeakDecibels: leak));

        // Each call keeps one caption from start to finish, instead of blinking.
        Assert.Empty(removed);
        var finals = captions.Where(c => c.State == CaptionState.Final).OrderBy(c => c.Id).ToList();
        // The last two overlap, on different radios.
        Assert.Equal("UVUUVGVUV", string.Concat(finals.Select(c => c.Radio.ToString()[0])));
        // The label shown while someone is talking is right too.
        Assert.All(captions, c => Assert.Equal(finals.Single(f => f.Id == c.Id).Radio, c.Radio));
        Assert.StartsWith("Viper", finals[0].Text);
        Assert.Contains("tally two visual press", finals[^1].Text.Replace(",", ""), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Does_not_call_a_centred_call_Guard_when_it_might_not_be()
    {
        Assert.SkipWhen(Folder is null, "NORDO_MODELS is not set.");
        var (captions, _) = Caption(Sample(), new StereoLayout(true, CentredIsGuard: false));
        var finals = captions.Where(c => c.State == CaptionState.Final).OrderBy(c => c.Id);
        Assert.Equal("UVUUV?VUV", string.Concat(finals.Select(c => c.Radio == RadioName.Unknown ? '?' : c.Radio.ToString()[0])));
    }

    [Fact]
    public void Does_not_guess_the_radio_when_they_are_mixed()
    {
        Assert.SkipWhen(Folder is null, "NORDO_MODELS is not set.");
        var (captions, _) = Caption(Sample(), StereoLayout.Mixed);
        Assert.NotEmpty(captions);
        Assert.All(captions, c => Assert.Equal(RadioName.Unknown, c.Radio));
    }

    private static short[] Sample() => WavReader.ReadStereo48k(Path.Combine(AppContext.BaseDirectory, "calls.wav"));

    private static short[] Leak(short[] clean, double decibels)
    {
        var leak = Math.Pow(10, -decibels / 20);
        var mixed = new short[clean.Length];
        for (var i = 0; i < clean.Length; i += 2)
        {
            mixed[i] = (short)Math.Round(0.6 * (clean[i] + leak * clean[i + 1]));
            mixed[i + 1] = (short)Math.Round(0.6 * (clean[i + 1] + leak * clean[i]));
        }
        return mixed;
    }

    private static (List<Caption> Captions, List<long> Removed) Caption(short[] audio, StereoLayout layout)
    {
        var models = Models.Value;
        var captions = new ConcurrentQueue<Caption>();
        var removed = new ConcurrentQueue<long>();
        using (var pipeline = new CaptionPipeline(new ParakeetRecognizer(models.Parakeet, ["viper", "cowboy", "hawkeye"], 2),
                   new WordMarker("Viper1", []), true, captions.Enqueue, removed.Enqueue))
        {
            using var adapter = new GenericAdapter(new RecordedAudio(audio), models.Vad, layout);
            adapter.Run(pipeline.Accept, CancellationToken.None);
        }
        return ([.. captions], [.. removed]);
    }
}
