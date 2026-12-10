#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using PluginEngine.Services.Implementations;
using Xunit;

namespace PluginEngine.Tests;

public class VersioningServiceTests
{
    private readonly VersioningService _versioningService;

    public VersioningServiceTests()
    {
        _versioningService = new VersioningService();
    }

    [Theory]
    [InlineData("1.0.0", "1.0.0", true)]
    [InlineData("1.0.0", "1.0.1", false)]
    [InlineData("1.0.0", "1.1.0", false)]
    [InlineData("1.0.0", "2.0.0", false)]
    [InlineData("1.0.0", "1.0.0-beta", false)]
    [InlineData("1.0.0-beta", "1.0.0-beta", true)]
    [InlineData("1.0.0-beta", "1.0.0", false)]
    [InlineData("1.0.0", "1.0.0+build", true)]
    [InlineData("1.0.0+build", "1.0.0", true)]
    [InlineData("1.0.0+build", "1.0.0+otherbuild", true)]
    [InlineData("1.0.0", "1.0.0+otherbuild", true)]
    public void IsSatisfiedBy_ExactVersion(string version, string constraint, bool expected)
    {
        var result = _versioningService.IsSatisfiedBy(constraint, version);
        Assert.Equal(expected, result);
    }

    [Theory]
    [InlineData("1.0.0", ">=1.0.0", true)]
    [InlineData("1.0.0", ">=1.0.1", false)]
    [InlineData("1.0.0", ">=1.1.0", false)]
    [InlineData("1.0.0", ">=2.0.0", false)]
    [InlineData("1.0.0", ">=1.0.0-beta", true)]
    [InlineData("1.0.0-beta", ">=1.0.0-beta", true)]
    [InlineData("1.0.0-beta", ">=1.0.0", false)]
    [InlineData("1.0.0", ">=1.0.0+build", true)]
    [InlineData("1.0.0+build", ">=1.0.0", true)]
    [InlineData("1.0.0+build", ">=1.0.0+otherbuild", true)]
    [InlineData("1.0.0", ">=1.0.0+otherbuild", true)]
    public void IsSatisfiedBy_GreaterThanOrEqual(string version, string constraint, bool expected)
    {
        var result = _versioningService.IsSatisfiedBy(constraint, version);
        Assert.Equal(expected, result);
    }

    [Theory]
    [InlineData("1.0.0", "<=1.0.0", true)]
    [InlineData("1.0.0", "<=1.0.1", true)]
    [InlineData("1.0.0", "<=1.1.0", true)]
    [InlineData("1.0.0", "<=2.0.0", true)]
    [InlineData("1.0.0", "<=1.0.0-beta", false)]
    [InlineData("1.0.0-beta", "<=1.0.0-beta", true)]
    [InlineData("1.0.0-beta", "<=1.0.0", false)]
    [InlineData("1.0.0", "<=1.0.0+build", true)]
    [InlineData("1.0.0+build", "<=1.0.0", true)]
    [InlineData("1.0.0+build", "<=1.0.0+otherbuild", true)]
    [InlineData("1.0.0", "<=1.0.0+otherbuild", true)]
    public void IsSatisfiedBy_LessThanOrEqual(string version, string constraint, bool expected)
    {
        var result = _versioningService.IsSatisfiedBy(constraint, version);
        Assert.Equal(expected, result);
    }

    [Theory]
    [InlineData("1.0.0", "1.0", true)]
    [InlineData("1.0.0", "1.1", false)]
    [InlineData("1.0.0", "2.0", false)]
    [InlineData("1.0.0", "1.0.0", true)]
    [InlineData("1.0.0", "1.0.1", false)]
    [InlineData("1.0.0", "1.1.0", false)]
    [InlineData("1.0.0", "2.0.0", false)]
    [InlineData("1.0.0", "1.0.0-beta", false)]
    [InlineData("1.0.0-beta", "1.0.0-beta", true)]
    [InlineData("1.0.0-beta", "1.0.0", false)]
    [InlineData("1.0.0", "1.0.0+build", true)]
    [InlineData("1.0.0+build", "1.0.0", true)]
    [InlineData("1.0.0+build", "1.0.0+otherbuild", true)]
    [InlineData("1.0.0", "1.0.0+otherbuild", true)]
    public void IsSatisfiedBy_BarePrefix(string version, string constraint, bool expected)
    {
        var result = _versioningService.IsSatisfiedBy(constraint, version);
        Assert.Equal(expected, result);
    }

    [Theory]
    [InlineData("1.0.0", " 1.0.0 ", true)]
    [InlineData("1.0.0", " 1.0.1 ", false)]
    [InlineData("1.0.0", " 1.1.0 ", false)]
    [InlineData("1.0.0", " 2.0.0 ", false)]
    [InlineData("1.0.0", " 1.0.0-beta ", false)]
    [InlineData("1.0.0-beta", " 1.0.0-beta ", true)]
    [InlineData("1.0.0-beta", " 1.0.0 ", false)]
    [InlineData("1.0.0", " 1.0.0+build ", true)]
    [InlineData("1.0.0+build", " 1.0.0 ", true)]
    [InlineData("1.0.0+build", " 1.0.0+otherbuild ", true)]
    [InlineData("1.0.0", " 1.0.0+otherbuild ", true)]
    public void IsSatisfiedBy_Whitespace(string version, string constraint, bool expected)
    {
        var result = _versioningService.IsSatisfiedBy(constraint, version);
        Assert.Equal(expected, result);
    }
}
