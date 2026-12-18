using System.Linq;
using PluginManager.Service.Catalog;
using Xunit;

namespace PluginManager.Service.Tests;

public class PluginVersionTests
{
    [Theory]
    [InlineData("1.0.0", "1.0.1", -1)]
    [InlineData("1.0.10", "1.0.9", 1)]
    [InlineData("1.0", "1.0.0.0", 0)]
    [InlineData("v1.2.3", "1.2.3", 0)]
    [InlineData("1.2.3+build.5", "1.2.3", 0)]
    [InlineData("1.2.3-beta", "1.2.3", -1)]
    [InlineData("1.2.3-beta.2", "1.2.3-beta.10", -1)]
    [InlineData("1.2.3-alpha", "1.2.3-Beta", -1)]
    [InlineData("1.2.3-1", "1.2.3-alpha", -1)]
    [InlineData("1.2.3-beta", "1.2.3-beta.1", -1)]
    [InlineData("1.0.0.1", "1.0.0", 1)]
    public void Compare_OrdersLikeNuGet(string left, string right, int expected)
    {
        Assert.Equal(expected, System.Math.Sign(PluginVersion.Compare(left, right)));
        Assert.Equal(-expected, System.Math.Sign(PluginVersion.Compare(right, left)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("latest")]
    [InlineData("1.2.3.4.5")]
    [InlineData("1..2")]
    [InlineData("1.2.3-")]
    public void TryParse_RejectsNonVersions(string text) => Assert.False(PluginVersion.TryParse(text, out _));

    [Fact]
    public void Descending_PutsNewestFirst()
    {
        var sorted = PluginVersion.Descending(new[] { "1.0.9", "1.0.10", "1.1.0-rc.1", "1.0.0" }, v => v).ToArray();
        Assert.Equal(new[] { "1.1.0-rc.1", "1.0.10", "1.0.9", "1.0.0" }, sorted);
    }
}
