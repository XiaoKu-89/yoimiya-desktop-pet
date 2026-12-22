using System;
using System.IO;

namespace XiaoGongPet;

internal static class AppPaths
{
    // The environment variable is an explicit test hook; normal runs use LocalAppData.
    public static string DataDirectory
    {
        get
        {
            string? overridden = Environment.GetEnvironmentVariable("XIAOGONG_PET_DATA_DIR");
            if (!string.IsNullOrWhiteSpace(overridden))
            {
                return overridden;
            }

            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "XiaoGongPet");
        }
    }

    public static string SettingsFile => Path.Combine(DataDirectory, "settings.json");
    public static string LogFile => Path.Combine(DataDirectory, "pet.log");
    public static string AppDirectory => AppContext.BaseDirectory;
}
