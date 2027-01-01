// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Runtime.InteropServices;
using Nordo.Core.Audio;
using Nordo.Core.Captions;
using Nordo.Core.Radio;
using Nordo.Core.Speech;

namespace Nordo.App.Platform;

/// <param name="Heard">The caption for each radio, or null if nothing was captioned there.</param>
public sealed record CaptureTestResult(string? Uhf, string? Vhf, string? Guard, string? Error = null)
{
    public bool Passed => Uhf is not null && Vhf is not null && Guard is not null;
}

/// <summary>
/// Plays three sample calls and captions them through the real capture path, so a pass means Windows capture,
/// the speech model and radio separation all work. The user never has to hear anything.
/// </summary>
internal static class CaptureTest
{
    private static readonly TimeSpan ClipLength = TimeSpan.FromSeconds(15);

    public static async Task<CaptureTestResult> RunAsync(ModelStore models, int threads, Action<Caption> onCaption, Action<long> onRemoved, CancellationToken ct)
    {
        var heard = new Dictionary<RadioName, string>();
        void Keep(Caption caption)
        {
            if (caption.State == CaptionState.Final) lock (heard) heard[caption.Radio] = caption.Text;
            onCaption(caption);
        }

        try
        {
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
            await Task.Run(() => Capture(models, threads, Keep, onRemoved, stop), ct);
        }
        catch (Exception e) when (e is InvalidOperationException or TimeoutException or IOException or COMException or OperationCanceledException)
        {
            return new CaptureTestResult(null, null, null, e.Message);
        }
        finally
        {
            PlaySound(null, IntPtr.Zero, 0);
        }

        lock (heard)
            return new CaptureTestResult(heard.GetValueOrDefault(RadioName.Uhf), heard.GetValueOrDefault(RadioName.Vhf), heard.GetValueOrDefault(RadioName.Guard));
    }

    private static void Capture(ModelStore models, int threads, Action<Caption> onCaption, Action<long> onRemoved, CancellationTokenSource stop)
    {
        if (!OperatingSystem.IsWindows()) throw new InvalidOperationException("This test needs Windows.");
        using var source = new ProcessLoopback(Environment.ProcessId);
        using var adapter = new GenericAdapter(source, models.Vad, new StereoLayout(true));
        using var pipeline = new CaptionPipeline(new ParakeetRecognizer(models.Parakeet, ["viper", "falcon"], threads),
            new WordMarker("Viper2", ["break", "missile", "defensive"]), showPartial: true, onCaption, onRemoved);
        // 0x20001: play a file, without waiting for it.
        if (!PlaySound(AppPaths.TestCalls, IntPtr.Zero, 0x20001))
            throw new InvalidOperationException("Windows couldn't play the sample. Check that a sound device is connected.");
        stop.CancelAfter(ClipLength);
        adapter.Run(pipeline.Accept, stop.Token);
    }

    [DllImport("winmm.dll", CharSet = CharSet.Unicode, EntryPoint = "PlaySoundW")]
    private static extern bool PlaySound(string? sound, IntPtr module, uint flags);
}
