// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nordo.Core.Bms;
using Nordo.Core.Setup;
using Xunit;

namespace Nordo.Tests;

public class OpenFreqTests
{
    [Theory]
    [InlineData("""{"BmsRadio1Pan":-100,"BmsRadio2Pan":100}""", true, false)]
    [InlineData("""{"settings":{"bmsRadio1Pan":90,"bmsRadio2Pan":-85}}""", true, true)]
    [InlineData("""{"BmsRadio1Pan":0,"BmsRadio2Pan":0}""", false, false)]
    [InlineData("""{"BmsRadio1Pan":-100,"BmsRadio2Pan":-100}""", false, false)]
    [InlineData("""{}""", false, false)]
    [InlineData("not json", false, false)]
    public void Reads_where_each_radio_plays(string json, bool separated, bool swapped)
    {
        var layout = OpenFreqSettings.Layout(json);
        Assert.Equal((separated, swapped), (layout.Separated, layout.Swapped));
        if (separated) Assert.False(layout.CentredIsGuard);
    }

    [Fact]
    public void Corrects_the_program_name_saved_by_the_first_version() =>
        Assert.Equal("OpenFreq.Client", (new Settings { OpenFreqProcess = "OpenFreq" }).Checked().OpenFreqProcess);
}
