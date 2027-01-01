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

    public short[] Render(string text)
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
    private static short[] Speak(string text, ReplySettings settings)
    {
        using var synthesizer = new SpeechSynthesizer();
        if (synthesizer.GetInstalledVoices().All(v => !v.Enabled))
            throw new InvalidOperationException("Windows has no voices installed. Add one in Windows Settings, under Time & language, Speech.");
        if (settings.Voice is { } voice && synthesizer.GetInstalledVoices().Any(v => v.Enabled && v.VoiceInfo.Name == voice)) synthesizer.SelectVoice(voice);
        synthesizer.Rate = settings.Speed;
        using var sound = new MemoryStream();
        synthesizer.SetOutputToAudioStream(sound, new SpeechAudioFormatInfo(Rate, AudioBitsPerSample.Sixteen, AudioChannel.Mono));
        synthesizer.Speak(text);
        synthesizer.SetOutputToNull();
        var samples = new short[sound.Length / 2];
        Buffer.BlockCopy(sound.GetBuffer(), 0, samples, 0, samples.Length * 2);
        return samples;
    }

    /// <summary>Takes off the silence at each end, so the radio isn't held open for nothing, and evens out how loud voices are.</summary>
    internal static short[] Trim(short[] samples)
    {
        var first = Array.FindIndex(samples, s => Math.Abs((int)s) > Quiet);
        if (first < 0) throw new InvalidOperationException("The voice made no sound.");
        var last = Array.FindLastIndex(samples, s => Math.Abs((int)s) > Quiet);
        const int margin = Rate / 20;
        var kept = samples[Math.Max(0, first - margin)..Math.Min(samples.Length, last + margin)];
        var gain = (double)Loudest / kept.Max(s => Math.Abs((int)s));
        return Array.ConvertAll(kept, s => (short)Math.Round(s * gain));
    }
}
