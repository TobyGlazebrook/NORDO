// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Text;
using Nordo.Core.Bms;
using Xunit;

namespace Nordo.Tests;

public class BriefingTests
{
    private static readonly string Sample = Path.Combine(AppContext.BaseDirectory, "briefing.txt");

    [Fact]
    public void Reads_a_real_briefing()
    {
        var briefing = Briefing.Load(Sample);

        Assert.Equal("Mako5", briefing.Flight);
        Assert.Equal("12/31/2026 13:25:16", briefing.Printed);
        // The package, then AWACS and tanker. No airbases, aircraft types or steerpoints.
        Assert.Equal(["mako", "cyborg", "gamble", "sentry", "copper"], briefing.Callsigns);
        Assert.Equal(["mako5", "cyborg3", "gamble6", "sentry6", "copper3"], briefing.Flights);
    }

    [Fact]
    public void Uses_only_the_newest_when_BMS_appends()
    {
        var old = File.ReadAllText(Sample, Encoding.Latin1);
        var next = old.Replace("Mako", "Viper").Replace("Cyborg", "Panther").Replace("13:25:16", "15:00:00");

        var briefing = Briefing.Parse(old + next);

        Assert.Equal("Viper5", briefing.Flight);
        Assert.Equal("12/31/2026 15:00:00", briefing.Printed);
        Assert.Equal(["viper", "panther", "gamble", "sentry", "copper"], briefing.Callsigns);
    }

    [Theory]
    [InlineData("")]
    [InlineData("<html><body>Mako5</body></html>")]
    [InlineData("BRIEFING RECORD generated at 12/31/2026 13:25:16.\r\nPackage Elements:\r\n")]
    public void Rejects_a_file_it_cannot_read(string text) =>
        Assert.Throws<InvalidDataException>(() => Briefing.Parse(text));
}
