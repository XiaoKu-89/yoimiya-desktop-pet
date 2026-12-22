using System;
using System.IO;
using System.Text;

namespace XiaoGongPet;

internal static class AppLog
{
    private const long MaxLogBytes = 512 * 1024;
    private static readonly object Gate = new();

    public static void Error(string context, Exception exception)
    {
        WriteLine($"{context}: {exception}");
    }

    public static void Info(string message)
    {
        WriteLine(message);
    }

    private static void WriteLine(string message)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(AppPaths.DataDirectory);
                string path = AppPaths.LogFile;
                FileInfo info = new(path);
                if (info.Exists && info.Length > MaxLogBytes)
                {
                    File.Move(path, path + ".old", overwrite: true);
                }

                File.AppendAllText(
                    path,
                    $"[{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss}] {message}{Environment.NewLine}",
                    new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            }
        }
        catch
        {
            // Logging must never become a second failure.
        }
    }
}
