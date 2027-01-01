// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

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

    private readonly LoopbackStream _stream;

    public ProcessLoopback(int processId) => _stream = new LoopbackStream(Activate(processId), bufferDuration: 0);

    public void Run(Action<short[]> onAudio, CancellationToken ct) => _stream.Run(onAudio, ct);

    public void Dispose() => _stream.Dispose();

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
