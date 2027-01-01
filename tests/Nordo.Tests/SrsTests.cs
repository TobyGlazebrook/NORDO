// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Nordo.App;
using Nordo.Core.Audio;
using Nordo.Core.Bms;
using Nordo.Core.Captions;
using Nordo.Core.Radio;
using Nordo.Core.Replies;
using Nordo.Core.Setup;
using Nordo.Core.Speech;
using Xunit;

namespace Nordo.Tests;

public class SrsTests
{
    private const string Viper = "6f9619ff-8b86-d011-b42d-00c04fc964ff", Cowboy = "7f9619ff-8b86-d011-b42d-00c04fc964ff";

    private static readonly SrsTransmission ViperOnUhf = new(RadioName.Uhf, "R1 251.000", new Speaker("v", "Viper 2"));
    private static readonly SrsTransmission CowboyOnUhf = ViperOnUhf with { Speaker = new Speaker("c", "Cowboy 1") };
    private static readonly SrsTransmission CowboyOnVhf = new(RadioName.Vhf, "R2 133.000", new Speaker("c", "Cowboy 1"));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Reads_who_is_talking_from_old_and_new_versions(bool older)
    {
        Assert.Empty(SrsFeed.Parse(FakeSrs.Message(older))!.Heard);
        var heard = SrsFeed.Parse(FakeSrs.Message(older, (1, false, Viper, "Viper 2"), (2, true, "8f9619ff-8b86-d011-b42d-00c04fc964ff", null), (3, false, Viper, "Viper 2"), (0, false, Cowboy, "Cowboy 1")))!.Heard;
        Assert.Equal(
            ["GUARD|R2 GUARD|", "GUARD|R3 GUARD|Viper 2", "UHF|R1 251.000|Viper 2", "UNKNOWN|INTERCOM|Cowboy 1"],
            heard.Select(t => $"{t.Radio.ToString().ToUpperInvariant()}|{t.Label}|{t.Speaker?.Name}").Order());
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[1]")]
    [InlineData("""{"RadioInfo":null}""")]
    [InlineData("""{"RadioInfo":{"radios":5}}""")]
    public void Ignores_other_messages(string message) => Assert.Null(SrsFeed.Parse(Encoding.UTF8.GetBytes(message)));

    [Fact]
    public void Survives_odd_values()
    {
        Assert.Empty(SrsFeed.Parse("""{"RadioInfo":{"radios":[null,7]},"RadioReceivingState":[null,3,{"IsReceiving":true,"ReceivedOn":99},{"IsReceiving":true,"ReceivedOn":1}]}"""u8.ToArray())?.Heard ?? []);
        Assert.Empty(SrsFeed.Parse("""{"RadioInfo":{"radios":[null,{"IsReceiving":true,"freq":"x"}]},"TransmitterNames":[]}"""u8.ToArray())!.Heard);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Reads_the_selected_radio_from_old_and_new_versions(bool older)
    {
        SrsSelected? Selected(int radio, bool transmitting = false) => SrsFeed.Parse(FakeSrs.Message(older, radio, transmitting))!.Selected;
        Assert.Equal(new SrsSelected("R1 251.000", true, false), Selected(1));
        Assert.Equal(new SrsSelected("R2 133.000", true, true), Selected(2, transmitting: true));
        Assert.Equal(new SrsSelected("INTERCOM", true, false), Selected(0));
        Assert.Equal(new SrsSelected("R3 GUARD", false, false), Selected(3)); // Only receives.
        Assert.Null(Selected(4)); // Not in this aircraft.
        Assert.Null(Selected(-1));
        Assert.Null(Selected(99));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Talks_on_the_selected_radio_by_holding_the_key(bool older)
    {
        using var radio = new FakeSrsClient(older);
        Assert.True(await radio.Sender.SendAsync(RadioName.Unknown, new short[14_400], TestContext.Current.CancellationToken));
        Assert.Equal((1, 14_400, false), (radio.Presses, radio.Played, radio.Held));
        Assert.Equal("R1 251.000", radio.Sender.RadioLabel(RadioName.Unknown));
    }

    [Fact]
    public async Task Presses_nothing_when_a_reply_could_not_work()
    {
        using var radio = new FakeSrsClient();
        async Task<string> Refusal() => (await Assert.ThrowsAsync<ReplyRefusedException>(() => radio.Sender.SendAsync(RadioName.Unknown, new short[4800], TestContext.Current.CancellationToken))).Message;
        radio.InFront = false;
        Assert.Contains("DCS isn't the window in front", await Refusal());
        radio.InFront = true;
        radio.Key = null;
        Assert.Contains("doesn't know SimpleRadio's transmit key", await Refusal());
        radio.Key = CableService.SpareKey;
        radio.Show(selected: 3);
        Assert.Contains("can only receive", await Refusal());
        radio.Show(selected: -1);
        Assert.Contains("No radio is selected", await Refusal());
        radio.Show(selected: 1, talking: true);
        Assert.Contains("already transmitting", await Refusal());
        radio.Silent = true;
        await Task.Delay(1200, TestContext.Current.CancellationToken);
        Assert.Contains("isn't saying what it's doing", await Refusal());
        Assert.Equal(0, radio.Presses);
    }

    [Fact]
    public async Task Lets_go_when_SimpleRadio_ignores_the_key_or_goes_quiet()
    {
        using var radio = new FakeSrsClient { IgnoresKey = true };
        var refusal = await Assert.ThrowsAsync<ReplyRefusedException>(() => radio.Sender.SendAsync(RadioName.Unknown, new short[4800], TestContext.Current.CancellationToken));
        Assert.Contains("didn't start transmitting on R1 251.000", refusal.Message);
        Assert.Equal((0, false), (radio.Played, radio.Held));
        radio.IgnoresKey = false;
        radio.WhilePlaying = () => radio.Silent = true;
        refusal = await Assert.ThrowsAsync<ReplyRefusedException>(() => radio.Sender.SendAsync(RadioName.Unknown, new short[240_000], TestContext.Current.CancellationToken));
        Assert.Contains("partway through", refusal.Message);
        Assert.False(radio.Held);
    }

    [Fact]
    public void Waits_only_for_people_on_the_selected_radio()
    {
        var heard = new SrsTransmissions();
        var transmitter = new SrsTransmitter(heard, () => null, () => true);
        bool Busy(params (int, bool, string, string?)[] talking)
        {
            heard.Report(Environment.TickCount64, SrsFeed.Parse(FakeSrs.Message(false, talking))!);
            return transmitter.IsBusy(RadioName.Unknown);
        }
        Assert.False(Busy());
        Assert.False(Busy((2, false, Viper, null)));
        Assert.True(Busy((1, false, Viper, null)));
    }

    [Fact]
    public void Names_whoever_talked_for_most_of_the_call()
    {
        var heard = new SrsTransmissions();
        heard.Add(0, [CowboyOnVhf]);
        for (var at = 200; at <= 2000; at += 200) heard.Add(at, [ViperOnUhf]);
        Assert.Equal(ViperOnUhf, heard.During(0, 2000));
        Assert.Equal(CowboyOnVhf, heard.Latest(-500, 100)); // Not whoever came after.
        Assert.Null(heard.During(5000, 6000));
        Assert.Equal(ViperOnUhf, heard.Latest(1500, 2100));
        Assert.Null(heard.Latest(2100, 2700));
    }

    [Fact]
    public void Leaves_out_what_is_not_certain_when_people_overlap()
    {
        var heard = new SrsTransmissions();
        for (var at = 0; at < 2000; at += 200) heard.Add(at, [ViperOnUhf, CowboyOnVhf]);
        Assert.Null(heard.During(0, 2000));
        for (var at = 10_000; at < 11_000; at += 200) heard.Add(at, [ViperOnUhf]);
        for (var at = 11_000; at < 12_000; at += 200) heard.Add(at, [CowboyOnUhf]);
        Assert.Equal(ViperOnUhf with { Speaker = null }, heard.During(10_000, 12_000));
    }

    [Fact]
    public void Says_when_another_program_has_the_port()
    {
        using var panel = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        Assert.Null(SrsFeed.TryOpen(new SrsTransmissions(), ((IPEndPoint)panel.Client.LocalEndPoint!).Port));
    }

    /// <summary>A report is timed when it's read, so a late one would go to the wrong call.</summary>
    [Fact]
    public void Hears_reports_on_time_when_shared_threads_are_busy()
    {
        var port = FreePort();
        var heard = new SrsTransmissions();
        using var feed = SrsFeed.TryOpen(heard, port);
        using var srs = new FakeSrs(port);
        var busy = new ManualResetEventSlim(); // Not disposed, as some may still be waiting on it.
        for (var i = 0; i < 200; i++) ThreadPool.QueueUserWorkItem(_ => busy.Wait(5000));
        try
        {
            srs.Send((1, false, Viper, "Viper 2"));
            Assert.True(SpinWait.SpinUntil(() => heard.Latest(0, long.MaxValue) is not null, 1000));
        }
        finally { busy.Set(); }
    }

    [Fact]
    public void Is_chosen_for_anyone_who_had_picked_it_as_another_app()
    {
        var settings = new Settings { VoiceClient = VoiceClient.Other, OtherProcess = "SR-ClientRadio" }.Checked();
        Assert.Equal((VoiceClient.Srs, "SR-ClientRadio", "SimpleRadio"), (settings.VoiceClient, settings.ProcessName, settings.ClientName));
        Assert.True(settings.ShowsRadios);
        Assert.False(settings.UsesBms || settings.RepliesInUse || settings.BriefingInUse);
        Assert.True((settings with { Replies = new() { Enabled = true } }).RepliesInUse);
    }

    /// <summary>Real speech at real speed, with SimpleRadio's reports about it arriving as they would, on a PC too busy to keep up.</summary>
    [Fact]
    public void Captions_each_call_with_its_radio_and_speaker()
    {
        Assert.SkipWhen(EndToEndTests.Folder is null, "NORDO_MODELS is not set.");
        var models = EndToEndTests.Models.Value;
        // Three calls: the left ear, the right, then the left again.
        var calls = WavReader.ReadStereo48k(Path.Combine(AppContext.BaseDirectory, "calls.wav"))[..(48_000 * 2 * 15)];
        var port = FreePort();
        using var srs = new FakeSrs(port);
        var heard = new SrsTransmissions();
        var feed = SrsFeed.TryOpen(heard, port);
        Assert.NotNull(feed);
        using var adapter = new SrsAdapter(new PacedCalls(calls, srs), models.Vad, heard, feed);
        var captions = new ConcurrentQueue<Caption>();
        using (var pipeline = new CaptionPipeline(new ParakeetRecognizer(models.Parakeet, ["viper", "cowboy"], 2), new WordMarker(null, []), true, captions.Enqueue, _ => { }))
            adapter.Run(e =>
            {
                pipeline.Accept(e);
                if (e is CallStarted or CallProgress) Thread.Sleep(1200);
            }, TestContext.Current.CancellationToken);

        var finals = captions.Where(c => c.State == CaptionState.Final).OrderBy(c => c.Id).ToList();
        foreach (var c in finals) TestContext.Current.TestOutputHelper?.WriteLine($"{c.RadioLabel} {c.Speaker?.Name}: {c.Text}");
        Assert.True(finals.Count >= 3);
        // Which ear each call is in says what the answer should be.
        using var split = new GenericAdapter(new RecordedAudio(calls), models.Vad, new StereoLayout(true));
        var right = new List<RadioName>();
        split.Run(e => { if (e is CallEnded ended) right.Add(ended.Radio); }, TestContext.Current.CancellationToken);
        Assert.Equal(right, finals.Select(c => c.Radio));
        Assert.All(finals, c => Assert.Equal(c.Radio == RadioName.Uhf ? ("R1 251.000", "Viper 2") : ("R2 133.000", "Cowboy 1"), (c.RadioLabel, c.Speaker?.Name)));
        // While someone is talking, the label may come a moment late, but it's never wrong.
        foreach (var final in finals)
        {
            var during = captions.Where(c => c.Id == final.Id && c.State != CaptionState.Final).Select(c => c.RadioLabel).ToList();
            Assert.Equal(final.RadioLabel, during[^1]);
            Assert.All(during, label => Assert.True(label is null || label == final.RadioLabel));
        }
    }

    /// <summary>SimpleRadio's side of a reply: it transmits while its key is held, and says so five times a second.</summary>
    private sealed class FakeSrsClient : IKeys, IAudioOutput, IDisposable
    {
        private readonly SrsTransmissions _heard = new();
        private readonly bool _older;
        private readonly Timer _reports;
        private int _selected = 1;
        private bool _talking;

        public FakeSrsClient(bool older = false)
        {
            _older = older;
            Report();
            _reports = new Timer(_ => Report(), null, 200, 200);
            Sender = new PushToTalkSender(new SrsTransmitter(_heard, () => Key, () => InFront), () => this, this);
        }

        public IReplySender Sender { get; }
        public KeyPress? Key { get; set; } = CableService.SpareKey;
        public bool InFront { get; set; } = true;
        public bool IgnoresKey { get; set; }
        public volatile bool Silent;
        public Action? WhilePlaying { get; set; }
        public volatile bool Held;
        public int Presses { get; private set; }
        public int Played { get; private set; }

        public void Show(int selected, bool talking = false)
        {
            (_selected, _talking) = (selected, talking);
            Report();
        }

        public void Prepare() { }

        public void Hold(KeyPress key, TimeSpan atMost)
        {
            Assert.Equal(CableService.SpareKey, key);
            Held = true;
            Presses++;
        }

        public void Release(KeyPress key) => Held = false;

        public async Task PlayAsync(short[] audio, CancellationToken ct)
        {
            Assert.True(Held);
            WhilePlaying?.Invoke();
            await Task.Delay(audio.Length / 48, ct);
            Played += audio.Length;
        }

        public void Dispose() => _reports.Dispose();

        private void Report()
        {
            if (!Silent) _heard.Report(Environment.TickCount64, SrsFeed.Parse(FakeSrs.Message(_older, _selected, _talking || (Held && !IgnoresKey)))!);
        }
    }

    private static int FreePort()
    {
        using var free = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        return ((IPEndPoint)free.Client.LocalEndPoint!).Port;
    }

    /// <summary>Both ears mixed together, as SimpleRadio plays them by default.</summary>
    private sealed class PacedCalls(short[] calls, FakeSrs srs) : IAudioSource
    {
        private const int Block = 960 * 2;
        private const int Noise = 300; // The sample has a faint hiss in both ears.

        public void Run(Action<short[]> onAudio, CancellationToken ct)
        {
            var clock = Stopwatch.StartNew();
            for (var at = 0; at + Block <= calls.Length; at += Block)
            {
                var block = calls.AsSpan(at, Block);
                if (at / Block % 10 == 0) srs.Send(Receiving(block));
                var mixed = new short[Block];
                for (var i = 0; i < Block; i += 2) mixed[i] = mixed[i + 1] = (short)((block[i] + block[i + 1]) / 2);
                onAudio(mixed);
                var ahead = (at + Block) / 96 - (int)clock.ElapsedMilliseconds;
                if (ahead > 0) ct.WaitHandle.WaitOne(ahead);
            }
        }

        public void Dispose() { }

        private static (int, bool, string, string?)[] Receiving(ReadOnlySpan<short> block)
        {
            var (left, right) = (false, false);
            for (var i = 0; i < block.Length; i += 2) (left, right) = (left || Math.Abs((int)block[i]) > Noise, right || Math.Abs((int)block[i + 1]) > Noise);
            return [.. left ? [(1, false, Viper, (string?)"Viper 2")] : Array.Empty<(int, bool, string, string?)>(),
                .. right ? [(2, false, Cowboy, (string?)"Cowboy 1")] : Array.Empty<(int, bool, string, string?)>()];
        }
    }
}
