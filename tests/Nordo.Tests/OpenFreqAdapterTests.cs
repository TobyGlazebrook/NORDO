// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.Concurrent;
using Nordo.Core.Audio;
using Nordo.Core.Captions;
using Nordo.Core.Radio;
using Nordo.Core.Replies;
using Nordo.Core.Recording;
using Nordo.Core.Speech;
using Nordo.Replay;
using Xunit;

namespace Nordo.Tests;

public class OpenFreqAdapterTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Is_not_used_when_OpenFreq_has_no_companion_link() =>
        Assert.Null(await OpenFreqAdapter.TryConnectAsync("unused", Ct, "Nordo.Test.missing"));

    [Fact]
    public async Task Sends_a_reply_and_says_whether_it_went()
    {
        await using var openFreq = new FakeOpenFreq();
        using var adapter = await ConnectAsync(openFreq);
        var running = Task.Run(() => adapter.Run(_ => { }, Ct), Ct);

        var sending = adapter.SendAsync(RadioName.Vhf, new short[480], Ct);
        var (type, header, samples) = await openFreq.ReadAsync();
        Assert.Equal(('R', "Radio2", 480), (type, header!.Value.GetProperty("radio").GetString(), samples));
        Assert.False(sending.IsCompleted);
        await openFreq.DoneAsync(header.Value.GetProperty("id").GetInt32(), true);
        Assert.True(await sending);

        // Cancelling asks OpenFreq to let go of the radio, then waits until it has.
        using var cancel = new CancellationTokenSource();
        sending = adapter.SendAsync(RadioName.Uhf, new short[480], cancel.Token);
        header = (await openFreq.ReadAsync()).Header;
        await cancel.CancelAsync();
        Assert.Equal('X', (await openFreq.ReadAsync()).Type);
        await openFreq.DoneAsync(header!.Value.GetProperty("id").GetInt32(), false);
        Assert.False(await sending);

        // OpenFreq closing must not leave a reply waiting for ever.
        sending = adapter.SendAsync(RadioName.Uhf, new short[480], Ct);
        await openFreq.ReadAsync();
        await openFreq.DisposeAsync();
        Assert.False(await sending);
        await running;
    }

    [Fact]
    public async Task Talks_while_the_pilot_transmits()
    {
        await using var openFreq = new FakeOpenFreq();
        using var adapter = await ConnectAsync(openFreq);
        _ = Task.Run(() => adapter.Run(_ => { }, Ct), Ct);
        async Task Until(Func<bool> ready)
        {
            for (var i = 0; i < 1000 && !ready(); i++) await Task.Delay(5, Ct);
            Assert.True(ready());
        }
        await openFreq.StatusAsync();
        Assert.Null(adapter.Held); // An older link never says when the pilot transmits.
        await openFreq.TransmittingAsync();
        await Until(() => adapter.Held is not null);
        var started = false;
        Assert.False(await adapter.Held!.SayAsync(new short[480], () => started = true, Ct));
        Assert.False(started);

        await openFreq.TransmittingAsync(133000);
        await Until(() => adapter.Transmitting == new Transmission(RadioName.Vhf));
        var saying = adapter.Held.SayAsync(new short[480], () => started = true, Ct);
        var (type, header, samples) = await openFreq.ReadAsync();
        Assert.Equal(('R', true, 480), (type, header!.Value.GetProperty("whileTransmitting").GetBoolean(), samples));
        await openFreq.DoneAsync(header.Value.GetProperty("id").GetInt32(), true);
        Assert.True(await saying);
        Assert.True(started);

        // In GCI mode there's only a frequency.
        await openFreq.TransmittingAsync(339750);
        await Until(() => adapter.Transmitting?.Label is not null);
        Assert.Equal(RadioBand.Text(339.75), adapter.Transmitting!.Label);

        using var cancel = new CancellationTokenSource();
        saying = adapter.Held.SayAsync(new short[480], () => { }, cancel.Token);
        header = (await openFreq.ReadAsync()).Header;
        await cancel.CancelAsync();
        Assert.Equal('X', (await openFreq.ReadAsync()).Type);
        await openFreq.DoneAsync(header!.Value.GetProperty("id").GetInt32(), false);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => saying);
    }

    [Theory]
    [InlineData(20, 251000, false)] // Only the end was clipped.
    [InlineData(500, 133000, false)] // Another channel.
    [InlineData(500, 251000, true)]
    public async Task Says_when_someone_talks_over_the_pilot(int ms, int khz, bool told)
    {
        await using var openFreq = new FakeOpenFreq();
        var connecting = OpenFreqAdapter.TryConnectAsync(null, Ct, openFreq.PipeName); // Replies only, without captions.
        await openFreq.ConnectedAsync();
        using var adapter = Assert.IsType<OpenFreqAdapter>(await connecting);
        var over = new ConcurrentQueue<(Transmission On, Speaker? By)>();
        adapter.PilotSteppedOn += (on, by) => over.Enqueue((on, by));
        var running = Task.Run(() => adapter.Run(_ => { }, Ct), Ct);
        await openFreq.StatusAsync();
        await openFreq.OverlapAsync("b", "Cowboy 1", khz, ms); // The pilot wasn't transmitting yet.
        for (var i = 0; i < 2; i++)
        {
            await openFreq.TransmittingAsync(251000);
            for (var at = 0; at < ms; at += 20) await openFreq.OverlapAsync("b", "Cowboy 1", khz, 20);
            await openFreq.TransmittingAsync(251000); // Said again every second.
            // With radio effects off, the voice arrives as usual.
            for (var at = 0; at < ms; at += 20) await openFreq.VoiceAsync("b", "Cowboy 1", khz == 251000 ? "Radio1" : "Radio2", new short[960]);
            await openFreq.TransmittingAsync();
        }
        await openFreq.DisposeAsync();
        await running;
        Assert.Equal(told ? 2 : 0, over.Count); // Once for each time they transmitted.
        Assert.All(over, o => Assert.Equal((new Transmission(RadioName.Uhf), new Speaker("b", "Cowboy 1")), o));
    }

    /// <summary>The same call, with someone else on a channel for some of it.</summary>
    [Theory]
    [InlineData("Radio1", 1000, true)]
    [InlineData("Radio1", 100, false)]
    [InlineData("Radio2", 1000, false)]
    public async Task Marks_a_call_that_was_stepped_on(string other, int ms, bool marked)
    {
        Assert.SkipWhen(EndToEndTests.Folder is null, "NORDO_MODELS is not set.");
        var stereo = WavReader.ReadStereo48k(Path.Combine(AppContext.BaseDirectory, "calls.wav"));
        var call = Enumerable.Range(0, 48000 * 6).Select(i => (short)Math.Clamp(stereo[i * 2] + stereo[i * 2 + 1], short.MinValue, short.MaxValue)).ToArray();
        await using var openFreq = new FakeOpenFreq();
        using var adapter = await ConnectAsync(openFreq, EndToEndTests.Models.Value.Vad);
        long now = 0;
        adapter.Now = () => Interlocked.Read(ref now);
        var received = 0;
        adapter.VoiceHeard += (_, _, _) => Interlocked.Increment(ref received);
        var events = new ConcurrentQueue<RadioEvent>();
        var running = Task.Run(() => adapter.Run(events.Enqueue, Ct), Ct);
        var sent = 0;
        async Task Say(string peer, string radio, ReadOnlyMemory<short> audio)
        {
            await openFreq.VoiceAsync(peer, peer, radio, audio.Span);
            sent++;
            while (Volatile.Read(ref received) < sent) await Task.Delay(1, Ct);
        }
        for (var at = 0; at + 960 <= call.Length; at += 960)
        {
            await Say("a", "Radio1", call.AsMemory(at, 960));
            // Partway into the first call, and only for a while.
            if (at / 48 is var heard && heard >= 1500 && heard < 1500 + ms) await Say("b", other, new short[960]);
            Interlocked.Add(ref now, 20);
        }
        Interlocked.Add(ref now, 250);
        await openFreq.DisposeAsync();
        await running;
        Assert.Equal(marked, events.OfType<CallEnded>().Any(e => e.Speaker!.Name == "a" && e.SteppedOn));
        Assert.Equal(marked, events.Any(e => e is CallSteppedOn or CallStarted { SteppedOn: true }));
    }

    [Fact]
    public async Task Warns_when_a_cockpit_radio_is_off()
    {
        await using var openFreq = new FakeOpenFreq();
        using var adapter = await ConnectAsync(openFreq);
        var problems = new BlockingCollection<string?>();
        adapter.RadiosChanged += radios => problems.Add(CockpitRadio.Problem(radios));
        _ = Task.Run(() => adapter.Run(_ => { }, Ct), Ct);

        await openFreq.StatusAsync();
        Assert.Null(problems.Take(Ct));
        await openFreq.StatusAsync(uhfOn: false);
        Assert.Contains("UHF", problems.Take(Ct));
    }

    [Fact]
    public async Task Refuses_a_version_it_does_not_know()
    {
        await using var openFreq = new FakeOpenFreq();
        using var adapter = await ConnectAsync(openFreq);
        // Windows holds up a write until someone reads it.
        var running = Task.Run(() => adapter.Run(_ => { }, Ct), Ct);
        await openFreq.StatusAsync(version: 2);
        await Assert.ThrowsAsync<InvalidDataException>(() => running);
    }

    [Fact]
    public async Task Names_the_frequency_when_there_are_no_cockpit_radios()
    {
        Assert.SkipWhen(EndToEndTests.Folder is null, "NORDO_MODELS is not set.");
        var stereo = WavReader.ReadStereo48k(Path.Combine(AppContext.BaseDirectory, "calls.wav"));
        var call = Enumerable.Range(0, 48000 * 6).Select(i => (short)Math.Clamp(stereo[i * 2] + stereo[i * 2 + 1], short.MinValue, short.MaxValue)).ToArray();

        await using var openFreq = new FakeOpenFreq();
        using var adapter = await ConnectAsync(openFreq, EndToEndTests.Models.Value.Vad);
        var events = new ConcurrentQueue<RadioEvent>();
        var running = Task.Run(() => adapter.Run(events.Enqueue, Ct), Ct);
        // OpenFreq's two lobby channels, a VHF one and Guard.
        foreach (var khz in new[] { 339_750, 1_234, 133_000, 243_000 })
            for (var at = 0; at + 960 <= call.Length; at += 960) await openFreq.GciVoiceAsync($"{khz}", "Viper 2", khz, call.AsSpan(at, 960));
        await Task.Delay(600, Ct);
        await openFreq.DisposeAsync();
        await running;

        (RadioName, string?)[] expected = [(RadioName.Uhf, "339.750"), (RadioName.Unknown, "1.234"), (RadioName.Vhf, "133.000"), (RadioName.Guard, "243.000")];
        Assert.Equal(expected.Order(), events.OfType<CallStarted>().Select(e => (e.Radio, e.RadioLabel)).Distinct().Order());
        Assert.Equal(expected.Order(), events.OfType<CallEnded>().Select(e => (e.Radio, e.RadioLabel)).Distinct().Order());
    }

    /// <summary>Two people talking over each other on one radio, which the stereo split can never separate.</summary>
    [Fact]
    public async Task Captions_overlapping_speakers_on_one_radio_by_name()
    {
        Assert.SkipWhen(EndToEndTests.Folder is null, "NORDO_MODELS is not set.");
        var models = EndToEndTests.Models.Value;
        var stereo = WavReader.ReadStereo48k(Path.Combine(AppContext.BaseDirectory, "calls.wav"));
        // The last two calls overlap, one in each ear. The right ear's is "tally two, visual, press".
        var start = stereo.Length / 2 - 48000 * 9;
        short[] Ear(int ear) => Enumerable.Range(start, stereo.Length / 2 - start).Select(i => stereo[i * 2 + ear]).ToArray();
        var (left, right) = (Ear(0), Ear(1));

        await using var openFreq = new FakeOpenFreq();
        using var adapter = await ConnectAsync(openFreq, models.Vad);
        long now = 0;
        adapter.Now = () => Interlocked.Read(ref now);
        var (sent, received) = (0, 0);
        adapter.VoiceHeard += (_, _, _) => Interlocked.Increment(ref received);
        Task Say(string peer, string? name, ReadOnlySpan<short> audio)
        {
            sent++;
            return openFreq.VoiceAsync(peer, name, "Radio1", audio);
        }
        var captions = new ConcurrentQueue<Caption>();
        var folder = Directory.CreateTempSubdirectory("nordo-").FullName;
        using var recorder = new TestRecorder();
        recorder.SetSession(new RecordedSession(StereoLayout.Mixed, ["viper", "cowboy", "hawkeye"], "Viper1", []));
        recorder.Start(folder);
        adapter.VoiceHeard += recorder.AddAudio;
        using (var pipeline = new CaptionPipeline(new ParakeetRecognizer(models.Parakeet, ["viper", "cowboy", "hawkeye"], 2),
                   new WordMarker("Viper1", []), true, captions.Enqueue, _ => { }))
        {
            var running = Task.Run(() => adapter.Run(pipeline.Accept, Ct), Ct);
            for (var at = 0; at + 960 <= left.Length; at += 960)
            {
                // Like OpenFreq, send nothing while someone isn't transmitting.
                if (left.AsSpan(at, 960).ContainsAnyExcept((short)0)) await Say("a", "Viper 2", left.AsSpan(at, 960));
                if (right.AsSpan(at, 960).ContainsAnyExcept((short)0)) await Say("b", "Cowboy 1", right.AsSpan(at, 960));
            }
            // What OpenFreq plays over a lost packet has no name.
            await Say("a", null, left.AsSpan(left.Length - 960));
            await Say("b", null, right.AsSpan(right.Length - 960));
            while (Volatile.Read(ref received) < sent) await Task.Delay(10, Ct);
            Interlocked.Add(ref now, 1000); // Long enough for the silence after the calls to be noticed.
            while (Volatile.Read(ref received) < sent + 2) await Task.Delay(10, Ct);
            await openFreq.DisposeAsync();
            await running;
        }

        var finals = captions.Where(c => c.State == CaptionState.Final).ToList();
        Assert.All(finals, c => Assert.Equal(RadioName.Uhf, c.Radio));
        Assert.Contains(finals, c => c.SteppedOn);
        Assert.Equal(["Cowboy 1", "Viper 2"], finals.Select(c => c.Speaker!.Name).Distinct().Order());
        Assert.All(finals.Where(c => c.Text.Contains("tally", StringComparison.OrdinalIgnoreCase)), c => Assert.Equal("Cowboy 1", c.Speaker!.Name));
        Assert.Contains(finals, c => c.Text.Contains("tally", StringComparison.OrdinalIgnoreCase));

        // Each speaker is recorded separately too, so the recording gives the same captions.
        await recorder.StopAsync();
        var again = new Recording(recorder.Folder!).Replay(models.Vad, session => new ParakeetRecognizer(models.Parakeet, session.Callsigns, 2));
        Assert.Equal(finals.Select(c => c.Text).Order(), again.Select(l => l.Text).Order());
        Assert.All(again, l => Assert.Equal("UHF", l.Radio));
        Directory.Delete(folder, true);
    }

    private static async Task<OpenFreqAdapter> ConnectAsync(FakeOpenFreq openFreq, string vad = "unused")
    {
        var connecting = OpenFreqAdapter.TryConnectAsync(vad, Ct, openFreq.PipeName);
        await openFreq.ConnectedAsync();
        return Assert.IsType<OpenFreqAdapter>(await connecting);
    }
}
