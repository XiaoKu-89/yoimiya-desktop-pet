using System;
using System.IO;
using Microsoft.Win32;

namespace XiaoGongPet;

internal enum AutoStartState
{
    Disabled,
    CurrentVersion,
    OtherProgram
}

internal static class AutoStartManager
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "XiaoGongPet";

    public static AutoStartState GetState()
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            string? value = key?.GetValue(ValueName) as string;
            if (string.IsNullOrWhiteSpace(value))
            {
                return AutoStartState.Disabled;
            }

            string executable = ExtractExecutable(value).Trim();
            string current = Environment.ProcessPath ?? Path.Combine(AppPaths.AppDirectory, "XiaoGongPet.exe");
            return string.Equals(Path.GetFullPath(executable), Path.GetFullPath(current), StringComparison.OrdinalIgnoreCase)
                ? AutoStartState.CurrentVersion
                : AutoStartState.OtherProgram;
        }
        catch (Exception ex)
        {
            AppLog.Error("读取开机自启状态失败", ex);
            return AutoStartState.Disabled;
        }
    }

    public static void Toggle()
    {
        using RegistryKey key = Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true)
            ?? throw new InvalidOperationException("无法打开当前用户的开机启动注册表项。");

        if (GetState() == AutoStartState.CurrentVersion)
        {
            key.DeleteValue(ValueName, throwOnMissingValue: false);
            return;
        }

        string executable = Environment.ProcessPath ?? Path.Combine(AppPaths.AppDirectory, "XiaoGongPet.exe");
        key.SetValue(ValueName, "\"" + executable + "\"", RegistryValueKind.String);
    }

    private static string ExtractExecutable(string command)
    {
        string value = command.Trim();
        if (value.StartsWith('"'))
        {
            int closingQuote = value.IndexOf('"', 1);
            return closingQuote > 1 ? value[1..closingQuote] : value.Trim('"');
        }

        return value;
    }
}
