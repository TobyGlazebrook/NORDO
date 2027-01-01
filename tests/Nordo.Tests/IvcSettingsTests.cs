// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nordo.Core.Bms;
using Xunit;

namespace Nordo.Tests;

public class IvcSettingsTests
{
    // As shipped with BMS: every line commented out except a few.
    private const string Shipped = "#duplex = 0\r\ntone = 0\r\noutsiders = all\r\n#offset = 0\r\n";

    [Theory]
    [InlineData(Shipped, false, false)]
    [InlineData("", false, false)]
    [InlineData("offset = 0\r\n", false, false)]
    [InlineData("offset = 2\r\n", true, false)]
    [InlineData("tone = 0\n  OFFSET=1", true, true)]
    public void Reads_how_the_radios_are_placed(string text, bool separated, bool swapped)
    {
        var layout = IvcSettings.Layout(text);
        Assert.Equal((separated, swapped), (layout.Separated, layout.Swapped));
    }

    [Theory]
    [InlineData(Shipped, "#duplex = 0\r\ntone = 0\r\noutsiders = all\r\noffset = 2\r\n")]
    [InlineData("offset = 1\nlog = 1\n", "offset = 2\nlog = 1\n")]
    [InlineData("#offset = 0\r\noffset = 0", "#offset = 0\r\noffset = 2")]
    [InlineData("log = 1", "log = 1\noffset = 2\n")]
    [InlineData("", "offset = 2\r\n")]
    public void Changes_only_the_offset(string before, string after)
    {
        var (text, _) = IvcSettings.Separate(before);
        Assert.Equal(after, text);
        Assert.True(IvcSettings.Layout(text).Separated);
    }

    [Theory]
    [InlineData(Shipped)]
    [InlineData("offset = 1\nlog = 1\n")]
    [InlineData("log = 1\n")]
    [InlineData("")]
    public void Undo_gives_back_the_original(string before)
    {
        var (text, original) = IvcSettings.Separate(before);
        Assert.Equal(before, IvcSettings.Restore(text, original));
    }

    [Fact]
    public void Undo_keeps_later_changes_and_leaves_the_pilots_own_offset()
    {
        var (text, original) = IvcSettings.Separate(Shipped);
        Assert.Equal("tone = 1\r\n" + Shipped, IvcSettings.Restore("tone = 1\r\n" + text, original));
        Assert.Equal("offset = 1\r\n", IvcSettings.Restore("offset = 1\r\n", original));
    }

    [Fact]
    public void Apply_backs_up_the_file_once()
    {
        var folder = Directory.CreateTempSubdirectory().FullName;
        var path = Path.Combine(folder, IvcSettings.FileName);
        File.WriteAllText(path, Shipped);

        Assert.Equal("#offset = 0", IvcSettings.Apply(path));
        IvcSettings.Apply(path);

        Assert.Equal(Shipped, File.ReadAllText(path + ".before-nordo"));
        Directory.Delete(folder, true);
    }
}
