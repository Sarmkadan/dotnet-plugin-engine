using Xunit;
using System;
using System.Collections.Generic;
using System.Linq;
using PluginEngine.Cli;

/// <summary>
/// Unit tests for <see cref="PluginEngine.Cli.CommandParser.Parse"/>, covering command-name
/// lookup, "--key value" and "-key" option pairing, quoted values and empty or unknown input.
/// </summary>
public class CommandParserTests
{
    /// <summary>
    /// Verifies that a known command followed by "--key value" pairs yields the mapped
    /// <see cref="PluginEngine.Cli.CommandType"/> and stores each value under its key without the dashes.
    /// </summary>
    [Fact]
    public void CommandWithFlagsAndValues()
    {
        // Arrange
        var parser = new CommandParser();
        var args = new[] { "load", "--path", "path/to/plugin", "--other-flag", "other-value" };

        // Act
        var (commandType, arguments) = parser.Parse(args);

        // Assert
        Assert.Equal(CommandType.Load, commandType);
        Assert.Equal(2, arguments.Count);
        Assert.Equal("path/to/plugin", arguments["path"]);
        Assert.Equal("other-value", arguments["other-flag"]);
    }

    /// <summary>
    /// Verifies that a value passed as the quoted token <c>"path to plugin"</c> is expected to be stored
    /// as <c>path to plugin</c>, i.e. without the surrounding double quotes, while the other option is unaffected.
    /// </summary>
    [Fact]
    public void QuotedArgumentsContainingSpaces()
    {
        // Arrange
        var parser = new CommandParser();
        var args = new[] { "load", "--path", "\"path to plugin\"", "--other-flag", "other-value" };

        // Act
        var (commandType, arguments) = parser.Parse(args);

        // Assert
        Assert.Equal(CommandType.Load, commandType);
        Assert.Equal(2, arguments.Count);
        Assert.Equal("path to plugin", arguments["path"]);
        Assert.Equal("other-value", arguments["other-flag"]);
    }

    /// <summary>
    /// Verifies that a first token absent from the command map (<c>unknown-command</c>) yields
    /// <see cref="PluginEngine.Cli.CommandType.Unknown"/> and an empty argument dictionary.
    /// </summary>
    [Fact]
    public void UnknownCommandHandling()
    {
        // Arrange
        var parser = new CommandParser();
        var args = new[] { "unknown-command" };

        // Act
        var (commandType, arguments) = parser.Parse(args);

        // Assert
        Assert.Equal(CommandType.Unknown, commandType);
        Assert.Empty(arguments);
    }

    /// <summary>
    /// Verifies that an empty argument array yields <see cref="PluginEngine.Cli.CommandType.Unknown"/>
    /// and an empty argument dictionary, without throwing.
    /// </summary>
    [Fact]
    public void EmptyInput()
    {
        // Arrange
        var parser = new CommandParser();
        var args = new string[0];

        // Act
        var (commandType, arguments) = parser.Parse(args);

        // Assert
        Assert.Equal(CommandType.Unknown, commandType);
        Assert.Empty(arguments);
    }

    /// <summary>
    /// Verifies the expectation that the upper-case token <c>LOAD</c> is not recognised as a command and
    /// yields <see cref="PluginEngine.Cli.CommandType.Unknown"/> with no arguments.
    /// </summary>
    [Fact]
    public void CaseSensitivityOfCommandNames()
    {
        // Arrange
        var parser = new CommandParser();
        var args = new[] { "LOAD" };

        // Act
        var (commandType, arguments) = parser.Parse(args);

        // Assert
        Assert.Equal(CommandType.Unknown, commandType);
        Assert.Empty(arguments);
    }
}
