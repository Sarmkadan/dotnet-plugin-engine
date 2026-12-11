#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using PluginEngine.Data.Repositories;
using PluginEngine.Services.Abstractions;
using PluginEngine.Services.Implementations;

namespace PluginEngine.Configuration;

/// <summary>
/// Extension methods for setting up the plugin engine in the DI container.
/// </summary>
public static class DependencyInjectionSetup
{
    /// <summary>
    /// Adds plugin engine services to the dependency injection container.
    /// </summary>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="services"/> is null.</exception>
    public static IServiceCollection AddPluginEngine(
        this IServiceCollection services,
        Action<PluginEngineOptions>? configureOptions = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        var options = new PluginEngineOptions();
        configureOptions?.Invoke(options);

        if (!options.IsValid())
        {
            var errors = options.GetValidationErrors();
            throw new InvalidOperationException($"Plugin engine configuration is invalid: {string.Join(", ", errors)}");
        }

        // Register configuration
        services.AddSingleton(options);
        services.AddSingleton<IOptions<PluginEngineOptions>>(Options.Create(options));

        // Register repositories
        services.AddSingleton<IPluginRepository, PluginRepository>();

        // Register services
        services.AddSingleton<IPluginLoaderService, PluginLoaderService>();
        services.AddSingleton<IDependencyResolutionService, DependencyResolutionService>();
        services.AddSingleton<IVersioningService, VersioningService>();
        services.AddSingleton<IHotReloadService, HotReloadService>();
        services.AddSingleton<IHotSwapService, HotSwapService>();
        services.AddSingleton<IPluginDependencyResolver, PluginDependencyResolver>();
        services.AddSingleton<IPluginManagerService, PluginManagerService>();

        // Register the facade so hosts can inject PluginEngine directly
        services.AddSingleton<PluginEngine>();

        // Register the plugin host
        services.AddSingleton<IPluginHost, PluginHost>();

        return services;
    }

    /// <summary>
    /// Adds plugin engine services with default options.
    /// </summary>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="services"/> is null.</exception>
    public static IServiceCollection AddPluginEngine(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        return services.AddPluginEngine(null);
    }
}
