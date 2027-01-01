// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.Concurrent;
using Nordo.Core.Bms;
using Nordo.Core.Radio;
using Nordo.Core.Replies;
using Xunit;

namespace Nordo.Tests;

/// <summary>Replies that wait for the pilot's own transmit key, with BMS and the cable faked.</summary>
public sealed class HeldReplyTests
{
    private readonly FakeBms _bms = new("none");
    private readonly Cable _cable = new();
    private readonly ConcurrentQueue<ReplyUpdate> _updates = new();

    private HeldReplies Replies(TimeSpan? keepFor = null, Func<string, Speech>? voice = null)
    {
        var sender = new PushToTalkSender(new BmsTransmitter(_bms.Memory, () => false, _ => false), () => _cable, _bms);
        return new HeldReplies(voice ?? (text => new Speech(new short[text.Length * 480], [])), () => sender.Held, _updates.Enqueue, keepFor);
    }

    private static FilledPhrase Text(string text) => new(text, text, []);
    private ReplyState Last => _updates.Last().State;

    private async Task SeenAsync(Func<ReplyUpdate, bool> wanted)
    {
        for (var i = 0; i < 1000 && !_updates.Any(wanted); i++) await Task.Delay(5, TestContext.Current.CancellationToken);
        Assert.Contains(_updates, u => wanted(u));
    }

    private static Task EndAsync(Task reply) => reply.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

    [Theory]
    [InlineData(RadioName.Uhf)]
    [InlineData(RadioName.Vhf)]
    public async Task Waits_for_the_pilot_then_talks_on_their_radio(RadioName radio)
    {
        var replies = Replies();
        var reply = replies.ArmAsync(() => Text("Viper one, tally two"));
        await SeenAsync(u => u.State == ReplyState.Ready);
        await Task.Delay(300, TestContext.Current.CancellationToken);
        Assert.Equal(0, _cable.Played);
        _bms.Transmit(radio, true);
        await EndAsync(reply);
        Assert.Equal((ReplyState.Sent, radio), (Last, _updates.Last().Radio));
        Assert.Equal(20 * 480, _cable.Played);
        Assert.Equal([0, 5, 10, 16, 20], _updates.Where(u => u.State == ReplyState.Sending).Select(u => u.Said));
        Assert.Empty(_bms.Pressed);
        Assert.False(replies.IsArmed);
    }

    [Fact]
    public async Task Letting_go_early_stops_it_and_says_what_was_heard()
    {
        var reply = Replies(voice: text => new Speech(new short[480_000], [new(TimeSpan.Zero, 5), new(TimeSpan.FromMilliseconds(50), 10), new(TimeSpan.FromSeconds(9), 16)]))
            .ArmAsync(() => Text("Viper one, tally two"));
        _bms.Transmit(RadioName.Uhf, true);
        await SeenAsync(u => u.Said == 10);
        _bms.Transmit(RadioName.Uhf, false);
        await EndAsync(reply);
        // "one," had only begun, so it may not have been heard.
        Assert.Equal((ReplyState.Partial, 5), (Last, _updates.Last().Said));
        Assert.Equal(0, _cable.Played);
    }

    [Fact]
    public async Task A_short_press_keeps_it_ready()
    {
        var reply = Replies().ArmAsync(() => Text("copy"));
        await SeenAsync(u => u.State == ReplyState.Ready);
        _bms.Transmit(RadioName.Uhf, true);
        await SeenAsync(u => u.State == ReplyState.Sending);
        _bms.Transmit(RadioName.Uhf, false);
        for (var i = 0; i < 400 && Last != ReplyState.Ready; i++) await Task.Delay(5, TestContext.Current.CancellationToken);
        Assert.Equal(ReplyState.Ready, Last);
        _bms.Transmit(RadioName.Uhf, true);
        await EndAsync(reply);
        Assert.Equal(ReplyState.Sent, Last);
    }

    [Fact]
    public async Task Another_choice_replaces_it_but_waits_for_one_being_said()
    {
        var replies = Replies();
        var first = replies.ArmAsync(() => Text("one"));
        var second = replies.ArmAsync(() => Text("two two two two two two two two"));
        await EndAsync(first);
        Assert.Contains(_updates, u => u is { Text: "one", State: ReplyState.Replaced });
        _bms.Transmit(RadioName.Uhf, true);
        await SeenAsync(u => u.Said > 0);
        Assert.True(replies.IsSpeaking);
        var third = replies.ArmAsync(() => Text("three"));
        await EndAsync(Task.WhenAll(second, third)); // Still holding, so it goes straight on.
        Assert.Equal(["two two two two two two two two", "three"], _updates.Where(u => u.State == ReplyState.Sent).Select(u => u.Text));
        Assert.Equal(1, _cable.MostAtOnce);
    }

    [Fact]
    public async Task Cancel_drops_it_whether_or_not_it_has_started()
    {
        var replies = Replies();
        var waiting = replies.ArmAsync(() => Text("copy"));
        replies.Cancel();
        await EndAsync(waiting);
        Assert.Equal(ReplyState.Cancelled, Last);
        var talking = replies.ArmAsync(() => Text(new string('a', 2000)));
        _bms.Transmit(RadioName.Uhf, true);
        await SeenAsync(u => u.Said > 0);
        replies.Cancel();
        await EndAsync(talking);
        Assert.Equal((ReplyState.Cancelled, 0), (Last, _cable.Played));
    }

    [Fact]
    public async Task Drops_it_when_it_is_too_late()
    {
        await EndAsync(Replies(TimeSpan.FromSeconds(0.2)).ArmAsync(() => Text("copy")));
        Assert.Equal(ReplyState.Cancelled, Last);
        Assert.Contains("didn't transmit", _updates.Last().Problem);
        Assert.Equal(0, _cable.Played);
    }

    [Fact]
    public async Task Says_live_values_as_they_are_when_the_pilot_transmits()
    {
        var fuel = "5.2";
        var reply = Replies().ArmAsync(() => PhraseText.Fill("fuel {fuel}", _ => fuel));
        await SeenAsync(u => u.Text == "fuel 5.2");
        fuel = "4.9";
        await SeenAsync(u => u.Text == "fuel 4.9");
        _bms.Transmit(RadioName.Uhf, true);
        await EndAsync(reply);
        Assert.Equal(("fuel 4.9", ReplyState.Sent), (_updates.Last().Text, Last));
        Assert.Equal("fuel four point niner".Length * 480, _cable.Played);
    }

    [Fact]
    public async Task Says_at_once_when_it_could_not_work()
    {
        await Replies().ArmAsync(() => PhraseText.Fill("fuel {fuel}", _ => null));
        Assert.Contains("fuel isn't known", _updates.Last().Problem);
        _bms.InCockpit = false;
        await Replies().ArmAsync(() => Text("copy"));
        Assert.Contains("only work in the cockpit", _updates.Last().Problem);
        _bms.InCockpit = true;
        await EndAsync(Replies(voice: _ => throw new InvalidOperationException("No voice is installed.")).ArmAsync(() => Text("copy")));
        Assert.Contains("No voice", _updates.Last().Problem);
        Assert.Equal(3, _updates.Count(u => u.State == ReplyState.Failed));
    }

    [Theory]
    [InlineData("Viper", "Viper")]
    [InlineData("Viper one", "Viper12")]
    [InlineData("Viper one two, contact", "Viper12, contact")]
    [InlineData("Viper one two, contact zero", "Viper12, contact 040")]
    [InlineData("Viper one two, contact zero four zero for", "Viper12, contact 040 for")]
    [InlineData("Viper one two, contact zero four zero for 25 miles, fuel five", "Viper12, contact 040 for 25 miles, fuel 5.2")]
    public void Matches_the_voice_to_the_words_on_screen(string spoken, string shown)
    {
        var phrase = PhraseText.Fill("{callsign}, contact {bullseye} miles, fuel {fuel}", name => name switch { "callsign" => "Viper12", "bullseye" => "040 for 25", _ => "5.2" });
        Assert.StartsWith(spoken, phrase.Spoken);
        // The first word of a callsign is enough to mark all of it, because it's one word on screen.
        Assert.Equal(shown == "Viper" ? "Viper12" : shown, phrase.Shown[..phrase.ShownBy(spoken.Length)]);
    }

    private sealed class Cable : IAudioOutput
    {
        private int _now;
        public int Played, MostAtOnce;

        public async Task PlayAsync(short[] audio, CancellationToken ct)
        {
            MostAtOnce = Math.Max(MostAtOnce, Interlocked.Increment(ref _now));
            try { await Task.Delay(audio.Length / 48, ct); }
            finally { Interlocked.Decrement(ref _now); }
            Played += audio.Length;
        }
    }
}
