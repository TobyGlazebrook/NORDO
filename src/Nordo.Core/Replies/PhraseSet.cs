// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Text.Json;

namespace Nordo.Core.Replies;

/// <param name="Text">What is said. It can hold placeholders, such as {callsign}.</param>
/// <param name="Urgent">Sent at once, without waiting for others to finish talking.</param>
public sealed record Phrase(string Text, bool Urgent = false);

public sealed record Layer(string Name, IReadOnlyList<Phrase> Phrases);

/// <summary>The pilot's own phrases, in layers. It can be shared as a file.</summary>
public sealed record PhraseSet(IReadOnlyList<Layer> Layers)
{
    private const int MaxFileBytes = 1_000_000;

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    /// <summary>A first guess at what a wingman says most.</summary>
    public static PhraseSet Starter { get; } = new([
        new Layer("Answers", [new("{callsign}, copy"), new("{callsign}, wilco"), new("{callsign}, unable"), new("Say again"), new("Stand by")]),
        new Layer("Sighting", [new("{callsign}, tally"), new("{callsign}, no joy"), new("{callsign}, visual"), new("{callsign}, blind"), new("{callsign}, contact, bearing {bearing}, {range} miles")]),
        new Layer("Fight", [new("{callsign}, engaged defensive", true), new("Knock it off, knock it off", true)]),
        new Layer("Flight", [new("Two"), new("{callsign}, bingo fuel"), new("{callsign}, fuel {fuel}"), new("{callsign}, bullseye {bullseye}, angels {angels}"), new("{callsign}, R T B")]),
        new Layer("About me", [new("I'm using text to speech, and I can hear you"), new("I'm reading captions, so please keep calls short")]),
    ]);

    public void Write(string path) => File.WriteAllText(path, JsonSerializer.Serialize(this, Json));

    /// <exception cref="InvalidDataException">The file isn't a phrase file. The message says so to the user.</exception>
    public static PhraseSet Read(string path)
    {
        if (new FileInfo(path).Length > MaxFileBytes) throw new InvalidDataException("That file is too big to be a NordoBMS phrase file.");
        PhraseSet? set;
        try { set = JsonSerializer.Deserialize<PhraseSet>(File.ReadAllText(path), Json); }
        catch (JsonException) { set = null; }
        set = set?.Checked();
        return set is { Layers.Count: > 0 } ? set : throw new InvalidDataException("That file isn't a NordoBMS phrase file.");
    }

    /// <summary>Drops empty layers and phrases, which a hand-edited file can hold.</summary>
    public PhraseSet Checked() => new((Layers ?? []).Where(l => !string.IsNullOrWhiteSpace(l?.Name)).Select(l => new Layer(l.Name.Trim(),
        (l.Phrases ?? []).Where(p => !string.IsNullOrWhiteSpace(p?.Text)).Select(p => p with { Text = p.Text.Trim() }).ToList()))
        .Where(l => l.Phrases.Count > 0).ToList());
}
