// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Buffers.Binary;

namespace Nordo.Spike;

/// <summary>Streaming 48 kHz to 16 kHz converter for one channel: low-pass filter, then keep every third sample.</summary>
internal sealed class Downsampler
{
    private const int Factor = 3;
    private const int Taps = 63;
    private static readonly float[] Kernel = BuildKernel();

    private readonly float[] _history = new float[Taps];
    private int _position;
    private int _phase;

    public void Process(ReadOnlySpan<float> input, List<float> output)
    {
        foreach (var sample in input)
        {
            _history[_position] = sample;
            _position = (_position + 1) % Taps;
            if (++_phase < Factor) continue;
            _phase = 0;

            var sum = 0f;
            for (var i = 0; i < Taps; i++)
                sum += Kernel[i] * _history[(_position + i) % Taps];
            output.Add(sum);
        }
    }

    private static float[] BuildKernel()
    {
        const double cutoff = 7_200.0 / 48_000.0;
        var kernel = new float[Taps];
        var total = 0.0;
        for (var i = 0; i < Taps; i++)
        {
            var x = i - (Taps - 1) / 2.0;
            var sinc = x == 0 ? 2 * cutoff : Math.Sin(2 * Math.PI * cutoff * x) / (Math.PI * x);
            var window = 0.54 - 0.46 * Math.Cos(2 * Math.PI * i / (Taps - 1));
            kernel[i] = (float)(sinc * window);
            total += kernel[i];
        }
        for (var i = 0; i < Taps; i++) kernel[i] /= (float)total;
        return kernel;
    }
}

/// <summary>Writes 48 kHz stereo 16-bit WAV files.</summary>
internal sealed class WavWriter : IDisposable
{
    private const int BytesPerSecond = 48_000 * 4;

    private readonly FileStream _file;
    private long _bytes;
    private long _savedBytes;

    public WavWriter(string path)
    {
        _file = File.Create(path);
        WriteHeader();
    }

    public void Write(short[] samples)
    {
        _file.Write(System.Runtime.InteropServices.MemoryMarshal.AsBytes(samples.AsSpan()));
        _bytes += samples.Length * 2;

        // Update the header every second, so closing the window doesn't lose the recording.
        if (_bytes - _savedBytes < BytesPerSecond) return;
        _file.Position = 0;
        WriteHeader();
        _file.Position = _file.Length;
        _file.Flush();
        _savedBytes = _bytes;
    }

    public void Dispose()
    {
        _file.Position = 0;
        WriteHeader();
        _file.Dispose();
    }

    private void WriteHeader()
    {
        using var w = new BinaryWriter(_file, System.Text.Encoding.ASCII, leaveOpen: true);
        w.Write("RIFF"u8); w.Write((uint)(36 + _bytes)); w.Write("WAVE"u8);
        w.Write("fmt "u8); w.Write(16); w.Write((short)1); w.Write((short)2);
        w.Write(48_000); w.Write(48_000 * 4); w.Write((short)4); w.Write((short)16);
        w.Write("data"u8); w.Write((uint)_bytes);
    }
}

internal static class WavReader
{
    /// <summary>Reads a 48 kHz stereo 16-bit WAV, the format this tool records.</summary>
    public static short[] ReadStereo48k(string path)
    {
        var bytes = File.ReadAllBytes(path);
        if (bytes.Length < 12 || !bytes.AsSpan(0, 4).SequenceEqual("RIFF"u8) || !bytes.AsSpan(8, 4).SequenceEqual("WAVE"u8))
            throw new InvalidDataException($"{path} is not a WAV file.");

        var formatOk = false;
        for (var at = 12; at + 8 <= bytes.Length;)
        {
            var id = bytes.AsSpan(at, 4);
            long size = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(at + 4));
            var body = at + 8;
            if (id.SequenceEqual("fmt "u8) && body + 16 <= bytes.Length)
            {
                var f = bytes.AsSpan(body);
                formatOk = BinaryPrimitives.ReadInt16LittleEndian(f[2..]) == 2
                        && BinaryPrimitives.ReadInt32LittleEndian(f[4..]) == 48_000
                        && BinaryPrimitives.ReadInt16LittleEndian(f[14..]) == 16;
            }
            else if (id.SequenceEqual("data"u8))
            {
                if (!formatOk) break;
                var length = (int)Math.Min(size, bytes.Length - body) / 4 * 4;
                var samples = new short[length / 2];
                System.Runtime.InteropServices.MemoryMarshal.Cast<byte, short>(bytes.AsSpan(body, length)).CopyTo(samples);
                return samples;
            }
            var next = body + size + (size & 1);
            if (next > bytes.Length) break;
            at = (int)next;
        }
        throw new InvalidDataException(
            $"{path} must be 48 kHz stereo 16-bit. Convert it with: ffmpeg -i in.wav -ar 48000 -ac 2 -c:a pcm_s16le out.wav");
    }
}
