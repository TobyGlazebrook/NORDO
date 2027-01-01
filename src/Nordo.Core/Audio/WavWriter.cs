// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace Nordo.Core.Audio;

/// <summary>Writes 48 kHz stereo 16-bit sound as it arrives. The file can be played even if the app stops partway.</summary>
internal sealed class WavWriter : IDisposable
{
    private const int HeaderBytes = 44;
    private const int BytesPerSecond = 48_000 * 4;

    private readonly FileStream _file;
    private long _headerAt;

    public WavWriter(string path)
    {
        _file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        WriteHeader();
    }

    public void Write(ReadOnlySpan<short> stereo)
    {
        _file.Write(MemoryMarshal.AsBytes(stereo));
        if (_file.Length - _headerAt > BytesPerSecond * 5) WriteHeader();
    }

    public void Dispose()
    {
        try { WriteHeader(); }
        finally { _file.Dispose(); }
    }

    private void WriteHeader()
    {
        var data = (uint)Math.Min(Math.Max(0, _file.Length - HeaderBytes), uint.MaxValue - HeaderBytes);
        var header = new byte[HeaderBytes];
        "RIFF"u8.CopyTo(header);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4), data + HeaderBytes - 8);
        "WAVEfmt "u8.CopyTo(header.AsSpan(8));
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(16), 16);
        BinaryPrimitives.WriteInt16LittleEndian(header.AsSpan(20), 1);
        BinaryPrimitives.WriteInt16LittleEndian(header.AsSpan(22), 2);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(24), 48_000);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(28), BytesPerSecond);
        BinaryPrimitives.WriteInt16LittleEndian(header.AsSpan(32), 4);
        BinaryPrimitives.WriteInt16LittleEndian(header.AsSpan(34), 16);
        "data"u8.CopyTo(header.AsSpan(36));
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(40), data);
        _file.Position = 0;
        _file.Write(header);
        _file.Position = _file.Length;
        _headerAt = _file.Length;
        _file.Flush();
    }
}
