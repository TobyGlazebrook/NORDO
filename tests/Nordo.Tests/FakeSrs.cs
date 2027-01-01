// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Net;
using System.Net.Sockets;
using System.Text.Json;

namespace Nordo.Tests;

/// <summary>Sends what SimpleRadio tells cockpit panels, in the shape of either its older or newer versions.</summary>
internal sealed class FakeSrs(int port, bool older = false) : IDisposable
{
    private readonly UdpClient _socket = new();

    /// <summary>-1 for none.</summary>
    public int Selected { get; set; } = 1;
    public bool Transmitting { get; set; }

    /// <summary>Reports five times a second, on a thread of its own because the real one doesn't share ours.</summary>
    public static IDisposable Repeat(Action report)
    {
        var stop = new ManualResetEvent(false);
        var thread = new Thread(() => { do report(); while (!stop.WaitOne(200)); }) { IsBackground = true };
        thread.Start();
        return new Repeating(stop, thread);
    }

    private sealed class Repeating(ManualResetEvent stop, Thread thread) : IDisposable
    {
        public void Dispose()
        {
            stop.Set();
            thread.Join();
        }
    }

    /// <param name="receiving">Which radio, on guard or not, from whom. A null name is one the server hides.</param>
    public void Send(params (int Radio, bool Guard, string Id, string? Name)[] receiving) =>
        _socket.Send(Message(older, Selected, Transmitting, receiving), new IPEndPoint(IPAddress.Loopback, port));

    public static byte[] Message(bool older, params (int Radio, bool Guard, string Id, string? Name)[] receiving) => Message(older, 1, false, receiving);

    public static byte[] Message(bool older, int selected, bool transmitting, params (int Radio, bool Guard, string Id, string? Name)[] receiving)
    {
        // The intercom, then a Hornet's two radios. The rest are empty.
        double[] tuned = [100, 251_000_000, 133_000_000, 243_000_000];
        var radios = Enumerable.Range(0, 11).Select(i =>
        {
            var radio = new Dictionary<string, object?>
            {
                ["freq"] = i < tuned.Length ? tuned[i] : 1.0, ["secFreq"] = i is 1 or 2 ? 243_000_000.0 : 1.0,
                ["modulation"] = i == 0 ? 2 : i < tuned.Length ? 0 : 3, ["name"] = $"radio {i}",
            };
            if (i == 3) radio["rxOnly"] = true;
            if (older) return radio;
            radio["IsSending"] = transmitting && i == selected;
            string From(bool guard) => receiving.FirstOrDefault(r => r.Radio == i && r.Guard == guard).Id ?? Guid.Empty.ToString();
            radio["IsReceiving"] = receiving.Any(r => r.Radio == i && !r.Guard);
            radio["ReceivedFrom"] = From(false);
            radio["IsReceivingSecondary"] = receiving.Any(r => r.Radio == i && r.Guard);
            radio["ReceivedSecondaryFrom"] = From(true);
            return radio;
        }).ToList();
        var info = new { radios, unit = "FA-18C_hornet", selected };
        object state = older
            ? new
            {
                RadioInfo = info, RadioSendingState = new { IsSending = transmitting, SendingOn = selected }, ClientCountConnected = 3,
                RadioReceivingState = Enumerable.Range(0, 11).Select(i => receiving.Where(r => r.Radio == i)
                    .Select(r => new { ReceivedOn = i, IsSecondary = r.Guard, SentBy = r.Name ?? "---", IsReceiving = true }).FirstOrDefault()),
            }
            : new { RadioInfo = info, ClientCountConnected = 3, TransmitterNames = receiving.Where(r => r.Name is not null).DistinctBy(r => r.Id).ToDictionary(r => r.Id, r => r.Name) };
        return [.. JsonSerializer.SerializeToUtf8Bytes(state), (byte)'\n'];
    }

    public void Dispose() => _socket.Dispose();
}
