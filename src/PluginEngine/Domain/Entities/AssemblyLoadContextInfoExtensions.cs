#nullable enable

// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System;
using System.Collections.Generic;
using System.Linq;

namespace PluginEngine.Domain.Entities;

/// <summary>
/// Provides extension methods for <see cref="AssemblyLoadContextInfo"/> to
/// enhance plugin isolation context management and monitoring.
/// </summary>
public static class AssemblyLoadContextInfoExtensions
{
    /// <summary>
    /// Determines whether the load context has any loaded assemblies.
    /// </summary>
    /// <param name="context">The assembly load context.</param>
    /// <returns>True if the context has loaded assemblies; otherwise, false.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="context"/> is null.</exception>
    public static bool HasLoadedAssemblies(this AssemblyLoadContextInfo context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.GetAssemblyCount() > 0;
    }

    /// <summary>
    /// Determines if the load context has exceeded the specified memory threshold.
    /// </summary>
    /// <param name="context">The assembly load context.</param>
    /// <param name="thresholdBytes">The memory threshold in bytes to check against.</param>
    /// <returns>True if memory usage exceeds the threshold; otherwise, false.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="context"/> is null.</exception>
    public static bool HasMemoryExceeded(this AssemblyLoadContextInfo context, long thresholdBytes)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.MemoryUsageBytes > thresholdBytes;
    }

    /// <summary>
    /// Gets the age of the load context in minutes since creation.
    /// </summary>
    /// <param name="context">The assembly load context.</param>
    /// <returns>The age in minutes.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="context"/> is null.</exception>
    public static double GetAgeInMinutes(this AssemblyLoadContextInfo context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var age = DateTime.UtcNow - context.CreatedAt;
        return age.TotalMinutes;
    }

    /// <summary>
    /// Gets the time since last activity in minutes.
    /// </summary>
    /// <param name="context">The assembly load context.</param>
    /// <returns>The minutes since last activity.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="context"/> is null.</exception>
    public static double GetInactivityMinutes(this AssemblyLoadContextInfo context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var inactivity = DateTime.UtcNow - context.LastActivityAt;
        return inactivity.TotalMinutes;
    }

    /// <summary>
    /// Determines if the load context is considered stale based on inactivity.
    /// A context is stale if it hasn't been active for more than the specified minutes.
    /// </summary>
    /// <param name="context">The assembly load context.</param>
    /// <param name="staleThresholdMinutes">The inactivity threshold in minutes.</param>
    /// <returns>True if the context is stale; otherwise, false.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="context"/> is null.</exception>
    public static bool IsStale(this AssemblyLoadContextInfo context, int staleThresholdMinutes)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.GetInactivityMinutes() > staleThresholdMinutes;
    }

    /// <summary>
    /// Gets a detailed status report for monitoring and diagnostic purposes.
    /// </summary>
    /// <param name="context">The assembly load context.</param>
    /// <returns>A formatted status report string.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="context"/> is null.</exception>
    public static string GetDetailedStatusReport(this AssemblyLoadContextInfo context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var ageMinutes = context.GetAgeInMinutes();
        var inactivityMinutes = context.GetInactivityMinutes();
        var assemblyCount = context.GetAssemblyCount();
        var memoryMb = Math.Round(context.MemoryUsageBytes / (1024.0 * 1024.0), 2);

        return $"""
Load Context Status Report
========================
Context ID: {context.ContextId}
Name: {context.Name}
Plugin ID: {context.PluginId}
Status: {(context.IsActive ? "ACTIVE" : "INACTIVE")}

Age: {ageMinutes:F2} minutes
Last Activity: {inactivityMinutes:F2} minutes ago
Valid: {context.IsValid()}

Memory Usage: {memoryMb} MB
Assembly Count: {assemblyCount}
Loaded Types: {context.LoadedTypeCount}

Assemblies: {string.Join(", ", context.LoadedAssemblies.Take(5))}{(context.LoadedAssemblies.Count > 5 ? "..." : "")}
""";
    }

    /// <summary>
    /// Determines if the load context is healthy based on various health metrics.
    /// A context is considered healthy if:
    /// - It's active
    /// - It's valid
    /// - Memory usage is reasonable (less than 500MB by default)
    /// - Has recent activity (within last 60 minutes by default)
    /// </summary>
    /// <param name="context">The assembly load context.</param>
    /// <param name="maxMemoryBytes">Maximum allowed memory usage in bytes (default: 500MB).</param>
    /// <param name="maxInactivityMinutes">Maximum allowed inactivity in minutes (default: 60).</param>
    /// <returns>True if the context is healthy; otherwise, false.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="context"/> is null.</exception>
    public static bool IsHealthy(
        this AssemblyLoadContextInfo context,
        long maxMemoryBytes = 524288000,
        int maxInactivityMinutes = 60)
    {
        ArgumentNullException.ThrowIfNull(context);

        return context.IsActive
            && context.IsValid()
            && !context.HasMemoryExceeded(maxMemoryBytes)
            && !context.IsStale(maxInactivityMinutes);
    }

    /// <summary>
    /// Gets a list of assembly names that match the specified pattern.
    /// </summary>
    /// <param name="context">The assembly load context.</param>
    /// <param name="pattern">The search pattern (supports wildcards).</param>
    /// <returns>A list of matching assembly names.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="context"/> or <paramref name="pattern"/> is null.</exception>
    /// <exception cref="ArgumentException">Thrown when <paramref name="pattern"/> is null or whitespace.</exception>
    public static IEnumerable<string> FindAssembliesByPattern(
        this AssemblyLoadContextInfo context,
        string pattern)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentException.ThrowIfNullOrWhiteSpace(pattern);

        return context.LoadedAssemblies
            .Where(assembly => assembly.Contains(pattern, StringComparison.OrdinalIgnoreCase))
            .ToList();
    }

    /// <summary>
    /// Gets the memory usage in a human-readable format (bytes, KB, MB, GB).
    /// </summary>
    /// <param name="context">The assembly load context.</param>
    /// <returns>A formatted memory usage string.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="context"/> is null.</exception>
    public static string GetMemoryUsageString(this AssemblyLoadContextInfo context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var bytes = context.MemoryUsageBytes;

        return bytes switch
        {
            < 1024 => $"{bytes} bytes",
            < 1024 * 1024 => $"{bytes / 1024.0:F2} KB",
            < 1024 * 1024 * 1024 => $"{bytes / (1024.0 * 1024.0):F2} MB",
            _ => $"{bytes / (1024.0 * 1024.0 * 1024.0):F2} GB"
        };
    }
}
