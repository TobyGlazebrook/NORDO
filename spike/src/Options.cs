// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Nordo.Spike;

internal sealed record Options
{
    public required string Command { get; init; }
    public string? File { get; set; }
    public string Process { get; set; } = "IVC Client";
    public string Engine { get; set; } = "parakeet";
    public string? Expect { get; set; }
    public string Models { get; set; } = "models";
    public string? Callsigns { get; set; }
    public string? Briefing { get; set; }
    public float Bias { get; set; } = 1.5f;
    /// <summary>How much quieter a call is in the wrong ear, in dB. Null leaves the audio as it is.</summary>
    public double? Leak { get; set; }
    public int Threads { get; set; } = 2;
    public bool Record { get; set; }

    /// <summary>
    /// The callsigns to score and lean towards. A briefing replaces the default list, because unused names cause mistakes.
    /// An explicit --callsigns list is added to it, for people outside the package.
    /// </summary>
    public HashSet<string> LoadCallsigns()
    {
        HashSet<string> names = [];
        if (Briefing is not null) names.UnionWith(Nordo.Spike.Briefing.Load(Briefing).Callsigns);
        if (Briefing is null || Callsigns is not null) names.UnionWith(Score.LoadCallsigns(Callsigns ?? "callsigns.txt"));
        return names;
    }

    /// <returns>Null when the user asked for help or gave no command.</returns>
    public static Options? Parse(string[] args)
    {
        if (args.Length == 0 || args.Any(a => a is "-h" or "--help" or "help")) return null;
        if (args[0] is not ("live" or "file"))
            throw new ArgumentException($"Unknown command '{args[0]}'. Use live or file, or --help.");

        var options = new Options { Command = args[0] };
        for (var i = 1; i < args.Length; i++)
        {
            string Value() => ++i < args.Length ? args[i] : throw new ArgumentException($"{args[i - 1]} needs a value.");
            switch (args[i])
            {
                case "--process": options.Process = Value(); break;
                case "--engine": options.Engine = Value().ToLowerInvariant(); break;
                case "--expect": options.Expect = Value(); break;
                case "--models": options.Models = Value(); break;
                case "--callsigns": options.Callsigns = Value(); break;
                case "--briefing": options.Briefing = Value(); break;
                case "--bias":
                    options.Bias = float.TryParse(Value(), System.Globalization.CultureInfo.InvariantCulture, out var bias)
                                   && float.IsFinite(bias) && bias > 0
                        ? bias : throw new ArgumentException("--bias needs a number above 0.");
                    break;
                case "--leak":
                    options.Leak = double.TryParse(Value(), System.Globalization.CultureInfo.InvariantCulture, out var leak)
                                   && leak is >= 1 and <= 60
                        ? leak : throw new ArgumentException("--leak needs a number from 1 to 60.");
                    break;
                case "--threads":
                    options.Threads = int.TryParse(Value(), out var n) && n > 0
                        ? n : throw new ArgumentException("--threads needs a whole number above 0.");
                    break;
                case "--record": options.Record = true; break;
                case var other when !other.StartsWith('-') && options.Command == "file" && options.File is null:
                    options.File = other; break;
                default: throw new ArgumentException($"Unknown option '{args[i]}'. Use --help.");
            }
        }

        if (options.Command == "file" && options.File is null)
            throw new ArgumentException("The file command needs a WAV file.");
        if (options.Engine != "all" && !Engines.Names.Contains(options.Engine))
            throw new ArgumentException($"Unknown engine '{options.Engine}'. Choose from: {string.Join(", ", Engines.Names)}, all.");
        return options;
    }
}
