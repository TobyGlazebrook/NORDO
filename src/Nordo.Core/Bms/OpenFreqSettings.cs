// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Text.Json;
using Nordo.Core.Radio;

namespace Nordo.Core.Bms;

/// <summary>Reads how OpenFreq places its radios. Its own settings screen is the place to change them.</summary>
public static class OpenFreqSettings
{
    public const string ProcessName = "OpenFreq.Client";

    /// <summary>How to add the link that NordoBMS uses.</summary>
    public const string LinkPage = "https://github.com/TobyGlazebrook/NORDO/blob/main/integrations/openfreq/README.md";
    private const string FileName = "OpenFreq.Client.json";

    // OpenFreq pans from -100 to 100. At 80 the other ear is already 16 dB quieter, which is plenty.
    private const int FarEnough = 80;

    /// <param name="programFolder">Where OpenFreq is running from. It keeps its settings beside itself.</param>
    public static StereoLayout ReadLayout(string? programFolder)
    {
        if (programFolder is null) return StereoLayout.Mixed;
        try
        {
            return Layout(File.ReadAllText(Path.Combine(programFolder, FileName)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return StereoLayout.Mixed;
        }
    }

    internal static StereoLayout Layout(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var (first, second) = (Find(document.RootElement, "BmsRadio1Pan"), Find(document.RootElement, "BmsRadio2Pan"));
            // Guard shares Radio 1's side, so a call in both ears isn't Guard here.
            if (first <= -FarEnough && second >= FarEnough) return new StereoLayout(true, CentredIsGuard: false);
            if (first >= FarEnough && second <= -FarEnough) return new StereoLayout(true, Swapped: true, CentredIsGuard: false);
        }
        catch (JsonException) { }
        return StereoLayout.Mixed;
    }

    private static int? Find(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object) return null;
        foreach (var property in element.EnumerateObject())
        {
            if (property.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && property.Value.TryGetInt32(out var value)) return value;
            if (Find(property.Value, name) is { } nested) return nested;
        }
        return null;
    }
}
