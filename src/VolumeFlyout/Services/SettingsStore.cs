using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace VolumeFlyout.Services;

public sealed class AppSettings
{
    public string Appearance { get; set; } = "glass";

    public bool HideNativeOsd { get; set; }

    [JsonIgnore]
    public bool IsAcrylic => string.Equals(Appearance, "acrylic", StringComparison.OrdinalIgnoreCase);
}

/// <summary>%LocalAppData%\VolumeFlyout\settings.json. Чтение при старте, запись по изменению из трея.</summary>
public sealed class SettingsStore
{
    private static readonly string Dir =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VolumeFlyout");
    private static readonly string FilePath = Path.Combine(Dir, "settings.json");

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public AppSettings Current { get; }

    public SettingsStore()
    {
        Current = Load();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Dir);
            var json = JsonSerializer.Serialize(Current, JsonOptions);
            var temp = FilePath + ".tmp";
            File.WriteAllText(temp, json);
            File.Move(temp, FilePath, overwrite: true);
        }
        catch (Exception ex)
        {
            Log.Error("SettingsStore.Save", ex);
        }
    }

    private static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath));
                if (settings is not null)
                {
                    return settings;
                }
            }
        }
        catch (Exception ex)
        {
            Log.Error("SettingsStore.Load", ex);
        }

        return new AppSettings();
    }
}