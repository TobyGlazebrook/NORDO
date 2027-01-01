// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.Concurrent;
using Nordo.Core.Captions;
using Nordo.Core.Radio;
using Nordo.Core.Speech;
using Xunit;

namespace Nordo.Tests;

public class CaptionTests
{
    [Theory]
    [InlineData("Mako5", "Mako 5 1, break left!", "ooo!-")]
    [InlineData("Mako5", "Mako51 missile 6", "o!-")]
    [InlineData("mako", "Cyborg three one, Mako five one", "---ooo")]
    [InlineData("", "Mako five one", "---")]
    public void Marks_the_pilots_callsign_and_urgent_words(string own, string text, string expected)
    {
        var marked = new WordMarker(own, ["break", "missile"]).Mark(text);
        var actual = string.Concat(marked.Select(w => w.Emphasis switch { Emphasis.OwnCallsign => 'o', Emphasis.Urgent => '!', _ => '-' }));
        Assert.Equal(expected, actual);
        Assert.Equal(text, string.Join(' ', marked.Select(w => w.Text)));
    }

    [Fact]
    public void A_call_goes_from_receiving_to_final()
    {
        var captions = Run(new Fake("copy that"), p =>
        {
            p.Accept(new CallStarted(1, RadioName.Uhf));
            p.Accept(new CallEnded(1, RadioName.Vhf, []));
        }, out _);
        Assert.Equal([CaptionState.Receiving, CaptionState.Final], captions.Select(c => c.State));
        Assert.Equal((RadioName.Vhf, "copy that"), (captions[^1].Radio, captions[^1].Text));
    }

    [Fact]
    public void A_call_that_was_stepped_on_stays_marked()
    {
        var captions = Run(new Fake("copy that"), p =>
        {
            p.Accept(new CallStarted(1, RadioName.Uhf));
            p.Accept(new CallSteppedOn(1));
            p.Accept(new CallEnded(1, RadioName.Uhf, []) { SteppedOn = true });
            p.Accept(new CallSteppedOn(1)); // Too late to matter.
        }, out _);
        Assert.Equal([false, true, true], captions.Select(c => c.SteppedOn));
    }

    [Fact]
    public void A_call_that_cannot_be_made_out_is_still_shown()
    {
        var captions = Run(new Fake(""), p =>
        {
            p.Accept(new CallStarted(1, RadioName.Uhf));
            p.Accept(new CallEnded(1, RadioName.Uhf, []));
        }, out _);
        Assert.Equal(CaptionState.NotUnderstood, captions[^1].State);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Shows_words_mid_call_only_when_asked(bool showPartial)
    {
        var captions = new ConcurrentQueue<Caption>();
        using (var pipeline = new CaptionPipeline(new Fake("so far"), new WordMarker(null, []), showPartial, captions.Enqueue, _ => { }))
        {
            pipeline.Accept(new CallStarted(1, RadioName.Uhf));
            pipeline.Accept(new CallProgress(1, []));
            var seen = SpinWait.SpinUntil(() => captions.Any(c => c.State == CaptionState.Partial), showPartial ? 5000 : 200);
            Assert.Equal(showPartial, seen);
            pipeline.Accept(new CallEnded(1, RadioName.Uhf, []));
        }
        Assert.Equal(CaptionState.Final, captions.Last().State);
    }

    [Fact]
    public void A_radio_or_speaker_learned_mid_call_is_shown_at_once()
    {
        var captions = Run(new Fake("x"), p =>
        {
            p.Accept(new CallStarted(1, RadioName.Unknown));
            p.Accept(new CallIdentified(1, RadioName.Uhf, new Speaker("v", "Viper 2"), "R1 251.000"));
            p.Accept(new CallIdentified(2, RadioName.Uhf, null, null)); // Not a call it knows.
            p.Accept(new CallCancelled(1));
        }, out _);
        Assert.Equal([(CaptionState.Receiving, null, null), (CaptionState.Receiving, "R1 251.000", "Viper 2")],
            captions.Select(c => (c.State, c.RadioLabel, c.Speaker?.Name)));
    }

    [Fact]
    public void A_cancelled_call_is_removed()
    {
        Run(new Fake("x"), p =>
        {
            p.Accept(new CallStarted(1, RadioName.Uhf));
            p.Accept(new CallCancelled(1));
        }, out var removed);
        Assert.Equal([1], removed);
    }

    [Theory]
    [InlineData(true, -1, true, false)]
    [InlineData(true, 1, false, true)]
    [InlineData(false, -1, false, true)]
    [InlineData(true, null, true, false)]
    public void Labels_radios_only_when_IVC_is_using_the_setting(bool saved, int? changedAfterStart, bool separated, bool warned)
    {
        var changed = DateTime.UnixEpoch;
        var started = changedAfterStart is { } minutes ? changed.AddMinutes(-minutes) : (DateTime?)null;
        var (layout, problem) = CaptionSession.ChooseLayout(new StereoLayout(saved), changed, started);
        Assert.Equal((separated, warned), (layout.Separated, problem is not null));
    }

    private static List<Caption> Run(IRecognizer recognizer, Action<CaptionPipeline> act, out List<long> removed)
    {
        var captions = new ConcurrentQueue<Caption>();
        var gone = new ConcurrentQueue<long>();
        using (var pipeline = new CaptionPipeline(recognizer, new WordMarker(null, []), true, captions.Enqueue, gone.Enqueue)) act(pipeline);
        removed = [.. gone];
        return [.. captions];
    }

    private sealed class Fake(string text) : IRecognizer
    {
        public string Transcribe(float[] audio, bool final) => text;
        public void Dispose() { }
    }
}
