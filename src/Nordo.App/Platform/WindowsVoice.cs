// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Runtime.Versioning;
using System.Speech.AudioFormat;
using System.Speech.Synthesis;
using Nordo.Core.Replies;

namespace Nordo.App.Platform;

/// <summary>Speaks with the voices that come with Windows.</summary>
internal sealed class WindowsVoice(Func<ReplySettings> settings) : ISpeechVoice
{
    private const int Rate = 48_000;
    private const int Quiet = 200;
    private const int Loudest = 23_000; // About 3 dB below the limit.

    public Speech Render(string text)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Spoken replies need Windows.");
        return Trim(Speak(text, settings()));
    }

    public static IReadOnlyList<string> Installed()
    {
        return OperatingSystem.IsWindows() ? Names() : [];

        [SupportedOSPlatform("windows")]
        static IReadOnlyList<string> Names()
        {
            using var synthesizer = new SpeechSynthesizer();
            var names = new List<string>();
            foreach (var voice in synthesizer.GetInstalledVoices())
                if (voice.Enabled) names.Add(voice.VoiceInfo.Name);
            return names;
        }
    }

    [SupportedOSPlatform("windows")]
    private static Speech Speak(string text, ReplySettings settings)
    {
        using var synthesizer = new SpeechSynthesizer();
        if (synthesizer.GetInstalledVoices().All(v => !v.Enabled))
            throw new InvalidOperationException("Windows has no voices installed. Add one in Windows Settings, under Time & language, Speech.");
        if (settings.Voice is { } voice && synthesizer.GetInstalledVoices().Any(v => v.Enabled && v.VoiceInfo.Name == voice)) synthesizer.SelectVoice(voice);
        synthesizer.Rate = settings.Speed;
        using var sound = new MemoryStream();
        synthesizer.SetOutputToAudioStream(sound, new SpeechAudioFormatInfo(Rate, AudioBitsPerSample.Sixteen, AudioChannel.Mono));
        var words = new List<SpokenWord>();
        using var completed = new ManualResetEventSlim();
        synthesizer.SpeakProgress += (_, word) => { lock (words) words.Add(new SpokenWord(word.AudioPosition, word.CharacterPosition + word.CharacterCount)); };
        // Mouth shapes, which come with how long they really last.
        var shapes = new List<(TimeSpan Position, TimeSpan Length)>();
        synthesizer.VisemeReached += (_, shape) => { lock (words) shapes.Add((shape.AudioPosition, shape.Duration)); };
        synthesizer.SpeakCompleted += (_, _) => completed.Set();
        synthesizer.Speak(text);
        completed.Wait(TimeSpan.FromMilliseconds(500)); // The last words can be reported after it returns.
        synthesizer.SetOutputToNull();
        var samples = new short[sound.Length / 2];
        Buffer.BlockCopy(sound.GetBuffer(), 0, samples, 0, samples.Length * 2);
        lock (words)
        {
            // System.Speech counts the bytes it wrote at our rate, then divides by the rate of the voice's own sound. Undo that.
            var scale = OwnRate(shapes) / (double)Rate;
            var timed = words.Where(w => w.End > 0 && w.End <= text.Length).Select(w => w with { Start = w.Start * scale }).OrderBy(w => w.Start).ToList();
            // If that can't be worked out, the words are spread evenly instead.
            var makesSense = scale > 0 && timed.Count > 0 && timed[^1].Start.TotalSeconds < samples.Length / (double)Rate;
            return new Speech(samples, makesSense ? timed : []);
        }
    }

    /// <summary>Few voices say what rate their own sound has, so work it out from how far the reported positions are stretched.</summary>
    /// <returns>Samples a second, or 0 if it isn't clear.</returns>
    internal static int OwnRate(IReadOnlyList<(TimeSpan Position, TimeSpan Length)> shapes)
    {
        if (shapes.Count < 2) return 0;
        var real = shapes.Take(shapes.Count - 1).Sum(s => s.Length.TotalSeconds);
        var reported = (shapes[^1].Position - shapes[0].Position).TotalSeconds;
        if (real <= 0 || reported <= 0) return 0;
        var measured = Rate * real / reported;
        var nearest = new[] { 8000, 11_025, 16_000, 22_050, 24_000, 32_000, 44_100, 48_000 }.MinBy(r => Math.Abs(r - measured));
        return Math.Abs(nearest - measured) < nearest * 0.04 ? nearest : 0;
    }

    /// <summary>Takes off the silence at each end, so the radio isn't held open for nothing, and evens out how loud voices are.</summary>
    internal static Speech Trim(Speech speech)
    {
        var samples = speech.Audio;
        var first = Array.FindIndex(samples, s => Math.Abs((int)s) > Quiet);
        if (first < 0) throw new InvalidOperationException("The voice made no sound.");
        var last = Array.FindLastIndex(samples, s => Math.Abs((int)s) > Quiet);
        const int margin = Rate / 20;
        var from = Math.Max(0, first - margin);
        var kept = samples[from..Math.Min(samples.Length, last + margin)];
        var cut = TimeSpan.FromSeconds((double)from / Rate);
        var gain = (double)Loudest / kept.Max(s => Math.Abs((int)s));
        return new Speech(Array.ConvertAll(kept, s => (short)Math.Round(s * gain)),
            speech.Words.Select(w => w with { Start = w.Start > cut ? w.Start - cut : TimeSpan.Zero }).ToList());
    }
}
