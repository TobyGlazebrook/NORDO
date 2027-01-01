// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Runtime.InteropServices;
using SherpaOnnx;

namespace Nordo.Core.Speech;

public interface IRecognizer : IDisposable
{
    /// <returns>Empty if nothing could be made out.</returns>
    /// <param name="audio">16 kHz mono.</param>
    /// <param name="final">False while the person is still talking, when speed matters more than completeness.</param>
    string Transcribe(float[] audio, bool final);
}

/// <summary>Parakeet, leaning towards a list of callsigns. Runs on the CPU, because BMS needs the GPU.</summary>
public sealed class ParakeetRecognizer : IRecognizer
{
    // Higher values invent callsigns nobody said. At 3, "tally" became "Talon" in testing.
    private const float Bias = 1.5f;

    // Parakeet sometimes returns nothing for a clear call. Silence around it helps, but costs some callsigns,
    // so only failed calls get it. In seconds at each end.
    private static readonly double[] Padding = [0, 0.15, 0.3];

    private readonly OfflineRecognizer _recognizer;
    private readonly string? _hotwords;
    private readonly CallsignCorrector? _corrector;

    /// <param name="callsigns">With flight numbers where they're known, such as "Mako5".</param>
    /// <param name="fixCallsigns">Whether to put right callsigns that were nearly heard.</param>
    public ParakeetRecognizer(string modelFolder, IReadOnlyList<string> callsigns, int threads, bool fixCallsigns = false)
    {
        if (fixCallsigns) _corrector = new CallsignCorrector(callsigns);
        var config = new OfflineRecognizerConfig { DecodingMethod = "greedy_search" };
        config.ModelConfig.Tokens = Path.Combine(modelFolder, "tokens.txt");
        config.ModelConfig.ModelType = "nemo_transducer";
        config.ModelConfig.Transducer.Encoder = Path.Combine(modelFolder, "encoder.int8.onnx");
        config.ModelConfig.Transducer.Decoder = Path.Combine(modelFolder, "decoder.int8.onnx");
        config.ModelConfig.Transducer.Joiner = Path.Combine(modelFolder, "joiner.int8.onnx");
        config.ModelConfig.NumThreads = threads;
        config.ModelConfig.Provider = "cpu";

        // Parakeet writes names with a capital, so the list must match.
        var names = callsigns.Select(CallsignCorrector.Name).OfType<string>().Where(c => c.Length > 1)
            .Select(c => char.ToUpperInvariant(c[0]) + c[1..].ToLowerInvariant()).Distinct().ToList();
        if (names.Count > 0)
        {
            _hotwords = Path.Combine(Path.GetTempPath(), $"nordo-{Guid.NewGuid():N}.txt");
            File.WriteAllLines(_hotwords, names);
            config.DecodingMethod = "modified_beam_search";
            config.MaxActivePaths = 4;
            config.HotwordsFile = _hotwords;
            config.HotwordsScore = Bias;
            config.ModelConfig.ModelingUnit = "bpe";
            config.ModelConfig.BpeVocab = Path.Combine(modelFolder, "bpe.vocab");
        }

        _recognizer = new OfflineRecognizer(config);
        Decode(new float[16_000]); // The first run is slow, so get it out of the way.
    }

    public string Transcribe(float[] audio, bool final)
    {
        foreach (var seconds in final ? Padding : [0])
        {
            var silence = (int)(seconds * 16_000);
            var padded = new float[audio.Length + 2 * silence];
            audio.CopyTo(padded, silence);
            var text = Decode(padded);
            if (text.Length > 0) return _corrector?.Correct(text) ?? text;
        }
        return "";
    }

    public void Dispose()
    {
        _recognizer.Dispose();
        if (_hotwords is not null) File.Delete(_hotwords);
    }

    private string Decode(float[] audio)
    {
        using var stream = _recognizer.CreateStream();
        stream.AcceptWaveform(16_000, audio);
        _recognizer.Decode(stream);

        // The .NET wrapper leaves out when each piece was said, so read the library's JSON.
        var json = SherpaOnnxGetOfflineStreamResultAsJson(stream.Handle);
        try
        {
            return NumberSpacing.ReadText(Marshal.PtrToStringUTF8(json) ?? "{}");
        }
        finally
        {
            SherpaOnnxDestroyOfflineStreamResultJson(json);
        }
    }

    [DllImport("sherpa-onnx-c-api")]
    private static extern IntPtr SherpaOnnxGetOfflineStreamResultAsJson(IntPtr stream);

    [DllImport("sherpa-onnx-c-api")]
    private static extern void SherpaOnnxDestroyOfflineStreamResultJson(IntPtr json);
}
