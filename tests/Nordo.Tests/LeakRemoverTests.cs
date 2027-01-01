// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nordo.Core.Audio;
using Xunit;

namespace Nordo.Tests;

public class LeakRemoverTests
{
    [Fact]
    public void Recovers_both_radios_when_they_talk_at_once()
    {
        const double decibels = 5;
        var leak = Math.Pow(10, -decibels / 20);
        var random = new Random(1);
        var mixed = new short[2000];
        var original = new short[2000];
        for (var i = 0; i < mixed.Length; i += 2)
        {
            // VHF is much quieter, as if its volume knob were turned down.
            int uhf = random.Next(-15000, 15000), vhf = random.Next(-1500, 1500);
            (original[i], original[i + 1]) = ((short)uhf, (short)vhf);
            mixed[i] = (short)Math.Round(uhf + leak * vhf);
            mixed[i + 1] = (short)Math.Round(vhf + leak * uhf);
        }

        var result = new LeakRemover(decibels).Process(mixed);

        for (var i = 0; i < result.Length; i++) Assert.InRange(result[i] - original[i], -2, 2);
    }

    [Fact]
    public void Keeps_a_guard_call_equal_in_both_ears()
    {
        var result = new LeakRemover(5).Process([1000, 1000, -400, -400]);

        Assert.Equal(result[0], result[1]);
        Assert.Equal(result[2], result[3]);
        Assert.NotEqual(0, result[0]);
    }
}
