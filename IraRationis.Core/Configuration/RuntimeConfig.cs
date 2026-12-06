// /*
//  * @file RuntimeConfig.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Core\Configuration\RuntimeConfig.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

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
        var explicitPath = GetEnvironment(key: ConfigPathKey);
        var path = explicitPath ?? DefaultConfigFileName;

        var source = File.Exists(path: path)
            ? path
            : null;

        if (source is null && explicitPath is not null)
        {
            throw new FileNotFoundException(
                message: "Configured TOML file does not exist.",
                fileName: path);
        }

        var document = source is null
            ? new ConfigDocument()
            : TomlSerializer.Deserialize(
                toml: File.ReadAllText(path: source),
                typeInfo: ConfigContext.Default.ConfigDocument)
            ?? throw new InvalidDataException(message: "Empty configuration document.");

        return Resolve(
            paths: document.Paths,
            source: source,
            environment: GetEnvironment);
    }

    public static RuntimeConfig Resolve(
        ConfigPaths paths,
        string? source,
        Func<string, string?> environment)
    {
        var local = Environment.GetFolderPath(folder: Environment.SpecialFolder.LocalApplicationData);

        var root = Path.Combine(
            path1: local,
            path2: ApplicationDataDirectoryName);

        var testTitles = NonEmpty(value: environment(arg: TestTitlesKey));

        var titles = testTitles?.Split(
                separator: Path.PathSeparator,
                options: StringSplitOptions.RemoveEmptyEntries)
            ?? paths.TestTitles;

        return new RuntimeConfig(
            GameDirectory: NonEmpty(value: environment(arg: GameDirectoryKey)) ?? paths.GameDirectory,
            CacheDirectory: NonEmpty(value: environment(arg: CacheDirectoryKey))
            ?? paths.CacheDirectory
            ?? Path.Combine(
                path1: root,
                path2: DefaultCacheDirectoryName),
            DataDirectory: NonEmpty(value: environment(arg: DataDirectoryKey))
            ?? paths.DataDirectory
            ?? Path.Combine(
                path1: root,
                path2: DefaultDataDirectoryName),
            TestTitles: titles,
            Source: source);
    }

    public string RequireGameDirectory()
    {
        return GameDirectory
            ?? throw new InvalidOperationException(message: "Configure IRX_GAME_DIR or [paths].game_dir.");
    }

    public string CacheSubdirectory(
        string name)
    {
        return CreateSubdirectory(
            root: CacheDirectory,
            name: name);
    }

    public string DataSubdirectory(
        string name)
    {
        return CreateSubdirectory(
            root: DataDirectory,
            name: name);
    }

    private static string CreateSubdirectory(
        string root,
        string name)
    {
        var path = AssetPolicy.EnsureOutsideRepository(
            path: Path.Combine(
                path1: root,
                path2: name));

        Directory.CreateDirectory(path: path);

        return path;
    }

    private static string? GetEnvironment(
        string key)
    {
        return NonEmpty(value: Environment.GetEnvironmentVariable(variable: $"{ConfigurationEnvironmentPrefix}{key}"))
            ?? NonEmpty(value: Environment.GetEnvironmentVariable(variable: $"{LegacyEnvironmentPrefix}{key}"));
    }

    private static string? NonEmpty(
        string? value)
    {
        return string.IsNullOrEmpty(value: value)
            ? null
            : value;
    }
}
