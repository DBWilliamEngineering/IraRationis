// SPDX-License-Identifier: GPL-3.0-or-later
// Adapted from Zettrox/ztrx crates/victory-core/src/config.rs.

using IraRationis.Core.Assets;
using IraRationis.Core.Configuration.Models;
using Tomlyn;

namespace IraRationis.Core.Configuration;

public sealed record RuntimeConfig(
    string? GameDirectory,
    string CacheDirectory,
    string DataDirectory,
    IReadOnlyList<string> TestTitles,
    string? Source)
{
    // Public configuration names and compatibility defaults; keep their values stable.
    private const string ConfigPathKey = "CONFIG";
    private const string GameDirectoryKey = "GAME_DIR";
    private const string CacheDirectoryKey = "CACHE_DIR";
    private const string DataDirectoryKey = "DATA_DIR";
    private const string TestTitlesKey = "TEST_TITLES";
    private const string DefaultConfigFileName = "victory.toml";
    private const string ApplicationDataDirectoryName = "IraRationis";
    private const string DefaultCacheDirectoryName = "cache";
    private const string DefaultDataDirectoryName = "data";
    private const string ConfigurationEnvironmentPrefix = "IRX_";
    private const string LegacyEnvironmentPrefix = "VICTORY_";

    public static RuntimeConfig Load()
    {
        var explicitPath = GetEnvironment(ConfigPathKey);
        var path = explicitPath ?? DefaultConfigFileName;
        var source = File.Exists(path) ? path : null;

        if (source is null && explicitPath is not null)
        {
            throw new FileNotFoundException("Configured TOML file does not exist.", path);
        }

        var document = source is null
            ? new ConfigDocument()
            : TomlSerializer.Deserialize(File.ReadAllText(source), ConfigContext.Default.ConfigDocument)
              ?? throw new InvalidDataException("Empty configuration document.");

        return Resolve(document.Paths, source, GetEnvironment);
    }

    public static RuntimeConfig Resolve(ConfigPaths paths, string? source, Func<string, string?> environment)
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var root = Path.Combine(local, ApplicationDataDirectoryName);
        var testTitles = NonEmpty(environment(TestTitlesKey));
        var titles = testTitles?.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries) ?? paths.TestTitles;

        return new RuntimeConfig(
            NonEmpty(environment(GameDirectoryKey)) ?? paths.GameDirectory,
            NonEmpty(environment(CacheDirectoryKey)) ?? paths.CacheDirectory ?? Path.Combine(root, DefaultCacheDirectoryName),
            NonEmpty(environment(DataDirectoryKey)) ?? paths.DataDirectory ?? Path.Combine(root, DefaultDataDirectoryName),
            titles,
            source);
    }

    public string RequireGameDirectory()
    {
        return GameDirectory ?? throw new InvalidOperationException("Configure IRX_GAME_DIR or [paths].game_dir.");
    }

    public string CacheSubdirectory(string name)
    {
        return CreateSubdirectory(CacheDirectory, name);
    }

    public string DataSubdirectory(string name)
    {
        return CreateSubdirectory(DataDirectory, name);
    }

    private static string CreateSubdirectory(string root, string name)
    {
        var path = AssetPolicy.EnsureOutsideRepository(Path.Combine(root, name));

        Directory.CreateDirectory(path);

        return path;
    }

    private static string? GetEnvironment(string key)
    {
        return NonEmpty(Environment.GetEnvironmentVariable($"{ConfigurationEnvironmentPrefix}{key}"))
               ?? NonEmpty(Environment.GetEnvironmentVariable($"{LegacyEnvironmentPrefix}{key}"));
    }

    private static string? NonEmpty(string? value)
    {
        return string.IsNullOrEmpty(value) ? null : value;
    }
}
