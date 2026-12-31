// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Diagnostics;

namespace Nordo.Spike;

/// <summary>Finds speech models on disk, downloading them from the sherpa-onnx project on first use.</summary>
internal sealed class Models(string root)
{
    private const string Source = "https://github.com/k2-fsa/sherpa-onnx/releases/download/asr-models/";

    private static readonly Dictionary<string, string> Folders = new()
    {
        ["parakeet"] = "sherpa-onnx-nemo-parakeet-tdt-0.6b-v2-int8",
        ["parakeet-biased"] = "sherpa-onnx-nemo-parakeet-tdt-0.6b-v2-int8",
        ["whisper"] = "sherpa-onnx-whisper-small.en",
        ["zipformer"] = "sherpa-onnx-streaming-zipformer-en-2023-06-26",
    };

    public string Vad => Path.Combine(root, "silero_vad.onnx");
    public string Folder(string engine) => Path.Combine(root, Folders[engine]);

    public async Task EnsureAsync(IEnumerable<string> engines, CancellationToken ct)
    {
        Directory.CreateDirectory(root);
        if (!File.Exists(Vad)) await DownloadAsync("silero_vad.onnx", Vad, ct);

        foreach (var engine in engines)
        {
            // The marker is written last, so an interrupted unpack is repeated.
            var marker = Path.Combine(Folder(engine), ".complete");
            if (File.Exists(marker)) continue;

            var name = Folders[engine] + ".tar.bz2";
            var archive = Path.Combine(root, name);
            if (!File.Exists(archive)) await DownloadAsync(name, archive, ct);
            Console.WriteLine($"Unpacking {name}...");
            await UnpackAsync(archive, ct);
            await File.WriteAllTextAsync(marker, "", ct);
            File.Delete(archive);
        }
    }

    private static async Task DownloadAsync(string name, string target, CancellationToken ct)
    {
        using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        using var response = await http.GetAsync(Source + name, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        var total = response.Content.Headers.ContentLength;
        var partial = target + ".partial";

        await using (var input = await response.Content.ReadAsStreamAsync(ct))
        await using (var output = File.Create(partial))
        {
            var buffer = new byte[1 << 20];
            long done = 0, reported = -1;
            int read;
            while ((read = await input.ReadAsync(buffer, ct)) > 0)
            {
                await output.WriteAsync(buffer.AsMemory(0, read), ct);
                done += read;
                var percent = total is > 0 ? done * 100 / total.Value : 0;
                if (percent / 10 == reported) continue;
                reported = percent / 10;
                Console.WriteLine($"Downloading {name}: {percent}% of {total / 1_000_000} MB");
            }
            if (total is { } expected && done != expected)
                throw new IOException($"Download of {name} was cut short. Run the command again.");
        }
        File.Move(partial, target, overwrite: true);
    }

    private async Task UnpackAsync(string archive, CancellationToken ct)
    {
        // Name the Windows tar in full: Git for Windows puts another one on the PATH that misreads "C:\".
        var tar = OperatingSystem.IsWindows() ? Path.Combine(Environment.SystemDirectory, "tar.exe") : "tar";
        var start = new ProcessStartInfo(tar) { WorkingDirectory = root };
        start.ArgumentList.Add("-xf");
        start.ArgumentList.Add(Path.GetFileName(archive));
        using var process = Process.Start(start) ?? throw new IOException("Could not start tar.");
        await process.WaitForExitAsync(ct);
        if (process.ExitCode != 0)
            throw new IOException($"Could not unpack {archive}. Delete it and run the command again.");
    }
}
