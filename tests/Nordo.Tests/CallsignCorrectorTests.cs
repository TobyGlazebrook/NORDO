// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nordo.Core.Speech;
using Xunit;

namespace Nordo.Tests;

public class CallsignCorrectorTests
{
    private static readonly CallsignCorrector Corrector = new(["mako5", "cyborg3", "gamble6", "sentry6", "copper3", "rambler5", "Viper 1-2", "hawkeye"]);

    // What the speech model really wrote for these callsigns in testing.
    [Theory]
    [InlineData("Moko 5-1, Cyborg 3-1, music on.", "Mako? 5-1, Cyborg 3-1, music on.")]
    [InlineData("Sentry Six Micro Five One Picture.", "Sentry Six Mako? Five One Picture.")]
    [InlineData("Hamble 6-1 Commit North Group", "Gamble? 6-1 Commit North Group")]
    [InlineData("Amble 62, Fox 3 24000", "Gamble? 62, Fox 3 24000")]
    [InlineData("Mako 5 1 Century 6 2 groups", "Mako 5 1 Sentry? 6 2 groups")]
    [InlineData("Cover three Mako Five One", "Copper? three Mako Five One")]
    [InlineData("Moco53 break right", "Mako?53 break right")]
    [InlineData("Fiper One Two, tally", "Viper? One Two, tally")]
    public void Puts_right_a_near_miss(string heard, string expected) => Assert.Equal(expected, Corrector.Correct(heard));

    [Theory]
    [InlineData("Moko 4-1, picture")] // Nobody in the briefing is Mako 4.
    [InlineData("Taco 5-1, airborne")]
    [InlineData("Gambler 5-1, airborne")] // Rambler 5 is a different flight.
    [InlineData("Yambler 5-1, airborne")]
    [InlineData("Moko, say again")]
    [InlineData("Cover 3 2 0")] // A heading.
    [InlineData("Cover three two zero")]
    [InlineData("Cover three hundred")]
    [InlineData("Cover 32,000")]
    [InlineData("Hockey 1-1")] // Nobody knows Hawkeye's number.
    [InlineData("Viper 5-1, Mako 6-1")]
    [InlineData("Splash 1, heading 270, angels 25")]
    public void Leaves_anything_else_as_it_was_heard(string heard) => Assert.Equal(heard, Corrector.Correct(heard));

    [Fact]
    public void Leaves_a_word_that_fits_two_flights() =>
        Assert.Equal("Moko 5-1", new CallsignCorrector(["mako5", "maki5"]).Correct("Moko 5-1"));

    [Theory]
    [InlineData("Mako5", "Mako")]
    [InlineData("Mako 5-1", "Mako")]
    [InlineData("home plate", "home plate")]
    [InlineData("5", null)]
    public void Reads_the_name(string callsign, string? name) => Assert.Equal(name, CallsignCorrector.Name(callsign));
}
