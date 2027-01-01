// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Diagnostics;
using System.Security.Cryptography;

namespace Nordo.Core.Speech;

/// <param name="Step">What is happening, in words the user can read.</param>
/// <param name="Fraction">From 0 to 1, or null when it can't be measured.</param>
public sealed record DownloadProgress(string Step, double? Fraction);

/// <summary>Downloads the speech models once, checks them, and keeps them outside the app's own folder so updates don't lose them.</summary>
public sealed class ModelStore(string root, HttpClient http)
{
    private const string Source = "https://github.com/k2-fsa/sherpa-onnx/releases/download/asr-models/";
    private const string ParakeetName = "sherpa-onnx-nemo-parakeet-tdt-0.6b-v2-int8";

    // Anything that doesn't match exactly is rejected, whether damaged or changed at the source.
    private static readonly (string Name, string Sha256) VadFile =
        ("silero_vad.onnx", "9e2449e1087496d8d4caba907f23e0bd3f78d91fa552479bb9c23ac09cbb1fd6");
    private static readonly (string Name, string Sha256) ParakeetFile =
        (ParakeetName + ".tar.bz2", "32138e576b4f074155bb3c51f3a7c242c741948b5fce2c6e670cfbf43ccd4775");

    public const int DownloadMegabytes = 483;

    public string Vad => Path.Combine(root, VadFile.Name);
    public string Parakeet => Path.Combine(root, ParakeetName);
    private string Marker => Path.Combine(Parakeet, ".complete");

    public bool Ready => File.Exists(Vad) && File.Exists(Marker);

    public async Task EnsureAsync(IProgress<DownloadProgress> progress, CancellationToken ct)
    {
        Directory.CreateDirectory(root);
        if (!File.Exists(Vad)) await DownloadAsync(VadFile, progress, ct);
        if (File.Exists(Marker)) return;

        var archive = Path.Combine(root, ParakeetFile.Name);
        // A finished download whose unpacking was interrupted is still good.
        if (!File.Exists(archive)) await DownloadAsync(ParakeetFile, progress, ct);
        progress.Report(new DownloadProgress("Unpacking the speech model. This can take a few minutes.", null));
        await UnpackAsync(archive, ct);
        // Written last, so an interrupted unpack is repeated.
        await File.WriteAllTextAsync(Marker, "", ct);
        File.Delete(archive);
    }

    private async Task DownloadAsync((string Name, string Sha256) file, IProgress<DownloadProgress> progress, CancellationToken ct)
    {
        using var response = await http.GetAsync(Source + file.Name, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        var total = response.Content.Headers.ContentLength;
        var target = Path.Combine(root, file.Name);
        var partial = target + ".partial";

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using (var input = await response.Content.ReadAsStreamAsync(ct))
        await using (var output = File.Create(partial))
        {
            var buffer = new byte[1 << 20];
            long done = 0, reported = 0;
            int read;
            while ((read = await input.ReadAsync(buffer, ct)) > 0)
            {
                hash.AppendData(buffer, 0, read);
                await output.WriteAsync(buffer.AsMemory(0, read), ct);
                done += read;
                if (done - reported < 2_000_000) continue;
                reported = done;
                progress.Report(new DownloadProgress(
                    $"Downloading the speech model: {done / 1_000_000} of {total / 1_000_000} MB", (double?)done / total));
            }
        }

        if (!Convert.ToHexStringLower(hash.GetHashAndReset()).Equals(file.Sha256, StringComparison.Ordinal))
        {
            File.Delete(partial);
            throw new InvalidDataException("The download was damaged or incomplete. Please try again.");
        }
        File.Move(partial, target, overwrite: true);
    }

    private async Task UnpackAsync(string archive, CancellationToken ct)
    {
        // Name the Windows tar in full: Git for Windows puts another one on the PATH that misreads "C:\".
        var tar = OperatingSystem.IsWindows() ? Path.Combine(Environment.SystemDirectory, "tar.exe") : "tar";
        var start = new ProcessStartInfo(tar) { WorkingDirectory = root, CreateNoWindow = true, UseShellExecute = false };
        start.ArgumentList.Add("-xf");
        start.ArgumentList.Add(Path.GetFileName(archive));
        using var process = Process.Start(start) ?? throw new IOException("Windows could not unpack the speech model.");
        try
        {
            await process.WaitForExitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            process.Kill();
            throw;
        }
        if (process.ExitCode == 0) return;
        File.Delete(archive);
        throw new IOException("The speech model could not be unpacked. Check there are 2 GB free, then try again.");
    }
}
