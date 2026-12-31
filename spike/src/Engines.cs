// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using SherpaOnnx;

namespace Nordo.Spike;

internal interface IEngine : IDisposable
{
    string Name { get; }
    string Transcribe(float[] audio);
}

internal static class Engines
{
    public static readonly string[] Names = ["parakeet", "parakeet-biased", "whisper", "zipformer"];

    public static IEngine Create(string name, Models models, Options options) => name switch
    {
        "parakeet" => new OfflineEngine(name, Parakeet(models.Folder(name)), options.Threads),
        "parakeet-biased" => Biased(name, models.Folder(name), options),
        "whisper" => new OfflineEngine(name, Whisper(models.Folder(name)), options.Threads),
        "zipformer" => new StreamingEngine(models.Folder(name), options.Threads),
        _ => throw new ArgumentException($"Unknown engine '{name}'. Choose from: {string.Join(", ", Names)}, all."),
    };

    private static OfflineModelConfig Parakeet(string folder)
    {
        var model = new OfflineModelConfig { Tokens = Path.Combine(folder, "tokens.txt"), ModelType = "nemo_transducer" };
        model.Transducer.Encoder = Path.Combine(folder, "encoder.int8.onnx");
        model.Transducer.Decoder = Path.Combine(folder, "decoder.int8.onnx");
        model.Transducer.Joiner = Path.Combine(folder, "joiner.int8.onnx");
        return model;
    }

    /// <summary>Parakeet, nudged towards the callsign list. Too strong a nudge could invent callsigns nobody said.</summary>
    private static OfflineEngine Biased(string name, string folder, Options options)
    {
        var callsigns = Score.LoadCallsigns(options.Callsigns);
        if (callsigns.Count == 0)
            throw new ArgumentException($"{name} needs at least one callsign in {options.Callsigns}.");

        // sherpa-onnx splits the callsigns into the model's word pieces, and needs those pieces with a rank for each.
        var vocabulary = Path.Combine(folder, "bpe.vocab");
        File.WriteAllLines(vocabulary, File.ReadLines(Path.Combine(folder, "tokens.txt"))
            .Select(line => line.Split(' '))
            .Where(parts => parts.Length == 2 && !parts[0].StartsWith('<'))
            .Select(parts => $"{parts[0]}\t-{parts[1]}"));
        // Parakeet writes names with a capital, so the list must match.
        var hotwords = Path.Combine(folder, "hotwords.txt");
        File.WriteAllLines(hotwords, callsigns.Select(c => char.ToUpperInvariant(c[0]) + c[1..]));

        var model = Parakeet(folder);
        model.ModelingUnit = "bpe";
        model.BpeVocab = vocabulary;
        return new OfflineEngine(name, model, options.Threads, hotwords, options.Bias);
    }

    private static OfflineModelConfig Whisper(string folder)
    {
        var model = new OfflineModelConfig { Tokens = Path.Combine(folder, "small.en-tokens.txt") };
        model.Whisper.Encoder = Path.Combine(folder, "small.en-encoder.int8.onnx");
        model.Whisper.Decoder = Path.Combine(folder, "small.en-decoder.int8.onnx");
        model.Whisper.Language = "en";
        model.Whisper.Task = "transcribe";
        return model;
    }

    /// <summary>Models that need the whole call before they can transcribe it.</summary>
    private sealed class OfflineEngine : IEngine
    {
        private readonly OfflineRecognizer _recognizer;

        public OfflineEngine(string name, OfflineModelConfig model, int threads, string? hotwords = null, float bias = 0)
        {
            Name = name;
            model.NumThreads = threads;
            model.Provider = "cpu";
            var config = new OfflineRecognizerConfig { ModelConfig = model, DecodingMethod = "greedy_search" };
            if (hotwords is not null)
            {
                // Only beam search supports biasing.
                config.DecodingMethod = "modified_beam_search";
                config.MaxActivePaths = 4;
                config.HotwordsFile = hotwords;
                config.HotwordsScore = bias;
            }
            _recognizer = new OfflineRecognizer(config);
        }

        public string Name { get; }

        public string Transcribe(float[] audio)
        {
            using var stream = _recognizer.CreateStream();
            // Radio calls are fast and full of digits, so Whisper's default token limit can cut them short.
            if (Name == "whisper") stream.SetOption("max_tokens_per_second", "20");
            stream.AcceptWaveform(16_000, audio);
            _recognizer.Decode(stream);
            return stream.Result.Text.Trim();
        }

        public void Dispose() => _recognizer.Dispose();
    }

    /// <summary>
    /// A model that could caption while someone is still talking.
    /// The spike runs it on finished calls, so its accuracy can be compared fairly.
    /// </summary>
    private sealed class StreamingEngine : IEngine
    {
        private readonly OnlineRecognizer _recognizer;

        public StreamingEngine(string folder, int threads)
        {
            const string suffix = "epoch-99-avg-1-chunk-16-left-128";
            var config = new OnlineRecognizerConfig { DecodingMethod = "modified_beam_search", MaxActivePaths = 4 };
            config.ModelConfig.Tokens = Path.Combine(folder, "tokens.txt");
            config.ModelConfig.Transducer.Encoder = Path.Combine(folder, $"encoder-{suffix}.int8.onnx");
            config.ModelConfig.Transducer.Decoder = Path.Combine(folder, $"decoder-{suffix}.onnx");
            config.ModelConfig.Transducer.Joiner = Path.Combine(folder, $"joiner-{suffix}.int8.onnx");
            config.ModelConfig.NumThreads = threads;
            config.ModelConfig.Provider = "cpu";
            _recognizer = new OnlineRecognizer(config);
        }

        public string Name => "zipformer";

        public string Transcribe(float[] audio)
        {
            using var stream = _recognizer.CreateStream();
            stream.AcceptWaveform(16_000, new float[4_800]);
            stream.AcceptWaveform(16_000, audio);
            stream.AcceptWaveform(16_000, new float[9_600]);
            stream.InputFinished();
            while (_recognizer.IsReady(stream)) _recognizer.Decode(stream);
            return _recognizer.GetResult(stream).Text.Trim();
        }

        public void Dispose() => _recognizer.Dispose();
    }
}
