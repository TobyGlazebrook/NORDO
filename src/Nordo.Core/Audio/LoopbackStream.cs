// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Nordo.Core.Audio;

/// <summary>Reads what Windows is playing as 48 kHz stereo 16-bit PCM, from one process or one device.</summary>
[SupportedOSPlatform("windows")]
internal sealed class LoopbackStream : IDisposable
{
    private const uint StreamFlags = Wasapi.Loopback | Wasapi.EventCallback | Wasapi.ConvertFormat;

    // After this long without packets we feed silence, so a call that ends as the stream stops still gets captioned.
    private const int StallMs = 200;

    private readonly Wasapi.IAudioClient _client;
    private readonly Wasapi.IAudioCaptureClient _capture;
    private readonly AutoResetEvent _ready = new(false);

    /// <param name="bufferDuration">In units of 100 nanoseconds. Zero lets Windows choose.</param>
    public LoopbackStream(Wasapi.IAudioClient client, long bufferDuration)
    {
        _client = client;
        var format = Wasapi.Pcm(ProcessLoopback.SampleRate, channels: 2);
        Wasapi.Check(_client.Initialize(0, StreamFlags, bufferDuration, 0, ref format, IntPtr.Zero), "initialise the capture stream");
        Wasapi.Check(_client.SetEventHandle(_ready.SafeWaitHandle.DangerousGetHandle()), "set the capture event");
        _capture = Wasapi.Service<Wasapi.IAudioCaptureClient>(_client, "open the capture service");
    }

    /// <summary>Blocks until cancelled or the device goes away, passing interleaved stereo samples to <paramref name="onAudio"/>.</summary>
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
                var found = _capture.GetNextPacketSize(out var frames);
                if (found is Wasapi.DeviceInvalidated or Wasapi.ResourcesInvalidated) return;
                Wasapi.Check(found, "read the packet size");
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
                    onAudio(new short[sinceAudio.ElapsedMilliseconds * ProcessLoopback.SampleRate / 1000 * 2]);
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
}
