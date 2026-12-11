#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

namespace PluginEngine.Utils.Helpers;

using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

/// <summary>
/// Service for discovering plugins on the file system.
/// Scans directories for valid plugin assemblies and extracts metadata.
/// </summary>
public sealed class PluginDiscoveryService
{
    private readonly FileSystemHelper _fileSystemHelper;
    private readonly VersionHelper _versionHelper;
    private readonly ILogger<PluginDiscoveryService> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="PluginDiscoveryService"/> class.
    /// </summary>
    /// <param name="fileSystemHelper">The file system helper used for discovering plugin files.</param>
    /// <param name="versionHelper">The version helper used for comparing plugin versions.</param>
    /// <param name="logger">The logger for recording discovery events.</param>
    public PluginDiscoveryService(
        FileSystemHelper fileSystemHelper,
        VersionHelper versionHelper,
        ILogger<PluginDiscoveryService> logger)
    {
        _fileSystemHelper = fileSystemHelper;
        _versionHelper = versionHelper;
        _logger = logger;
    }

    /// <summary>
    /// Discovers all plugins in a directory.
    /// </summary>
    /// <param name="directory">The directory to scan for plugins.</param>
    /// <returns>A list of inspected plugin candidates; empty when the directory does not exist or contains no plugins.</returns>
    /// <exception cref="ArgumentException">Thrown when <paramref name="directory"/> is null, empty, or consists only of white-space characters.</exception>
    public async Task<List<PluginCandidateInfo>> DiscoverPluginsAsync(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);

        try
        {
            if (!Directory.Exists(directory))
            {
                _logger.LogWarning("Plugin directory does not exist: {Path}", directory);
                return [];
            }

            var pluginFiles = _fileSystemHelper.DiscoverPlugins(directory).ToList();

            if (pluginFiles.Count == 0)
            {
                _logger.LogInformation("No plugins found in directory: {Path}", directory);
                return [];
            }

            _logger.LogInformation("Discovered {Count} potential plugins in {Path}", pluginFiles.Count, directory);

            var candidates = new List<PluginCandidateInfo>();

            foreach (var filePath in pluginFiles)
            {
                var candidate = await InspectPluginAsync(filePath);
                if (candidate is not null)
                {
                    candidates.Add(candidate);
                }
            }

            return candidates;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error discovering plugins in directory: {Path}", directory);
            return [];
        }
    }

    /// <summary>
    /// Inspects a single plugin file for metadata.
    /// </summary>
    /// <param name="filePath">The full path to the plugin file.</param>
    /// <returns>The candidate information, or <c>null</c> when the file is missing or cannot be inspected.</returns>
    /// <exception cref="ArgumentException">Thrown when <paramref name="filePath"/> is null, empty, or consists only of white-space characters.</exception>
    public async Task<PluginCandidateInfo?> InspectPluginAsync(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        try
        {
            if (!File.Exists(filePath))
            {
                _logger.LogWarning("Plugin file not found: {FilePath}", filePath);
                return null;
            }

            var fileInfo = _fileSystemHelper.GetFileInfo(filePath);
            if (fileInfo is null)
            {
                return null;
            }

            var assemblyName = Path.GetFileNameWithoutExtension(filePath);
            var (size, modified) = fileInfo.Value;

            var candidate = new PluginCandidateInfo
            {
                FilePath = filePath,
                FileName = Path.GetFileName(filePath),
                AssemblyName = assemblyName,
                FileSize = size,
                ModifiedAtUtc = modified,
                IsValid = false,
                DiscoveredAtUtc = DateTime.UtcNow
            };

            candidate.IsValid = TryExtractAssemblyMetadata(filePath, candidate);

            return candidate;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error inspecting plugin: {FilePath}", filePath);
            return null;
        }
    }

    /// <summary>
    /// Filters discovered plugins based on criteria.
    /// </summary>
    /// <param name="candidates">The plugin candidates to filter.</param>
    /// <param name="filter">The filter criteria; when <c>null</c>, default criteria are applied.</param>
    /// <returns>A new list containing the candidates that match the filter. A candidate whose name match exceeds <see cref="PluginDiscoveryFilter.NamePatternTimeout"/> is treated as a non-match.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="candidates"/> is <c>null</c>.</exception>
    /// <exception cref="ArgumentException">Thrown when <see cref="PluginDiscoveryFilter.NamePattern"/> is not a valid regular expression.</exception>
    public List<PluginCandidateInfo> FilterPlugins(
        List<PluginCandidateInfo> candidates,
        PluginDiscoveryFilter? filter = null)
    {
        ArgumentNullException.ThrowIfNull(candidates);

        filter ??= new PluginDiscoveryFilter();

        var nameRegex = BuildNameRegex(filter);

        return candidates
            .Where(c => filter.ValidOnly ? c.IsValid : true)
            .Where(c => filter.MinimumVersionInfo is null ||
                       c.Version is not null &&
                       _versionHelper.CompareVersions(c.Version, filter.MinimumVersionInfo) >= 0)
            .Where(c => nameRegex is null || IsNameMatch(nameRegex, c.AssemblyName))
            .Where(c => filter.MaxFileSizeBytes is null || c.FileSize <= filter.MaxFileSizeBytes)
            .ToList();
    }

    /// <summary>
    /// Compiles the name pattern of a filter once, validating it up front.
    /// </summary>
    private static System.Text.RegularExpressions.Regex? BuildNameRegex(PluginDiscoveryFilter filter)
    {
        if (filter.NamePattern is null)
        {
            return null;
        }

        var options = System.Text.RegularExpressions.RegexOptions.CultureInvariant;
        if (filter.NamePatternIgnoreCase)
        {
            options |= System.Text.RegularExpressions.RegexOptions.IgnoreCase;
        }

        try
        {
            return new System.Text.RegularExpressions.Regex(filter.NamePattern, options, filter.NamePatternTimeout);
        }
        catch (System.Text.RegularExpressions.RegexParseException ex)
        {
            throw new ArgumentException(
                $"NamePattern is not a valid regular expression: {ex.Message}",
                nameof(filter),
                ex);
        }
    }

    /// <summary>
    /// Tests an assembly name against the compiled pattern, treating a match timeout as a non-match.
    /// </summary>
    private bool IsNameMatch(System.Text.RegularExpressions.Regex nameRegex, string assemblyName)
    {
        try
        {
            return nameRegex.IsMatch(assemblyName);
        }
        catch (System.Text.RegularExpressions.RegexMatchTimeoutException)
        {
            _logger.LogWarning(
                "Name pattern timed out after {Timeout} while matching assembly {AssemblyName}; treated as non-match",
                nameRegex.MatchTimeout,
                assemblyName);
            return false;
        }
    }

    /// <summary>
    /// Reads assembly metadata from the file's PE headers without loading the assembly,
    /// so no module initializers run and the file is not locked.
    /// </summary>
    private bool TryExtractAssemblyMetadata(string filePath, PluginCandidateInfo candidate)
    {
        try
        {
            using var peReader = new PEReader(File.OpenRead(filePath));
            if (!peReader.HasMetadata)
            {
                _logger.LogWarning("File has no .NET metadata and is not an assembly: {FilePath}", filePath);
                return false;
            }

            var reader = peReader.GetMetadataReader();
            if (!reader.IsAssembly)
            {
                _logger.LogWarning("File is a .NET module but not an assembly: {FilePath}", filePath);
                return false;
            }

            ExtractAssemblyMetadata(reader, candidate);
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not read assembly metadata for inspection: {FilePath}", filePath);
            return false;
        }
    }

    private void ExtractAssemblyMetadata(MetadataReader reader, PluginCandidateInfo candidate)
    {
        try
        {
            var definition = reader.GetAssemblyDefinition();
            string? informationalVersion = null;

            foreach (var handle in definition.GetCustomAttributes())
            {
                var attribute = reader.GetCustomAttribute(handle);
                var attributeType = GetAttributeType(reader, attribute);
                if (attributeType is null)
                {
                    continue;
                }

                var (attributeNamespace, attributeName) = attributeType.Value;
                candidate.CustomAttributes.Add(attributeName);

                if (attributeNamespace != "System.Reflection" || !IsStringAssemblyAttribute(attributeName))
                {
                    continue;
                }

                var value = ReadFirstStringArgument(reader, attribute);
                switch (attributeName)
                {
                    case "AssemblyProductAttribute":
                        candidate.ProductName = value;
                        break;
                    case "AssemblyCompanyAttribute":
                        candidate.Company = value;
                        break;
                    case "AssemblyDescriptionAttribute":
                        candidate.Description = value;
                        break;
                    case "AssemblyInformationalVersionAttribute":
                        informationalVersion = value;
                        break;
                }
            }

            // The assembly definition version is always present in metadata; the informational
            // version is used only when the definition version is unset (0.0.0.0).
            var assemblyVersion = definition.Version;
            candidate.Version = assemblyVersion != new Version(0, 0, 0, 0)
                ? assemblyVersion.ToString()
                : informationalVersion;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Error extracting assembly metadata");
        }
    }

    private static bool IsStringAssemblyAttribute(string attributeName) =>
        attributeName is "AssemblyProductAttribute"
            or "AssemblyCompanyAttribute"
            or "AssemblyDescriptionAttribute"
            or "AssemblyInformationalVersionAttribute";

    /// <summary>
    /// Resolves the namespace and simple name of the attribute type from its constructor's parent type.
    /// </summary>
    private static (string Namespace, string Name)? GetAttributeType(MetadataReader reader, CustomAttribute attribute)
    {
        switch (attribute.Constructor.Kind)
        {
            case HandleKind.MemberReference:
                var parent = reader.GetMemberReference((MemberReferenceHandle)attribute.Constructor).Parent;
                if (parent.Kind != HandleKind.TypeReference)
                {
                    return null;
                }

                var typeReference = reader.GetTypeReference((TypeReferenceHandle)parent);
                return (reader.GetString(typeReference.Namespace), reader.GetString(typeReference.Name));

            case HandleKind.MethodDefinition:
                var declaringType = reader.GetTypeDefinition(
                    reader.GetMethodDefinition((MethodDefinitionHandle)attribute.Constructor).GetDeclaringType());
                return (reader.GetString(declaringType.Namespace), reader.GetString(declaringType.Name));

            default:
                return null;
        }
    }

    /// <summary>
    /// Reads the first fixed argument of an attribute when it is a string, following the ECMA-335 custom attribute blob format.
    /// </summary>
    private static string? ReadFirstStringArgument(MetadataReader reader, CustomAttribute attribute)
    {
        var blob = reader.GetBlobReader(attribute.Value);
        const ushort Prolog = 0x0001;
        if (blob.Length < sizeof(ushort) || blob.ReadUInt16() != Prolog)
        {
            return null;
        }

        return blob.ReadSerializedString();
    }

    /// <summary>
    /// Gets discovery statistics.
    /// </summary>
    /// <param name="candidates">The plugin candidates to summarize.</param>
    /// <returns>Statistics describing the total, valid, and invalid candidates and their combined size.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="candidates"/> is <c>null</c>.</exception>
    public DiscoveryStatistics GetStatistics(List<PluginCandidateInfo> candidates)
    {
        ArgumentNullException.ThrowIfNull(candidates);

        return new DiscoveryStatistics
        {
            TotalCandidates = candidates.Count,
            ValidPlugins = candidates.Count(c => c.IsValid),
            InvalidPlugins = candidates.Count(c => !c.IsValid),
            TotalSizeBytes = candidates.Sum(c => c.FileSize),
            DiscoveredAtUtc = DateTime.UtcNow
        };
    }
}

/// <summary>
/// Information about a discovered plugin candidate.
/// </summary>
public sealed class PluginCandidateInfo
{
    /// <summary>
    /// Gets or sets the full path to the plugin file.
    /// </summary>
    public required string FilePath { get; set; }
    /// <summary>
    /// Gets or sets the name of the plugin file.
    /// </summary>
    public required string FileName { get; set; }
    /// <summary>
    /// Gets or sets the name of the assembly.
    /// </summary>
    public required string AssemblyName { get; set; }
    /// <summary>
    /// Gets or sets the size of the plugin file in bytes.
    /// </summary>
    public required long FileSize { get; set; }
    /// <summary>
    /// Gets or sets the last modified date and time of the plugin file in UTC.
    /// </summary>
    public required DateTime ModifiedAtUtc { get; set; }
    /// <summary>
    /// Gets or sets a value indicating whether the plugin is valid.
    /// </summary>
    public required bool IsValid { get; set; }
    /// <summary>
    /// Gets or sets the date and time the plugin was discovered in UTC.
    /// </summary>
    public required DateTime DiscoveredAtUtc { get; set; }

    /// <summary>
    /// Gets or sets the version of the plugin.
    /// </summary>
    public string? Version { get; set; }
    /// <summary>
    /// Gets or sets the product name of the plugin.
    /// </summary>
    public string? ProductName { get; set; }
    /// <summary>
    /// Gets or sets the company that produced the plugin.
    /// </summary>
    public string? Company { get; set; }
    /// <summary>
    /// Gets or sets the description of the plugin.
    /// </summary>
    public string? Description { get; set; }
    /// <summary>
    /// Gets the list of custom attributes found in the plugin assembly.
    /// </summary>
    public List<string> CustomAttributes { get; } = [];

    /// <summary>
    /// Returns a string representation of the plugin candidate information.
    /// </summary>
    /// <returns>A string containing the file name, assembly name, version, and validity status.</returns>
    public override string ToString()
    {
        return $"PluginCandidateInfo: FileName={FileName}, AssemblyName={AssemblyName}, Version={Version ?? "null"}, IsValid={IsValid}";
    }
}

/// <summary>
/// Filter criteria for plugin discovery.
/// </summary>
public sealed class PluginDiscoveryFilter
{
    /// <summary>
    /// Gets or sets a value indicating whether to filter only valid plugins.
    /// </summary>
    public bool ValidOnly { get; set; } = true;
    /// <summary>
    /// Gets or sets the minimum version string to filter plugins by.
    /// </summary>
    public string? MinimumVersionInfo { get; set; }
    /// <summary>
    /// Gets or sets the regular expression pattern to filter plugins by name.
    /// </summary>
    public string? NamePattern { get; set; }
    /// <summary>
    /// Gets or sets the maximum time a single name match may run. A match that exceeds it is treated as a non-match
    /// and logged as a warning. Must be positive; the default is 200 milliseconds.
    /// </summary>
    public TimeSpan NamePatternTimeout { get; set; } = TimeSpan.FromMilliseconds(200);
    /// <summary>
    /// Gets or sets a value that makes <see cref="NamePattern"/> match case-insensitively using invariant culture rules.
    /// </summary>
    public bool NamePatternIgnoreCase { get; set; }
    /// <summary>
    /// Gets or sets the maximum allowed file size in bytes for a plugin.
    /// </summary>
    public long? MaxFileSizeBytes { get; set; }

    /// <summary>
    /// Returns a string representation of the active filter criteria.
    /// </summary>
    /// <returns>A string containing the valid-only flag, minimum version, name pattern, and maximum file size.</returns>
    public override string ToString()
    {
        return $"PluginDiscoveryFilter: ValidOnly={ValidOnly}, MinimumVersionInfo={MinimumVersionInfo ?? "null"}, NamePattern={NamePattern ?? "null"}, MaxFileSizeBytes={MaxFileSizeBytes?.ToString() ?? "null"}";
    }
}

/// <summary>
/// Statistics from plugin discovery.
/// </summary>
public sealed class DiscoveryStatistics
{
    /// <summary>
    /// Gets or sets the total number of plugin candidates discovered.
    /// </summary>
    public int TotalCandidates { get; set; }
    /// <summary>
    /// Gets or sets the number of valid plugins discovered.
    /// </summary>
    public int ValidPlugins { get; set; }
    /// <summary>
    /// Gets or sets the number of invalid plugins discovered.
    /// </summary>
    public int InvalidPlugins { get; set; }
    /// <summary>
    /// Gets or sets the total size of all discovered plugins in bytes.
    /// </summary>
    public long TotalSizeBytes { get; set; }
    /// <summary>
    /// Gets or sets the date and time the statistics were generated in UTC.
    /// </summary>
    public DateTime DiscoveredAtUtc { get; set; }

    /// <summary>
    /// Gets the percentage of valid plugins out of the total candidates.
    /// </summary>
    public double ValidPercentage => TotalCandidates > 0
        ? (ValidPlugins / (double)TotalCandidates) * 100
        : 0;

    /// <summary>
    /// Returns a string representation of the discovery statistics.
    /// </summary>
    /// <returns>A string containing the total, valid, and invalid plugin counts.</returns>
    public override string ToString()
    {
        return $"DiscoveryStatistics: TotalCandidates={TotalCandidates}, ValidPlugins={ValidPlugins}, InvalidPlugins={InvalidPlugins}";
    }
}
