using System.Text.Json;
using System.Text.Json.Serialization;

namespace AudioDefaultSync;

internal sealed class Settings
{
    public bool Paused { get; set; }

    public bool ShowNotifications { get; set; } = true;

    [JsonIgnore]
    public Logger? Log { get; set; }

    public static Settings Load(Logger log)
    {
        try
        {
            if (File.Exists(AppPaths.SettingsFile))
            {
                string json = File.ReadAllText(AppPaths.SettingsFile);
                var loaded = JsonSerializer.Deserialize(json, SettingsJsonContext.Default.Settings);
                if (loaded is not null)
                {
                    loaded.Log = log;
                    return loaded;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            log.Warn($"settings could not be read, using defaults: {ex.Message}");
        }

        return new Settings { Log = log };
    }

    public void Save()
    {
        try
        {
            AppPaths.EnsureCreated();
            string json = JsonSerializer.Serialize(this, SettingsJsonContext.Default.Settings);
            File.WriteAllText(AppPaths.SettingsFile, json);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log?.Warn($"settings could not be saved: {ex.Message}");
        }
    }
}

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(Settings))]
internal sealed partial class SettingsJsonContext : JsonSerializerContext;
