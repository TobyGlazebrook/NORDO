// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Nordo.Core.Audio;

/// <summary>
/// Captures what one process (and its children) plays, using WASAPI process loopback.
/// Follows Microsoft's ApplicationLoopback sample. Output is 48 kHz stereo 16-bit PCM.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class ProcessLoopback : IAudioSource
{
    public const int SampleRate = 48_000;

    private const string VirtualDevice = @"VAD\Process_Loopback";
    private const uint StreamFlags = Wasapi.Loopback | Wasapi.EventCallback | Wasapi.ConvertFormat;

    // After this long without packets we feed silence, so a call that ends as the stream stops still gets captioned.
    private const int StallMs = 200;

    private readonly Wasapi.IAudioClient _client;
    private readonly Wasapi.IAudioCaptureClient _capture;
    private readonly AutoResetEvent _ready = new(false);

    public ProcessLoopback(int processId)
    {
        _client = Activate(processId);

        var format = Wasapi.Pcm(SampleRate, channels: 2);
        Wasapi.Check(_client.Initialize(0, StreamFlags, 0, 0, ref format, IntPtr.Zero), "initialise the capture stream");
        Wasapi.Check(_client.SetEventHandle(_ready.SafeWaitHandle.DangerousGetHandle()), "set the capture event");

        _capture = Wasapi.Service<Wasapi.IAudioCaptureClient>(_client, "open the capture service");
    }

    /// <summary>Blocks until cancelled, passing interleaved stereo samples to <paramref name="onAudio"/>.</summary>
    public void Run(Action<short[]> onAudio, CancellationToken ct)
    {
        Wasapi.Check(_client.Start(), "start capture");
        var sinceAudio = Stopwatch.StartNew();
        try
        {
            while (!ct.IsCancellationRequested)
            {
                _ready.WaitOne(StallMs / 2);

                var gotAudio = false;
                Wasapi.Check(_capture.GetNextPacketSize(out var frames), "read the packet size");
                while (frames > 0)
                {
                    Wasapi.Check(_capture.GetBuffer(out var data, out frames, out var flags, out _, out _), "read audio");
                    var samples = new short[frames * 2];
                    if ((flags & Wasapi.SilentBuffer) == 0)
                        Marshal.Copy(data, samples, 0, samples.Length);
                    Wasapi.Check(_capture.ReleaseBuffer(frames), "release audio");
                    onAudio(samples);
                    gotAudio = true;
                    Wasapi.Check(_capture.GetNextPacketSize(out frames), "read the packet size");
                }

                if (gotAudio)
                {
                    sinceAudio.Restart();
                }
                else if (sinceAudio.ElapsedMilliseconds >= StallMs)
                {
                    onAudio(new short[sinceAudio.ElapsedMilliseconds * SampleRate / 1000 * 2]);
                    sinceAudio.Restart();
                }
            }
        }
        finally
        {
            _client.Stop();
        }
    }

    public void Dispose()
    {
        Marshal.ReleaseComObject(_capture);
        Marshal.ReleaseComObject(_client);
        _ready.Dispose();
    }

    private static Wasapi.IAudioClient Activate(int processId)
    {
        var parameters = new ActivationParams { ActivationType = 1, ProcessId = (uint)processId, Mode = 0 };
        var size = Marshal.SizeOf<ActivationParams>();
        var blob = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(parameters, blob, false);
            var variant = new BlobVariant { Type = 65 /* VT_BLOB */, Size = (uint)size, Data = blob };
            var handler = new CompletionHandler();
            var iid = typeof(Wasapi.IAudioClient).GUID;
            Wasapi.Check(ActivateAudioInterfaceAsync(VirtualDevice, ref iid, ref variant, handler, out var operation),
                "request process loopback");

            if (!handler.Done.Wait(TimeSpan.FromSeconds(10)))
                throw new TimeoutException("Windows did not answer the loopback request within 10 seconds.");

            Wasapi.Check(operation.GetActivateResult(out var result, out var client), "read the activation result");
            Wasapi.Check(result, "activate process loopback");
            return (Wasapi.IAudioClient)client;
        }
        finally
        {
            Marshal.FreeHGlobal(blob);
        }
    }

    [ComVisible(true)]
    private sealed class CompletionHandler : IActivateAudioInterfaceCompletionHandler, IAgileObject
    {
        public ManualResetEventSlim Done { get; } = new(false);

        public int ActivateCompleted(IActivateAudioInterfaceAsyncOperation operation)
        {
            Done.Set();
            return 0;
        }
    }

    [DllImport("Mmdevapi.dll", ExactSpelling = true)]
    private static extern int ActivateAudioInterfaceAsync(
        [MarshalAs(UnmanagedType.LPWStr)] string deviceInterfacePath,
        ref Guid riid,
        ref BlobVariant activationParams,
        IActivateAudioInterfaceCompletionHandler completionHandler,
        out IActivateAudioInterfaceAsyncOperation operation);

    [StructLayout(LayoutKind.Sequential)]
    private struct ActivationParams
    {
        public int ActivationType; // 1 = process loopback
        public uint ProcessId;
        public int Mode;           // 0 = include the process tree
    }

    /// <summary>A PROPVARIANT holding a BLOB.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct BlobVariant
    {
        public ushort Type;
        public ushort Reserved1;
        public ushort Reserved2;
        public ushort Reserved3;
        public uint Size;
        public IntPtr Data;
    }

    [ComImport, Guid("94EA2B94-E9CC-49E0-C0FF-EE64CA8F5B90"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAgileObject;

    [ComImport, Guid("41D949AB-9862-444A-80F6-C261334DA5EB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IActivateAudioInterfaceCompletionHandler
    {
        [PreserveSig] int ActivateCompleted(IActivateAudioInterfaceAsyncOperation operation);
    }

    [ComImport, Guid("72A22D78-CDE4-431D-B8CC-843A71199B6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IActivateAudioInterfaceAsyncOperation
    {
        [PreserveSig] int GetActivateResult(out int result, [MarshalAs(UnmanagedType.IUnknown)] out object client);
    }
}
