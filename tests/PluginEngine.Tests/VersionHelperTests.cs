#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using PluginEngine.Utils.Helpers;
using Xunit;

namespace PluginEngine.Tests;

public class VersionHelperTests
{
    private readonly VersionHelper _versionHelper;

    public VersionHelperTests()
    {
        _versionHelper = new VersionHelper(new NullLogger<VersionHelper>());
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
    public void SatisfiesConstraint_ExactVersion(string version, string constraint, bool expected)
    {
        var result = _versionHelper.SatisfiesConstraint(version, constraint);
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
    public void SatisfiesConstraint_GreaterThanOrEqual(string version, string constraint, bool expected)
    {
        var result = _versionHelper.SatisfiesConstraint(version, constraint);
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
    public void SatisfiesConstraint_LessThanOrEqual(string version, string constraint, bool expected)
    {
        var result = _versionHelper.SatisfiesConstraint(version, constraint);
        Assert.Equal(expected, result);
    }

    [Theory]
    [InlineData("1.0.0", "^1.0.0", true)]
    [InlineData("1.0.0", "^1.0.1", false)]
    [InlineData("1.0.0", "^1.1.0", false)]
    [InlineData("1.0.0", "^2.0.0", false)]
    [InlineData("1.0.0", "^1.0.0-beta", false)]
    [InlineData("1.0.0-beta", "^1.0.0-beta", true)]
    [InlineData("1.0.0-beta", "^1.0.0", false)]
    [InlineData("1.0.0", "^1.0.0+build", true)]
    [InlineData("1.0.0+build", "^1.0.0", true)]
    [InlineData("1.0.0+build", "^1.0.0+otherbuild", true)]
    [InlineData("1.0.0", "^1.0.0+otherbuild", true)]
    public void SatisfiesConstraint_Caret(string version, string constraint, bool expected)
    {
        var result = _versionHelper.SatisfiesConstraint(version, constraint);
        Assert.Equal(expected, result);
    }

    [Theory]
    [InlineData("1.0.0", "~1.0.0", true)]
    [InlineData("1.0.0", "~1.0.1", false)]
    [InlineData("1.0.0", "~1.1.0", false)]
    [InlineData("1.0.0", "~2.0.0", false)]
    [InlineData("1.0.0", "~1.0.0-beta", false)]
    [InlineData("1.0.0-beta", "~1.0.0-beta", true)]
    [InlineData("1.0.0-beta", "~1.0.0", false)]
    [InlineData("1.0.0", "~1.0.0+build", true)]
    [InlineData("1.0.0+build", "~1.0.0", true)]
    [InlineData("1.0.0+build", "~1.0.0+otherbuild", true)]
    [InlineData("1.0.0", "~1.0.0+otherbuild", true)]
    public void SatisfiesConstraint_Tilde(string version, string constraint, bool expected)
    {
        var result = _versionHelper.SatisfiesConstraint(version, constraint);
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
    public void SatisfiesConstraint_BarePrefix(string version, string constraint, bool expected)
    {
        var result = _versionHelper.SatisfiesConstraint(version, constraint);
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
    public void SatisfiesConstraint_Whitespace(string version, string constraint, bool expected)
    {
        var result = _versionHelper.SatisfiesConstraint(version, constraint);
        Assert.Equal(expected, result);
    }
}
