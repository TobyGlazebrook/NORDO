// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Buffers.Binary;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Nordo.Tests;

/// <summary>Plays OpenFreq's end of the companion link.</summary>
internal sealed class FakeOpenFreq : IAsyncDisposable
{
    public string PipeName { get; } = $"Nordo.Test.{Guid.NewGuid():N}";
    private readonly NamedPipeServerStream _pipe;

    public FakeOpenFreq() => _pipe = new NamedPipeServerStream(PipeName, PipeDirection.InOut, 1,
        PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

    public Task ConnectedAsync() => _pipe.WaitForConnectionAsync();

    public Task StatusAsync(int version = 1, bool uhfOn = true) =>
        WriteAsync('S', JsonSerializer.SerializeToUtf8Bytes(new
        {
            version,
            connected = true,
            radios = new[] { new { radio = "Radio1", khz = 251000, on = uhfOn, gain = 1f }, new { radio = "Radio2", khz = 133000, on = true, gain = 1f } },
        }));

    public Task VoiceAsync(string peer, string? name, string radio, ReadOnlySpan<short> audio) =>
        WriteAsync('A', WithHeader(new { peer, name, khz = radio == "Radio1" ? 251000 : 133000, radio }, MemoryMarshal.AsBytes(audio)));

    /// <summary>In GCI mode, where there are no cockpit radios.</summary>
    public Task GciVoiceAsync(string peer, string name, int khz, ReadOnlySpan<short> audio) =>
        WriteAsync('A', WithHeader(new { peer, name, khz, radio = (string?)null }, MemoryMarshal.AsBytes(audio)));

    public Task TransmittingAsync(params int[] khz) => WriteAsync('T', JsonSerializer.SerializeToUtf8Bytes(new { khz }));

    /// <summary>Someone was received on the channel the pilot is transmitting on.</summary>
    public Task OverlapAsync(string peer, string? name, int khz, int ms) => WriteAsync('O', JsonSerializer.SerializeToUtf8Bytes(new { peer, name, khz, ms }));

    public Task DoneAsync(int id, bool sent) => WriteAsync('D', JsonSerializer.SerializeToUtf8Bytes(new { id, sent }));

    public async Task<(char Type, JsonElement? Header, int Samples)> ReadAsync()
    {
        var prefix = new byte[5];
        await _pipe.ReadExactlyAsync(prefix);
        var payload = new byte[BinaryPrimitives.ReadInt32LittleEndian(prefix) - 1];
        await _pipe.ReadExactlyAsync(payload);
        if (payload.Length == 0) return ((char)prefix[4], null, 0);
        var length = BinaryPrimitives.ReadUInt16LittleEndian(payload);
        return ((char)prefix[4], JsonDocument.Parse(payload.AsMemory(2, length)).RootElement, (payload.Length - 2 - length) / 2);
    }

    public ValueTask DisposeAsync() => _pipe.DisposeAsync();

    private static byte[] WithHeader(object header, ReadOnlySpan<byte> audio)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(header);
        return [(byte)json.Length, (byte)(json.Length >> 8), .. json, .. audio];
    }

    private async Task WriteAsync(char type, byte[] payload)
    {
        await _pipe.WriteAsync(BitConverter.GetBytes(payload.Length + 1));
        await _pipe.WriteAsync(new[] { (byte)type });
        await _pipe.WriteAsync(payload);
    }
}
