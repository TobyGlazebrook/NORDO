// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Nordo.Core.Audio;

/// <summary>
/// Undoes partial left/right separation, such as IVC's "offset = 2", which also plays each radio quietly in the other ear.
/// If left = UHF + leak x VHF and right = VHF + leak x UHF, each radio can be worked out exactly.
/// The pilot's radio volumes don't matter, because the leak is relative to each radio's own level.
/// </summary>
/// <param name="decibels">How much quieter a call is in the wrong ear. Must be above 0.</param>
internal sealed class LeakRemover(double decibels)
{
    private readonly double _leak = Math.Pow(10, -decibels / 20);

    /// <param name="stereo">Interleaved left and right samples. Not changed.</param>
    public short[] Process(short[] stereo)
    {
        var scale = 1 / (1 - _leak * _leak);
        var result = new short[stereo.Length];
        for (var i = 0; i + 1 < stereo.Length; i += 2)
        {
            result[i] = Clamp(scale * (stereo[i] - _leak * stereo[i + 1]));
            result[i + 1] = Clamp(scale * (stereo[i + 1] - _leak * stereo[i]));
        }
        return result;
    }

    private static short Clamp(double value) => (short)Math.Clamp(Math.Round(value), short.MinValue, short.MaxValue);
}
