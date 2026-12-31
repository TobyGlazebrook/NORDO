// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Xunit;

namespace Nordo.Spike.Tests;

public class ScoreTests
{
    private static readonly HashSet<string> Callsigns = ["viper", "falcon"];

    [Theory]
    [InlineData("twenty one thousand five hundred", "21,500")]
    [InlineData("zero four zero", "040")]
    [InlineData("twenty-five", "25")]
    [InlineData("Viper one one", "viper 11")]
    public void Spoken_and_written_numbers_match(string spoken, string written) =>
        Assert.Equal(Score.KeyWords(written, Callsigns), Score.KeyWords(spoken, Callsigns));

    [Fact]
    public void Counts_right_missed_and_invented_words()
    {
        var result = Score.Compare("viper one two", "falcon viper one nine", Callsigns);

        Assert.Equal(new Score.Tally(1, 1), result.Callsigns);
        Assert.Equal(new Score.Tally(2, 1), result.Digits);
        Assert.Equal(1, result.ExtraCallsigns);
        Assert.Equal(1, result.ExtraDigits);
    }
}
