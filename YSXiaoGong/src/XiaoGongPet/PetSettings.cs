using System;
using System.IO;
using System.Text;
using System.Text.Json;

namespace XiaoGongPet;

internal sealed class PetSettings
{
    public int Version { get; set; } = 1;
    public int SizeIndex { get; set; } = 1;
    public bool Pinned { get; set; }

    // Physical screen pixels. Validated and clamped against current monitors on load.
    public int? X { get; set; }
    public int? Y { get; set; }
}

internal static class SettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    public static PetSettings Load()
    {
        try
        {
            string path = AppPaths.SettingsFile;
            if (!File.Exists(path))
            {
                return new PetSettings();
            }

            PetSettings? settings = JsonSerializer.Deserialize<PetSettings>(File.ReadAllText(path), JsonOptions);
            if (settings is null)
            {
                return new PetSettings();
            }

            if (settings.SizeIndex < 0 || settings.SizeIndex > 2)
            {
                settings.SizeIndex = 1;
            }

            return settings;
        }
        catch (Exception ex)
        {
            AppLog.Error("读取设置失败，使用默认值", ex);
            return new PetSettings();
        }
    }

    public static void Save(PetSettings settings)
    {
        try
        {
            Directory.CreateDirectory(AppPaths.DataDirectory);
            string path = AppPaths.SettingsFile;
            string temporary = path + ".tmp";
            string json = JsonSerializer.Serialize(settings, JsonOptions);
            File.WriteAllText(temporary, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.Move(temporary, path, overwrite: true);
        }
        catch (Exception ex)
        {
            AppLog.Error("保存设置失败", ex);
        }
    }
}
