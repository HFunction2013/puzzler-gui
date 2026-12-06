using System.Text.Json;
using System.Text.Json.Serialization;

namespace PuzzlerGui.Services;

public sealed class AppSettings
{
    [JsonPropertyName("solverPath")]
    public string? SolverPath { get; set; }

    [JsonPropertyName("recentFiles")]
    public List<string> RecentFiles { get; set; } = new();

    /// <summary>"System", "Light" or "Dark".</summary>
    [JsonPropertyName("theme")]
    public string Theme { get; set; } = "System";

    /// <summary>"en", "zh-CN", "zh-TW" or "ja". Empty follows the system locale.</summary>
    [JsonPropertyName("language")]
    public string Language { get; set; } = string.Empty;

    /// <summary>"even", "balanced" or "uneven": how random puzzles split pieces by size.</summary>
    [JsonPropertyName("randomPieceSizing")]
    public string RandomPieceSizing { get; set; } = RandomPieceSizingModes.Uneven;
}

/// <summary>Supported piece-size modes for random puzzle generation.</summary>
public static class RandomPieceSizingModes
{
    public const string Even = "even";
    public const string Balanced = "balanced";
    public const string Uneven = "uneven";

    /// <summary>Returns the given mode if known, otherwise <see cref="Uneven"/>.</summary>
    public static string Normalize(string? mode) => mode switch
    {
        Even => Even,
        Balanced => Balanced,
        _ => Uneven,
    };
}

public static class SettingsStore
{
    public static string ConfigDirectory
    {
        get
        {
            if (OperatingSystem.IsWindows())
            {
                var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                return Path.Combine(appData, "puzzler-gui");
            }

            var xdg = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
            if (!string.IsNullOrWhiteSpace(xdg))
            {
                return Path.Combine(xdg, "puzzler-gui");
            }

            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return Path.Combine(home, ".config", "puzzler-gui");
        }
    }

    public static string SettingsFile => Path.Combine(ConfigDirectory, "settings.json");

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(SettingsFile))
            {
                var json = File.ReadAllText(SettingsFile);
                var settings = JsonSerializer.Deserialize(json, AppJsonSerializerContext.Default.AppSettings);
                if (settings is not null)
                {
                    return settings;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // Fall back to defaults; settings are not critical.
        }

        return new AppSettings();
    }

    public static void Save(AppSettings settings)
    {
        try
        {
            Directory.CreateDirectory(ConfigDirectory);
            File.WriteAllText(SettingsFile, JsonSerializer.Serialize(settings, AppJsonSerializerContext.Default.AppSettings));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Settings are not critical; ignore disk failures.
        }
    }
}
