// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Nordo.Core.Replies;

namespace Nordo.Core.Audio;

public enum AudioDirection { Playback, Recording }

/// <summary>
/// A sound device, known by the name Windows shows for it. It's looked up each time it's used, because Windows
/// doesn't let one thread use a device that another kind of thread found.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class AudioDevice : IAudioOutput
{
    private const int SampleRate = 48_000;
    private const int Active = 1;
    private const int AllContexts = 23;
    internal const long HalfSecond = 5_000_000; // In units of 100 nanoseconds.
    private static readonly Guid EnumeratorClass = new("BCDE0395-E52F-467C-8E3D-C4579291692E");

    private readonly AudioDirection _direction;

    private AudioDevice(AudioDirection direction, string name) => (_direction, Name) = (direction, name);

    public string Name { get; }

    private static List<(Wasapi.IMMDevice Device, string Name)> List(AudioDirection direction)
    {
        var enumerator = (Wasapi.IMMDeviceEnumerator)Activator.CreateInstance(Type.GetTypeFromCLSID(EnumeratorClass)!)!;
        Wasapi.Check(enumerator.EnumAudioEndpoints((int)direction, Active, out var devices), "list the sound devices");
        Wasapi.Check(devices.GetCount(out var count), "count the sound devices");
        var found = new List<(Wasapi.IMMDevice, string)>();
        for (uint i = 0; i < count; i++)
            if (devices.Item(i, out var device) >= 0 && FriendlyName(device) is { } name) found.Add((device, name));
        return found;
    }

    public static IReadOnlyList<string> Names(AudioDirection direction)
    {
        return List(direction).Select(d => d.Name).ToList();
    }

    public static AudioDevice? Find(AudioDirection direction, string name)
    {
        return Names(direction).Contains(name) ? new AudioDevice(direction, name) : null;
    }

    public Task PlayAsync(short[] audio, CancellationToken ct) => Task.Run(() =>
    {
        var client = Open();
        try
        {
            Wasapi.Check(client.GetBufferSize(out var size), "read the buffer size");
            var render = Wasapi.Service<Wasapi.IAudioRenderClient>(client, "open the playback service");
            var at = 0;
            var started = false;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                Wasapi.Check(client.GetCurrentPadding(out var waiting), "read the playback position");
                if (at == audio.Length && waiting == 0) break;
                var frames = (int)Math.Min(size - waiting, audio.Length - at);
                if (frames > 0)
                {
                    Wasapi.Check(render.GetBuffer((uint)frames, out var data), "get a playback buffer");
                    Marshal.Copy(audio, at, data, frames);
                    Wasapi.Check(render.ReleaseBuffer((uint)frames, 0), "play audio");
                    at += frames;
                }
                if (!started)
                {
                    Wasapi.Check(client.Start(), "start playing");
                    started = true;
                }
                Thread.Sleep(10);
            }
        }
        finally
        {
            client.Stop();
            Marshal.ReleaseComObject(client);
        }
    }, CancellationToken.None);

    /// <summary>Records until cancelled.</summary>
    /// <returns>48 kHz mono.</returns>
    public Task<short[]> RecordAsync(Action onStarted, CancellationToken ct) => Task.Run(() =>
    {
        var client = Open();
        try
        {
            var capture = Wasapi.Service<Wasapi.IAudioCaptureClient>(client, "open the recording service");
            Wasapi.Check(client.Start(), "start recording");
            onStarted();
            var heard = new List<short>();
            while (!ct.IsCancellationRequested)
            {
                Thread.Sleep(10);
                Wasapi.Check(capture.GetNextPacketSize(out var frames), "read the packet size");
                while (frames > 0)
                {
                    Wasapi.Check(capture.GetBuffer(out var data, out frames, out var flags, out _, out _), "read audio");
                    var samples = new short[frames];
                    if ((flags & Wasapi.SilentBuffer) == 0) Marshal.Copy(data, samples, 0, samples.Length);
                    Wasapi.Check(capture.ReleaseBuffer(frames), "release audio");
                    heard.AddRange(samples);
                    Wasapi.Check(capture.GetNextPacketSize(out frames), "read the packet size");
                }
            }
            return heard.ToArray();
        }
        finally
        {
            client.Stop();
            Marshal.ReleaseComObject(client);
        }
    }, CancellationToken.None);

    private Wasapi.IAudioClient Open()
    {
        var client = Activate(_direction, Name);
        var format = Wasapi.Pcm(SampleRate, channels: 1);
        Wasapi.Check(client.Initialize(0, Wasapi.ConvertFormat | Wasapi.ConvertQuality, HalfSecond, 0, ref format, IntPtr.Zero), "use the sound device");
        return client;
    }

    // These messages reach the log, and a device's name can hold its owner's.
    internal static Wasapi.IAudioClient Activate(AudioDirection direction, string name)
    {
        var iid = typeof(Wasapi.IAudioClient).GUID;
        var device = List(direction).FirstOrDefault(d => d.Name == name).Device ?? throw new InvalidOperationException("The sound device was disconnected.");
        Wasapi.Check(device.Activate(ref iid, AllContexts, IntPtr.Zero, out var service), "open the sound device");
        return (Wasapi.IAudioClient)service;
    }

    private static string? FriendlyName(Wasapi.IMMDevice device)
    {
        if (device.OpenPropertyStore(0, out var store) < 0) return null;
        var key = new Wasapi.PropertyKey { Set = new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), Id = 14 };
        if (store.GetValue(ref key, out var value) < 0) return null;
        try { return value.Type == 31 /* VT_LPWSTR */ ? Marshal.PtrToStringUni(value.Data) : null; }
        finally { Wasapi.PropVariantClear(ref value); }
    }
}
