// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Nordo.Core.Audio;

/// <summary>Recognises a virtual audio cable: whatever is played into one end comes out of a pretend microphone.</summary>
public static class VirtualCable
{
    public const string DownloadPage = "https://vb-audio.com/Cable/";

    /// <param name="chosen">The pilot's choice, if they've made one.</param>
    /// <returns>The end that NordoBMS plays into, or null if there isn't one.</returns>
    public static string? Playback(IEnumerable<string> playbackDevices, string? chosen = null)
    {
        var devices = playbackDevices.ToList();
        if (chosen is not null) return devices.Contains(chosen) ? chosen : null;
        return devices.FirstOrDefault(d => d.StartsWith("CABLE Input", StringComparison.OrdinalIgnoreCase))
            ?? devices.FirstOrDefault(d => d.Contains("Virtual Audio Cable", StringComparison.OrdinalIgnoreCase));
    }

    /// <returns>The end that the voice client should use as its microphone.</returns>
    public static string? Microphone(string playback, IEnumerable<string> recordingDevices)
    {
        var devices = recordingDevices.ToList();
        var other = playback.Replace("Input", "Output", StringComparison.OrdinalIgnoreCase);
        return devices.FirstOrDefault(d => d.Equals(other, StringComparison.OrdinalIgnoreCase))
            ?? devices.FirstOrDefault(d => d.Equals(playback, StringComparison.OrdinalIgnoreCase));
    }
}
