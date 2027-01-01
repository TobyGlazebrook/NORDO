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
    private const uint StreamFlags = 0x0002_0000  // LOOPBACK
                                   | 0x0004_0000  // EVENTCALLBACK
                                   | 0x8000_0000; // AUTOCONVERTPCM
    private const uint BufferFlagSilent = 0x2;

    // After this long without packets we feed silence, so a call that ends as the stream stops still gets captioned.
    private const int StallMs = 200;

    private readonly IAudioClient _client;
    private readonly IAudioCaptureClient _capture;
    private readonly AutoResetEvent _ready = new(false);

    public ProcessLoopback(int processId)
    {
        _client = Activate(processId);

        var format = new WaveFormat
        {
            Tag = 1,
            Channels = 2,
            SampleRate = SampleRate,
            BitsPerSample = 16,
            BlockAlign = 4,
            BytesPerSecond = SampleRate * 4,
        };
        Check(_client.Initialize(0, StreamFlags, 0, 0, ref format, IntPtr.Zero), "initialise the capture stream");
        Check(_client.SetEventHandle(_ready.SafeWaitHandle.DangerousGetHandle()), "set the capture event");

        var iid = typeof(IAudioCaptureClient).GUID;
        Check(_client.GetService(ref iid, out var service), "open the capture service");
        _capture = (IAudioCaptureClient)service;
    }

    /// <summary>Blocks until cancelled, passing interleaved stereo samples to <paramref name="onAudio"/>.</summary>
    public void Run(Action<short[]> onAudio, CancellationToken ct)
    {
        Check(_client.Start(), "start capture");
        var sinceAudio = Stopwatch.StartNew();
        try
        {
            while (!ct.IsCancellationRequested)
            {
                _ready.WaitOne(StallMs / 2);

                var gotAudio = false;
                Check(_capture.GetNextPacketSize(out var frames), "read the packet size");
                while (frames > 0)
                {
                    Check(_capture.GetBuffer(out var data, out frames, out var flags, out _, out _), "read audio");
                    var samples = new short[frames * 2];
                    if ((flags & BufferFlagSilent) == 0)
                        Marshal.Copy(data, samples, 0, samples.Length);
                    Check(_capture.ReleaseBuffer(frames), "release audio");
                    onAudio(samples);
                    gotAudio = true;
                    Check(_capture.GetNextPacketSize(out frames), "read the packet size");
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

    private static IAudioClient Activate(int processId)
    {
        var parameters = new ActivationParams { ActivationType = 1, ProcessId = (uint)processId, Mode = 0 };
        var size = Marshal.SizeOf<ActivationParams>();
        var blob = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(parameters, blob, false);
            var variant = new BlobVariant { Type = 65 /* VT_BLOB */, Size = (uint)size, Data = blob };
            var handler = new CompletionHandler();
            var iid = typeof(IAudioClient).GUID;
            Check(ActivateAudioInterfaceAsync(VirtualDevice, ref iid, ref variant, handler, out var operation),
                "request process loopback");

            if (!handler.Done.Wait(TimeSpan.FromSeconds(10)))
                throw new TimeoutException("Windows did not answer the loopback request within 10 seconds.");

            Check(operation.GetActivateResult(out var result, out var client), "read the activation result");
            Check(result, "activate process loopback");
            return (IAudioClient)client;
        }
        finally
        {
            Marshal.FreeHGlobal(blob);
        }
    }

    private static void Check(int hr, string action)
    {
        if (hr < 0)
            throw new InvalidOperationException($"Could not {action} (0x{hr:X8}).", Marshal.GetExceptionForHR(hr));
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

    /// <summary>WAVEFORMATEX, which is packed to 2 bytes (18 bytes in total).</summary>
    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    private struct WaveFormat
    {
        public ushort Tag;
        public ushort Channels;
        public uint SampleRate;
        public uint BytesPerSecond;
        public ushort BlockAlign;
        public ushort BitsPerSample;
        public ushort ExtraSize;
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

    // Method order must match audioclient.h, including the methods we never call.
    [ComImport, Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioClient
    {
        [PreserveSig] int Initialize(int shareMode, uint flags, long bufferDuration, long periodicity, ref WaveFormat format, IntPtr session);
        [PreserveSig] int GetBufferSize(out uint frames);
        [PreserveSig] int GetStreamLatency(out long latency);
        [PreserveSig] int GetCurrentPadding(out uint frames);
        [PreserveSig] int IsFormatSupported(int shareMode, IntPtr format, out IntPtr closest);
        [PreserveSig] int GetMixFormat(out IntPtr format);
        [PreserveSig] int GetDevicePeriod(out long defaultPeriod, out long minimumPeriod);
        [PreserveSig] int Start();
        [PreserveSig] int Stop();
        [PreserveSig] int Reset();
        [PreserveSig] int SetEventHandle(IntPtr handle);
        [PreserveSig] int GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object service);
    }

    [ComImport, Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioCaptureClient
    {
        [PreserveSig] int GetBuffer(out IntPtr data, out uint frames, out uint flags, out ulong devicePosition, out ulong qpcPosition);
        [PreserveSig] int ReleaseBuffer(uint frames);
        [PreserveSig] int GetNextPacketSize(out uint frames);
    }
}
