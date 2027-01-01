// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.Concurrent;
using Nordo.Core.Radio;
using Nordo.Core.Replies;
using Xunit;

namespace Nordo.Tests;

public class ReplyTests
{
    private static string? Known(string name) => name == "callsign" ? "Viper12" : null;

    [Theory]
    [InlineData("{callsign}, copy", "Viper12, copy", "Viper one two, copy")]
    [InlineData("bearing {bearing}, {range} miles", "bearing 049, 5 miles", "bearing zero four niner, 5 miles")]
    [InlineData("at {altitude}", "at 20 thousand", "at 20 thousand")]
    public void Fills_in_placeholders(string text, string shown, string spoken)
    {
        var values = new Dictionary<string, string> { ["callsign"] = "Viper12", ["bearing"] = "049", ["range"] = "05", ["altitude"] = "20" };
        var filled = PhraseText.Fill(text, values.GetValueOrDefault);
        Assert.Equal((shown, spoken), (filled.Shown, filled.Spoken));
        Assert.Empty(filled.Missing);
    }

    [Fact]
    public void Says_what_it_could_not_fill_in() => Assert.Equal(["fuel"], PhraseText.Fill("{callsign}, {fuel}, {fuel}", Known).Missing);

    [Fact]
    public void Chooses_a_phrase_in_three_presses()
    {
        var (menu, views, chosen) = Menu();
        menu.Press(ReplyAction.MenuVhf);
        Assert.Equal(("Answers", "Sighting", "Fight", "More…"), (views[^1]!.Up, views[^1]!.Right, views[^1]!.Down, views[^1]!.Left));
        menu.Press(ReplyAction.Up);
        Assert.Equal("Viper12, copy", views[^1]!.Up);
        menu.Press(ReplyAction.Up);
        Assert.Null(views[^1]);
        Assert.Equal(("{callsign}, copy", RadioName.Vhf), (Assert.Single(chosen).Text, chosen[0].Radio));
    }

    [Fact]
    public void Pages_through_more_than_four()
    {
        var (menu, views, _) = Menu();
        menu.Press(ReplyAction.MenuUhf);
        menu.Press(ReplyAction.Left);
        Assert.Equal(("Flight", "About me", null, "More…"), (views[^1]!.Up, views[^1]!.Right, views[^1]!.Down, views[^1]!.Left));
        menu.Press(ReplyAction.Down); // Nothing there.
        menu.Press(ReplyAction.Left);
        Assert.Equal("Answers", views[^1]!.Up);
    }

    [Fact]
    public void Picks_numbers_then_sends()
    {
        var (menu, views, chosen) = Menu(new PhraseSet([new Layer("A", [new Phrase("{bearing}, {range}")])]));
        // Bearing 340: down from 0 wraps to 3.
        ReplyAction[] presses = [ReplyAction.MenuUhf, ReplyAction.Up, ReplyAction.Up,
            ReplyAction.Down, ReplyAction.Right, ReplyAction.Up, ReplyAction.Up, ReplyAction.Up, ReplyAction.Up, ReplyAction.Right];
        foreach (var press in presses) menu.Press(press);
        Assert.Equal("Bearing:  3  4 [0]", views[^1]!.Title);
        Assert.Equal("Next number", views[^1]!.Right);
        menu.Press(ReplyAction.Right);
        foreach (var press in new[] { ReplyAction.Right, ReplyAction.Down }) menu.Press(press);
        Assert.Equal("Send", views[^1]!.Right);
        menu.Press(ReplyAction.Right);
        Assert.Equal(["340", "09"], Assert.Single(chosen).Picked.Values);
    }

    [Fact]
    public void Cancel_goes_back_a_step_and_a_menu_left_alone_closes()
    {
        var now = DateTime.UnixEpoch;
        var (menu, views, _) = Menu(now: () => now);
        Assert.False(menu.Press(ReplyAction.Cancel));
        Assert.False(menu.Press(ReplyAction.Up));
        menu.Press(ReplyAction.MenuUhf);
        menu.Press(ReplyAction.Up);
        menu.Press(ReplyAction.Cancel);
        Assert.Equal("Choose a layer", views[^1]!.Title);
        now = now.AddSeconds(7);
        menu.Tick();
        Assert.True(menu.IsOpen);
        now = now.AddSeconds(1);
        menu.Tick();
        Assert.False(menu.IsOpen);
    }

    [Fact]
    public async Task Waits_for_a_clear_channel_unless_urgent()
    {
        var radio = new Sender { Busy = true };
        var (queue, updates) = Queue(radio);
        var routine = queue.SendAsync(RadioName.Uhf, Text("copy"), urgent: false);
        await queue.SendAsync(RadioName.Uhf, Text("defensive"), urgent: true);
        Assert.Equal(["defensive"], radio.Sent);
        Assert.False(routine.IsCompleted);
        radio.Busy = false;
        await routine;
        Assert.Equal(["defensive", "copy"], radio.Sent);
        Assert.Equal(ReplyState.Sent, updates.Last().State);
        Assert.False(queue.IsBusy);
    }

    [Fact]
    public async Task Never_sends_two_at_once()
    {
        var radio = new Sender { Length = TimeSpan.FromMilliseconds(5) };
        var (queue, updates) = Queue(radio);
        await Task.WhenAll(Enumerable.Range(0, 100).Select(i => queue.SendAsync(i % 2 == 0 ? RadioName.Uhf : RadioName.Vhf, Text($"{i}"), i % 7 == 0)));
        Assert.Equal(1, radio.MostAtOnce);
        Assert.Equal(100, radio.Sent.Count);
        Assert.Equal(100, updates.Count(u => u.State == ReplyState.Sent));
    }

    [Theory]
    [InlineData("R2 305.000")]
    [InlineData(null)]
    public async Task Names_the_radio_it_went_out_on_even_if_another_is_chosen_since(string? after)
    {
        var radio = new Sender { Label = "R1 251.000", LabelAfter = after };
        var (queue, updates) = Queue(radio);
        await queue.SendAsync(RadioName.Unknown, Text("one"), false);
        Assert.Equal((ReplyState.Sent, "R1 251.000"), (updates.Last().State, updates.Last().RadioLabel));
    }

    [Fact]
    public async Task Cancel_stops_the_reply_and_those_waiting_but_not_later_ones()
    {
        var radio = new Sender { Length = TimeSpan.FromSeconds(30) };
        var (queue, updates) = Queue(radio);
        var first = queue.SendAsync(RadioName.Uhf, Text("one"), false);
        var second = queue.SendAsync(RadioName.Uhf, Text("two"), false);
        Assert.True(SpinWait.SpinUntil(() => updates.Any(u => u.State == ReplyState.Sending), 5000));
        queue.Cancel();
        await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.Equal(2, updates.Count(u => u.State == ReplyState.Cancelled));
        radio.Length = TimeSpan.Zero;
        await queue.SendAsync(RadioName.Uhf, Text("three"), false);
        Assert.Equal(["three"], radio.Sent);
    }

    [Fact]
    public async Task Says_why_a_reply_failed()
    {
        var (queue, updates) = Queue(null);
        await queue.SendAsync(RadioName.Uhf, Text("copy"), false);
        Assert.Contains("isn't connected", updates.Last().Problem);
        await queue.SendAsync(RadioName.Uhf, PhraseText.Fill("{fuel}", Known), false);
        Assert.Contains("fuel isn't known", updates.Last().Problem);
        (queue, updates) = Queue(new Sender { Refuse = true });
        await queue.SendAsync(RadioName.Uhf, Text("copy"), false);
        Assert.Equal(ReplyState.Failed, updates.Last().State);
        (queue, updates) = Queue(new Sender(), new BrokenVoice());
        await queue.SendAsync(RadioName.Uhf, Text("copy"), false);
        Assert.Contains("No voice", updates.Last().Problem);
    }

    [Fact]
    public void Phrases_can_be_shared_as_a_file()
    {
        var path = Path.GetTempFileName();
        PhraseSet.Starter.Write(path);
        Assert.Equal(PhraseSet.Starter.Layers.SelectMany(l => l.Phrases), PhraseSet.Read(path).Layers.SelectMany(l => l.Phrases));
        foreach (var bad in new[] { "", "{}", "[]", "nonsense", """{"layers":[null,{"name":"x"}]}""" })
        {
            File.WriteAllText(path, bad);
            Assert.Throws<InvalidDataException>(() => PhraseSet.Read(path));
        }
        File.Delete(path);
    }

    private static FilledPhrase Text(string text) => new(text, text, []);

    private static (ReplyMenu, List<MenuView?>, List<ReplyRequest>) Menu(PhraseSet? phrases = null, Func<DateTime>? now = null)
    {
        var views = new List<MenuView?>();
        var chosen = new List<ReplyRequest>();
        var menu = new ReplyMenu(() => phrases ?? PhraseSet.Starter, Known, now);
        menu.Changed += views.Add;
        menu.Chosen += chosen.Add;
        return (menu, views, chosen);
    }

    private static (ReplyQueue, ConcurrentQueue<ReplyUpdate>) Queue(Sender? sender, ISpeechVoice? voice = null)
    {
        var updates = new ConcurrentQueue<ReplyUpdate>();
        return (new ReplyQueue(new SpeechCache(voice ?? new Voice()).Get, () => sender, updates.Enqueue), updates);
    }

    /// <summary>"Speaks" the text as character codes, so the sender can tell what was said.</summary>
    private sealed class Voice : ISpeechVoice
    {
        public Speech Render(string text) => new(text.Select(c => (short)c).ToArray(), []);
    }

    private sealed class BrokenVoice : ISpeechVoice
    {
        public Speech Render(string text) => throw new InvalidOperationException("No voice is installed.");
    }

    [Fact]
    public void A_phrase_this_game_cannot_say_leaves_a_gap()
    {
        var phrases = new PhraseSet([new("Flight", [new("Two"), new("fuel {fuel}"), new("R T B")]), new("Jet", [new("angels {angels}")])]);
        var menu = new ReplyMenu(() => phrases, _ => null, canSay: p => !PhraseText.NeedsJet(p.Text));
        MenuView? view = null;
        menu.Changed += v => view = v;
        menu.Press(ReplyAction.MenuUhf);
        Assert.Equal(("Flight", null), (view!.Up, view.Right));
        menu.Press(ReplyAction.Up);
        Assert.Equal(("Two", null, "R T B"), (view.Up, view.Right, view.Down));
        menu.Press(ReplyAction.Right);
        Assert.NotNull(view); // Nothing happens.
    }

    private sealed class Sender : IReplySender
    {
        private int _now;
        public volatile bool Busy;
        public bool Refuse;
        public TimeSpan Length;
        public int MostAtOnce;
        public string? Label, LabelAfter;
        public List<string> Sent { get; } = [];

        public bool IsBusy(RadioName radio) => Busy;
        public string? RadioLabel(RadioName radio) => Label;

        public async Task<bool> SendAsync(RadioName radio, short[] audio, CancellationToken ct, Action? onStart = null)
        {
            MostAtOnce = Math.Max(MostAtOnce, Interlocked.Increment(ref _now));
            try { await Task.Delay(Length, ct); }
            catch (OperationCanceledException) { return false; }
            finally { Interlocked.Decrement(ref _now); }
            Label = LabelAfter;
            if (Refuse) return false;
            lock (Sent) Sent.Add(string.Concat(audio.Select(c => (char)c)));
            return true;
        }
    }
}
