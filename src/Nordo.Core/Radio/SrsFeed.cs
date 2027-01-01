// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;

namespace Nordo.Core.Radio;

/// <summary>Someone SimpleRadio is playing at one moment.</summary>
/// <param name="Label">What to show for the radio, such as "R1 251.000".</param>
/// <param name="Speaker">Null if the server hides names.</param>
internal sealed record SrsTransmission(RadioName Radio, string Label, Speaker? Speaker);

/// <summary>The radio the pilot has selected in SimpleRadio, which is the one they'd talk on.</summary>
internal sealed record SrsSelected(string Label, bool CanTransmit, bool Transmitting);

/// <param name="Selected">Null if none is.</param>
internal sealed record SrsReport(IReadOnlyList<SrsTransmission> Heard, SrsSelected? Selected);

/// <summary>
/// Listens to what SimpleRadio (SRS) tells other programs on this PC about five times a second: each radio's
/// frequency, and who it's receiving. It's meant for cockpit panels, so nothing is sent to SRS or its server.
/// </summary>
internal sealed class SrsFeed : IDisposable
{
    public const int Port = 7082;

    private const double Mhz = 1_000_000;
    private const int Intercom = 2, Disabled = 3; // SRS's numbers for how a radio is set.

    private readonly UdpClient _socket;
    private readonly SrsTransmissions _heard;
    private volatile bool _closed;

    private SrsFeed(UdpClient socket, SrsTransmissions heard)
    {
        (_socket, _heard) = (socket, heard);
        // A thread of its own, because each report is timed when it's read, and shared threads can all be busy.
        new Thread(Listen) { IsBackground = true, Name = "SimpleRadio reports", Priority = ThreadPriority.AboveNormal }.Start();
    }

    /// <returns>Null if another program is using the port.</returns>
    public static SrsFeed? TryOpen(SrsTransmissions heard, int port = Port)
    {
        // Only from this PC.
        try { return new SrsFeed(new UdpClient(new IPEndPoint(IPAddress.Loopback, port)), heard); }
        catch (SocketException) { return null; }
    }

    public void Dispose()
    {
        _closed = true;
        _socket.Dispose();
    }

    private void Listen()
    {
        var sender = new IPEndPoint(IPAddress.Any, 0);
        while (true)
        {
            try
            {
                var message = _socket.Receive(ref sender);
                if (Parse(message) is { } now) _heard.Report(Environment.TickCount64, now);
            }
            catch (ObjectDisposedException) { return; }
            catch (SocketException) when (_closed) { return; }
            catch (SocketException) { } // One bad message. The next will be along shortly.
        }
    }

    /// <returns>Null if this isn't a message from SRS.</returns>
    internal static SrsReport? Parse(ReadOnlyMemory<byte> message)
    {
        try
        {
            using var json = JsonDocument.Parse(message);
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object || Find(root, "RadioInfo") is not { ValueKind: JsonValueKind.Object } info
                || Find(info, "radios") is not { ValueKind: JsonValueKind.Array } radios) return null;

            var found = new List<SrsTransmission>();
            // Up to 2.5.0, a list beside the radios says who each is receiving. Its entries are null until first used.
            if (Find(root, "RadioReceivingState") is { ValueKind: JsonValueKind.Array } receiving)
            {
                foreach (var state in receiving.EnumerateArray())
                {
                    if (state.ValueKind != JsonValueKind.Object || !Flag(state, "IsReceiving")) continue;
                    var on = (int)Number(state, "ReceivedOn", -1);
                    if (on < 0 || on >= radios.GetArrayLength()) continue;
                    var name = Text(state, "SentBy");
                    Add(found, on, radios[on], Flag(state, "IsSecondary"), name, name);
                }
                return new SrsReport(found, Selected(root, info, radios, older: true));
            }

            // From 2.5.100, each radio says it itself, and names are in a list of their own.
            var names = Find(root, "TransmitterNames");
            string? Name(string? id) => id is not null && names is { ValueKind: JsonValueKind.Object } list ? Text(list, id) : null;
            for (var i = 0; i < radios.GetArrayLength(); i++)
            {
                var radio = radios[i];
                if (radio.ValueKind != JsonValueKind.Object) continue;
                if (Flag(radio, "IsReceiving") && Text(radio, "ReceivedFrom") is var from) Add(found, i, radio, false, from, Name(from));
                if (Flag(radio, "IsReceivingSecondary") && Text(radio, "ReceivedSecondaryFrom") is var guard) Add(found, i, radio, true, guard, Name(guard));
            }
            return new SrsReport(found, Selected(root, info, radios, older: false));
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException) { return null; }
    }

    private static void Add(List<SrsTransmission> found, int index, JsonElement radio, bool secondary, string? id, string? name)
    {
        if (Mode(radio) == Disabled) return;
        var mhz = Number(radio, secondary ? "secFreq" : "freq", 0) / Mhz;
        var (band, label) = secondary ? (RadioName.Guard, $"R{index} GUARD") : Describe(index, radio, mhz);
        // SRS calls someone with no name "---".
        var speaker = string.IsNullOrWhiteSpace(name) || name == "---" ? null : new Speaker(id ?? name, name.Trim());
        found.Add(new SrsTransmission(band, label, speaker));
    }

    private static (RadioName Band, string Label) Describe(int index, JsonElement radio, double mhz) =>
        index == 0 || Mode(radio) == Intercom ? (RadioName.Unknown, "INTERCOM")
        : IsGuard(mhz) ? (RadioName.Guard, $"R{index} GUARD")
        : (Band(mhz), $"R{index} {mhz.ToString("0.000", CultureInfo.InvariantCulture)}");

    private static SrsSelected? Selected(JsonElement root, JsonElement info, JsonElement radios, bool older)
    {
        var index = (int)Number(info, "selected", -1);
        if (index < 0 || index >= radios.GetArrayLength() || radios[index] is not { ValueKind: JsonValueKind.Object } radio || Mode(radio) == Disabled) return null;
        var mhz = Number(radio, "freq", 0) / Mhz;
        var transmitting = !older ? Flag(radio, "IsSending")
            : Find(root, "RadioSendingState") is { ValueKind: JsonValueKind.Object } sending && Flag(sending, "IsSending") && (int)Number(sending, "SendingOn", -1) == index;
        // SRS gives a radio that's off a frequency of 1 Hz.
        var usable = Mode(radio) == Intercom || mhz * Mhz > 100;
        return new SrsSelected(Describe(index, radio, mhz).Label, usable && !Flag(radio, "rxOnly"), transmitting);
    }

    private static int Mode(JsonElement radio) => (int)Number(radio, "modulation", Disabled);

    private static bool IsGuard(double mhz) => Math.Abs(mhz - 243) < 0.0005 || Math.Abs(mhz - 121.5) < 0.0005;

    private static RadioName Band(double mhz) => mhz switch
    {
        >= 225 and < 400 => RadioName.Uhf,
        >= 30 and < 225 => RadioName.Vhf,
        _ => RadioName.Unknown,
    };

    private static JsonElement? Find(JsonElement from, string name) => from.TryGetProperty(name, out var value) ? value : null;
    private static bool Flag(JsonElement from, string name) => Find(from, name) is { ValueKind: JsonValueKind.True };
    private static string? Text(JsonElement from, string name) => Find(from, name) is { ValueKind: JsonValueKind.String } text ? text.GetString() : null;
    private static double Number(JsonElement from, string name, double otherwise) =>
        Find(from, name) is { ValueKind: JsonValueKind.Number } number ? number.GetDouble() : otherwise;
}
