using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Lumen.Core;

public static class SystemPower
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValue = "Lumen";

    /// <summary>Starts a normal Windows shutdown. With <paramref name="force"/> apps are closed without asking.</summary>
    public static bool Shutdown(bool force, out string? error)
    {
        error = null;
        try
        {
            var exe = Path.Combine(Environment.SystemDirectory, "shutdown.exe");
            var psi = new ProcessStartInfo(exe, force ? "/s /f /t 0" : "/s /t 0")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
            };
            using var p = Process.Start(psi);
            if (p == null) { error = "Не удалось запустить shutdown.exe"; return false; }
            if (p.WaitForExit(10000) && p.ExitCode != 0)
            {
                error = $"Windows отклонила выключение (код {p.ExitCode})";
                return false;
            }
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    public static bool Sleep(out string? error)
    {
        error = null;
        try
        {
            if (SetSuspendState(false, false, false)) return true;
            error = $"Windows отклонила переход в сон (код {Marshal.GetLastWin32Error()})";
            return false;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    public static bool IsAutostartEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(RunValue) is string;
        }
        catch { return false; }
    }

    public static bool SetAutostart(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey, true);
            if (enabled)
            {
                var exe = Environment.ProcessPath;
                if (string.IsNullOrEmpty(exe)) return false;
                key.SetValue(RunValue, $"\"{exe}\" --tray");
            }
            else
            {
                key.DeleteValue(RunValue, false);
            }
            return true;
        }
        catch { return false; }
    }

    /// <summary>Keeps the Run entry pointing at the current exe if the user moved it.</summary>
    public static void RefreshAutostartPath()
    {
        if (IsAutostartEnabled()) SetAutostart(true);
    }

    [DllImport("powrprof.dll", SetLastError = true)]
    private static extern bool SetSuspendState(bool hibernate, bool forceCritical, bool disableWakeEvent);
}
