// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Buffers.Binary;

namespace Nordo.Core.Audio;

public static class WavReader
{
    /// <summary>Reads a 48 kHz stereo 16-bit WAV, the format Nordo captures.</summary>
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
        throw new InvalidDataException($"{path} must be 48 kHz stereo 16-bit.");
    }
}
