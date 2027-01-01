// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Text.Json;
using System.Text.Json.Serialization;
using Nordo.Core.Bms;
using Nordo.Core.Replies;

namespace Nordo.Core.Setup;

public enum VoiceClient { Ivc, OpenFreq, Other, Device, Srs }

public sealed record OverlaySettings
{
    public const double MinWidth = 300;
    public const double MaxWidth = 2000;

    /// <summary>In screen pixels. Null until the user has placed it.</summary>
    public int? X { get; init; }
    public int? Y { get; init; }
    public double Width { get; init; } = 620;
    public double FontSize { get; init; } = 22;
    /// <summary>How solid the background is, from 0 to 1. The text is always solid.</summary>
    public double Opacity { get; init; } = 0.75;
    public int SecondsVisible { get; init; } = 12;
    public int MaxLines { get; init; } = 5;
}

/// <summary>Everything the user can choose. One file, so it's easy to back up and share.</summary>
/// <summary>
/// Everything here is for the game being played now. What differs between games waits in <see cref="OtherGames"/>
/// until <see cref="For"/> brings it back, so the rest of the app needn't know that there are others.
/// </summary>
public sealed record Settings
{
    public const int CurrentVersion = 1;

    public int Version { get; init; } = CurrentVersion;
    public bool SetupComplete { get; init; }
    public string? BmsFolder { get; init; }
    public VoiceClient VoiceClient { get; init; } = VoiceClient.OpenFreq;
    public string OpenFreqProcess { get; init; } = OpenFreqSettings.ProcessName;
    /// <summary>The program to listen to when the voice client is <see cref="VoiceClient.Other"/>.</summary>
    public string OtherProcess { get; init; } = "";
    /// <summary>The playback device to listen to when the voice client is <see cref="VoiceClient.Device"/>.</summary>
    public string ListenDevice { get; init; } = "";
    /// <summary>The "offset" line Nordo replaced in IVC's settings. Empty if there wasn't one; null if nothing was changed.</summary>
    public string? IvcOriginalOffset { get; init; }
    /// <summary>The microphone Nordo chose in IVC, or null if nothing was changed.</summary>
    public IvcChange? IvcMicrophone { get; init; }
    public bool UseBriefing { get; init; } = true;
    /// <summary>Overrides the callsign in the briefing.</summary>
    public string OwnCallsign { get; init; } = "";
    public IReadOnlyList<string> Callsigns { get; init; } = [];
    /// <summary>Off until real flights show that it helps more than it misleads.</summary>
    public bool FixCallsigns { get; init; }
    public IReadOnlyList<string> UrgentWords { get; init; } = ["break", "missile", "defending", "defensive", "mayday", "eject", "abort"];
    public bool ShowPartial { get; init; } = true;
    /// <summary>Also show captions as a web page on this PC, for VR.</summary>
    public bool CaptionPage { get; init; }
    public int Threads { get; init; } = 2;
    public OverlaySettings Overlay { get; init; } = new();
    public ReplySettings Replies { get; init; } = new();
    public IReadOnlyDictionary<Game, GameSettings> OtherGames { get; init; } = new Dictionary<Game, GameSettings>();

    /// <summary>The game being played, or the last one that was.</summary>
    [JsonIgnore]
    public Game Game => Setup.Games.Of(VoiceClient);

    /// <summary>Every game the pilot plays.</summary>
    [JsonIgnore]
    public IReadOnlyList<Game> Games => Enum.GetValues<Game>().Where(g => g == Game || OtherGames.GetValueOrDefault(g) is { Plays: true }).ToList();

    /// <summary>The same settings with another game being played.</summary>
    public Settings For(Game game)
    {
        if (game == Game) return this;
        // A game that's new starts with the same buttons and place on screen, but never another game's callsigns.
        var next = OtherGames.GetValueOrDefault(game) ?? new GameSettings { VoiceClient = DefaultClient(game), Binds = Replies.Binds, OverlayX = Overlay.X, OverlayY = Overlay.Y };
        var others = new Dictionary<Game, GameSettings>(OtherGames)
        {
            [Game] = new()
            {
                VoiceClient = VoiceClient, OwnCallsign = OwnCallsign, Callsigns = Callsigns, Binds = Replies.Binds,
                OverlayX = Overlay.X, OverlayY = Overlay.Y,
            },
        };
        others.Remove(game);
        return this with
        {
            VoiceClient = next.VoiceClient,
            OwnCallsign = next.OwnCallsign,
            Callsigns = next.Callsigns,
            Replies = Replies with { Binds = next.Binds },
            Overlay = Overlay with { X = next.OverlayX, Y = next.OverlayY },
            OtherGames = others,
        };
    }

    /// <summary>Changes one game's settings without changing which is being played.</summary>
    public Settings With(Game game, Func<Settings, Settings> change) => game == Game ? change(this) : change(For(game)).For(Game);

    /// <param name="clients">The voice app for each game the pilot plays. There must be one.</param>
    public Settings Playing(IReadOnlyDictionary<Game, VoiceClient> clients)
    {
        var settings = clients.ContainsKey(Game) ? this : For(clients.Keys.Min());
        foreach (var (game, client) in clients) settings = settings.With(game, s => s with { VoiceClient = client });
        return settings with { OtherGames = settings.OtherGames.ToDictionary(g => g.Key, g => g.Value with { Plays = clients.ContainsKey(g.Key) }) };
    }

    private static VoiceClient DefaultClient(Game game) => game switch { Game.Bms => VoiceClient.OpenFreq, Game.Dcs => VoiceClient.Srs, _ => VoiceClient.Other };

    /// <summary>Without what could name anyone: callsigns, phrases and sound devices.</summary>
    public Settings ForDiagnostics() => this with
    {
        OwnCallsign = "",
        Callsigns = [],
        ListenDevice = ListenDevice.Length > 0 ? "(left out)" : "",
        Replies = Replies with { Phrases = new PhraseSet([]), Binds = WithoutPhrases(Replies.Binds) },
        OtherGames = OtherGames.ToDictionary(g => g.Key, g => g.Value with { OwnCallsign = "", Callsigns = [], Binds = WithoutPhrases(g.Value.Binds) }),
    };

    private static IReadOnlyList<Bind> WithoutPhrases(IReadOnlyList<Bind> binds) => binds.Where(b => b.Phrase is null).ToList();

    public string ProcessName => VoiceClient switch
    {
        VoiceClient.Ivc => "IVC Client",
        VoiceClient.OpenFreq => OpenFreqProcess,
        VoiceClient.Other => OtherProcess,
        VoiceClient.Srs => VoiceApp.Srs,
        _ => "",
    };

    /// <summary>What to call the voice client on screen.</summary>
    [JsonIgnore]
    public string ClientName => VoiceClient == VoiceClient.Device ? ListenDevice : VoiceApp.For(ProcessName).Name;

    /// <summary>False for other voice apps and sound devices, which have no briefing or transmit key that NordoBMS knows about.</summary>
    [JsonIgnore]
    public bool UsesBms => VoiceClient is VoiceClient.Ivc or VoiceClient.OpenFreq;

    /// <summary>Whether calls can be labelled with their radio.</summary>
    [JsonIgnore]
    public bool ShowsRadios => UsesBms || VoiceClient == VoiceClient.Srs;

    [JsonIgnore]
    public bool BriefingInUse => UsesBms && UseBriefing;

    [JsonIgnore]
    public bool RepliesInUse => CanReply && Replies.Enabled;

    /// <summary>Whether NordoBMS can press this voice client's transmit key, or send to it directly.</summary>
    [JsonIgnore]
    public bool CanReply => UsesBms || VoiceClient == VoiceClient.Srs;

    /// <summary>Brings hand-edited values back into a usable range.</summary>
    public Settings Checked()
    {
        var settings = CheckedNow();
        return settings with { OtherGames = (OtherGames ?? new Dictionary<Game, GameSettings>()).Where(g => g.Key != settings.Game && g.Value is not null).ToDictionary(g => g.Key, g => settings.Checked(g.Key, g.Value)) };
    }

    private GameSettings Checked(Game game, GameSettings its)
    {
        var client = Setup.Games.Of(its.VoiceClient) == game ? its.VoiceClient : DefaultClient(game);
        return its with
        {
            VoiceClient = client,
            // With no name there's nothing to listen to.
            Plays = its.Plays && client switch
            {
                VoiceClient.Other => !string.IsNullOrWhiteSpace(OtherProcess),
                VoiceClient.Device => !string.IsNullOrWhiteSpace(ListenDevice),
                _ => true,
            },
            OwnCallsign = its.OwnCallsign ?? "",
            Callsigns = its.Callsigns ?? [],
            Binds = ReplySettings.Checked(its.Binds),
        };
    }

    private Settings CheckedNow() => this with
    {
        Version = CurrentVersion,
        // With no name there's nothing to listen to.
        VoiceClient = VoiceClient switch
        {
            VoiceClient.Other when string.IsNullOrWhiteSpace(OtherProcess) => DefaultClient(Game.Bms),
            // Before SimpleRadio had a choice of its own, it was picked as another app.
            VoiceClient.Other when OtherProcess.Equals(VoiceApp.Srs, StringComparison.OrdinalIgnoreCase) => VoiceClient.Srs,
            VoiceClient.Device when string.IsNullOrWhiteSpace(ListenDevice) => DefaultClient(Game.Bms),
            _ => VoiceClient,
        },
        OtherProcess = OtherProcess ?? "",
        ListenDevice = ListenDevice ?? "",
        // Version 0.1.0 guessed the name wrongly.
        OpenFreqProcess = OpenFreqProcess == "OpenFreq" ? OpenFreqSettings.ProcessName : OpenFreqProcess,
        Threads = Math.Clamp(Threads, 1, 8),
        Replies = (Replies ?? new ReplySettings()).Checked(),
        Overlay = Overlay with
        {
            Width = Math.Clamp(Overlay.Width, OverlaySettings.MinWidth, OverlaySettings.MaxWidth),
            FontSize = Math.Clamp(Overlay.FontSize, 12, 60),
            Opacity = Math.Clamp(Overlay.Opacity, 0, 1),
            SecondsVisible = Math.Clamp(Overlay.SecondsVisible, 3, 120),
            MaxLines = Math.Clamp(Overlay.MaxLines, 1, 12),
        },
    };
}

public sealed class SettingsStore(string path)
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public string Path => path;

    /// <summary>Starts afresh if the file is missing or damaged, keeping a copy of a damaged one.</summary>
    public Settings Load()
    {
        if (!File.Exists(path)) return new Settings();
        try
        {
            return (JsonSerializer.Deserialize<Settings>(File.ReadAllText(path), Json) ?? new Settings()).Checked();
        }
        catch (Exception e) when (e is JsonException or NullReferenceException)
        {
            File.Copy(path, path + ".damaged", overwrite: true);
            return new Settings();
        }
    }

    public void Save(Settings settings)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        // Write to one side first, so a crash can't leave half a file.
        var partial = path + ".partial";
        File.WriteAllText(partial, JsonSerializer.Serialize(settings.Checked(), Json));
        File.Move(partial, path, overwrite: true);
    }
}
