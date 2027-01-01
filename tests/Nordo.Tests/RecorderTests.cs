// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nordo.Core.Audio;
using Nordo.Core.Captions;
using Nordo.Core.Radio;
using Nordo.Core.Recording;
using Nordo.Core.Speech;
using Nordo.Replay;
using Xunit;

namespace Nordo.Tests;

public sealed class RecorderTests : IDisposable
{
    private static readonly RecordedSession Session = new(new StereoLayout(true), ["viper", "cowboy", "hawkeye"], "Viper1", []);
    private readonly string _folder = Directory.CreateTempSubdirectory("nordo-").FullName;

    [Fact]
    public async Task Saves_nothing_until_it_is_started()
    {
        using var recorder = new TestRecorder();
        recorder.SetSession(Session);
        recorder.AddAudio("Voice client", new short[960]);
        recorder.Add(new CallStarted(1, RadioName.Uhf));
        await recorder.StopAsync();
        Assert.Empty(Directory.EnumerateFileSystemEntries(_folder));

        // Starting partway through a flight still records what the captions were set up with.
        recorder.Start(_folder);
        await recorder.StopAsync();
        Assert.Equal(Session.Callsigns, Assert.Single(new Recording(recorder.Folder!).Events).Session!.Callsigns);
    }

    [Fact]
    public async Task Saves_sound_captions_and_timings()
    {
        using var recorder = new TestRecorder();
        recorder.SetSession(Session);
        recorder.Start(_folder);
        var sound = new short[960];
        sound[7] = 1234;
        recorder.AddAudio("Voice client", sound);
        recorder.AddAudio("Voice client", sound);
        recorder.Add(new CallStarted(1, RadioName.Vhf));
        recorder.Add(new CallEnded(1, RadioName.Vhf, new float[10]));
        recorder.Add(new Caption(1, RadioName.Vhf, CaptionState.Final, [new CaptionWord("Viper"), new CaptionWord("2")]));
        recorder.Add(new CockpitRadio(RadioName.Uhf, 251_000, true) { Decibels = -12 });
        // A new session's sound can be laid out differently, so it goes in another file.
        recorder.SetSession(Session with { Layout = StereoLayout.Mixed });
        recorder.AddAudio("Voice client", sound);
        await recorder.StopAsync();

        var folder = recorder.Folder!;
        Assert.Equal([.. sound, .. sound], WavReader.ReadStereo48k(Path.Combine(folder, "audio-1.wav")));
        Assert.Equal(sound, WavReader.ReadStereo48k(Path.Combine(folder, "audio-2.wav")));
        var recording = new Recording(folder);
        Assert.Equal(["session", "sound", "started", "ended", "caption", "radio", "session", "sound"], recording.Events.Select(e => e.Kind));
        Assert.Equal(-12, recording.Events.Single(e => e.Kind == "radio").Decibels);
        Assert.Equal(("VHF", "Viper 2"), (recording.Said()[0].Radio, recording.Said()[0].Text));
        Assert.Equal(2, Report.Delays(recording.Events).Count());

        // Its scores mean nothing until the pilot has checked it, even if every caption was right.
        var words = Path.Combine(folder, "words.txt");
        Assert.False(recording.Checked);
        File.WriteAllLines(words, File.ReadAllLines(words).Where(l => !l.StartsWith("# NOT CHECKED YET", StringComparison.Ordinal)).ToList());
        Assert.True(recording.Checked);
    }

    [Fact]
    public async Task Says_so_when_it_has_to_stop()
    {
        using var recorder = new TestRecorder();
        var problem = new TaskCompletionSource<string>();
        recorder.Changed += p => { if (p is not null) problem.TrySetResult(p); };
        recorder.Start(_folder);
        Directory.CreateDirectory(Path.Combine(recorder.Folder!, "audio-1.wav")); // So the file can't be made.
        recorder.AddAudio("Voice client", new short[960]);
        Assert.StartsWith("Recording stopped.", await problem.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        Assert.False(recorder.IsRecording);
        recorder.AddAudio("Voice client", new short[960]); // Captions carry on.
    }

    /// <summary>Nobody has agreed to more than that, so it can't wait for someone to talk.</summary>
    [Fact]
    public async Task Stops_at_its_limit_even_when_nobody_is_talking()
    {
        using var recorder = new TestRecorder(TimeSpan.FromMilliseconds(200));
        var problem = new TaskCompletionSource<string>();
        recorder.Changed += p => { if (p is not null) problem.TrySetResult(p); };
        recorder.Start(_folder);
        Assert.Contains("time limit", await problem.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        Assert.False(recorder.IsRecording);
        Assert.True(File.Exists(Path.Combine(recorder.Folder!, "words.txt")));
    }

    [Fact]
    public async Task Says_so_when_the_end_could_not_be_saved()
    {
        using var recorder = new TestRecorder();
        var changes = new List<string?>();
        recorder.Changed += changes.Add;
        recorder.Start(_folder);
        Directory.CreateDirectory(Path.Combine(recorder.Folder!, "words.txt")); // So the file can't be made.
        await recorder.StopAsync();
        Assert.Equal(2, changes.Count);
        Assert.StartsWith("Recording stopped.", changes[1]);
    }

    /// <summary>A short call can start second and be captioned first.</summary>
    [Fact]
    public async Task Lists_overlapping_calls_in_the_order_they_started()
    {
        using var recorder = new TestRecorder();
        recorder.SetSession(Session);
        recorder.Start(_folder);
        recorder.Add(new CallStarted(1, RadioName.Uhf));
        await Task.Delay(20, TestContext.Current.CancellationToken);
        recorder.Add(new CallStarted(2, RadioName.Vhf));
        recorder.Add(new Caption(2, RadioName.Vhf, CaptionState.Final, [new CaptionWord("Cowboy")]));
        recorder.Add(new Caption(1, RadioName.Uhf, CaptionState.Final, [new CaptionWord("Viper")]));
        await recorder.StopAsync();

        var recording = new Recording(recorder.Folder!);
        Assert.Equal(["Viper", "Cowboy"], recording.Said().Select(l => l.Text));
        Assert.Equal(["Viper", "Cowboy"], recording.Shown().Select(l => l.Text));

        // If the app was closed suddenly there's no words.txt, so the tool makes the same one.
        File.Delete(Path.Combine(recorder.Folder!, "words.txt"));
        Assert.Equal(["Viper", "Cowboy"], recording.Said().Select(l => l.Text));
        Assert.False(recording.Checked);
    }

    [Fact]
    public void Scores_what_was_heard_and_on_which_radio()
    {
        List<Line> said = [new(0, "UHF", "Viper two, bandit, zero four zero"), new(1, "VHF", "Cowboy three, tally")];
        List<Line> captions = [new(0, "UHF", "Viper 2 bandit 040"), new(1, "UHF", "Cowboy 3 tally")];
        var report = Report.Accuracy(said, captions, ["viper", "cowboy"]);
        Assert.StartsWith("callsigns 100% (2 of 2), digits 100% (5 of 5)", report);
        Assert.Contains("On the right radio: 71% (5 of 7)", report);
    }

    /// <summary>Captioning a recording again gives what the pilot saw.</summary>
    [Fact]
    public async Task A_recording_can_be_captioned_again()
    {
        Assert.SkipWhen(EndToEndTests.Folder is null, "NORDO_MODELS is not set.");
        var models = EndToEndTests.Models.Value;
        IRecognizer Recognizer(RecordedSession session) => new ParakeetRecognizer(models.Parakeet, session.Callsigns, 2);
        // The first three calls are enough.
        var sample = WavReader.ReadStereo48k(Path.Combine(AppContext.BaseDirectory, "calls.wav"))[..(48_000 * 2 * 18)];
        using var recorder = new TestRecorder();
        recorder.SetSession(Session);
        recorder.Start(_folder);
        using (var pipeline = new CaptionPipeline(Recognizer(Session), new WordMarker("Viper1", []), false, recorder.Add, recorder.AddRemoved))
        using (var adapter = new GenericAdapter(new RecordedSource(new RecordedAudio(sample), recorder), models.Vad, Session.Layout))
            adapter.Run(e =>
            {
                recorder.Add(e);
                pipeline.Accept(e);
            }, TestContext.Current.CancellationToken);
        await recorder.StopAsync();

        var recording = new Recording(recorder.Folder!);
        var shown = recording.Shown();
        Assert.True(shown.Count >= 3);
        Assert.Equal(shown.Select(l => (l.Radio, l.Text)), recording.Replay(models.Vad, Recognizer).Select(l => (l.Radio, l.Text)));
    }

    public void Dispose() => Directory.Delete(_folder, true);
}
