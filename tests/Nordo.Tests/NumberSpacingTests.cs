// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nordo.Core.Speech;
using Xunit;

namespace Nordo.Tests;

/// <summary>The pieces and times are what the model really returned for recorded calls.</summary>
public class NumberSpacingTests
{
    [Theory]
    [InlineData(" Bullseye| 1|8|0|2|5", "0|2.48|2.64|2.88|3.28|3.60", "Bullseye 180, 25")]
    [InlineData(" sides| 0|4|5|3|2", "0|1.12|1.36|1.68|2.16|2.56", "sides 045, 32")]
    [InlineData(" size| 0|9|5|4|2", "0|2.72|2.88|3.04|3.36|3.60", "size 095, 42")]
    [InlineData(" I|2|7|0|3|8| 2|1|0|0|0", "0|2.56|2.80|3.12|3.60|3.92|4.40|4.56|4.80|4.88|4.96", "I270, 38 21000")]
    // One number each, so nothing changes.
    [InlineData(" Fox| 3|2|4|,|0|0|0", "0|1.84|2.08|2.32|2.4|2.56|2.64|2.72", "Fox 324,000")]
    [InlineData(" spike| 3|1|5", "0|2.72|2.96|3.20", "spike 315")]
    [InlineData(" angels| 2|1|5|0|0", "0|1|1.2|1.9|2|2.1", "angels 21500")]
    [InlineData(" 9|8|0|2|5", "1|1.2|1.4|1.9|2.1", "98025")]
    [InlineData(" 1|8|0|2|5", "1|1.2|1.4|1.6|2.1", "18025")]
    public void Separates_a_bearing_from_a_range(string pieces, string times, string expected) =>
        Assert.Equal(expected, NumberSpacing.Join(pieces.Split('|'), times.Split('|').Select(double.Parse).ToList()));
}
