/*
Copyright (c) PaiMengLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace PaiMengLauncher.Helpers;

public static class GameProcessHelper
{
    private const int ErrorAccessDenied = 5;

    public static async Task<bool> IsGameRunningAsync()
    {
        try
        {
            var exeNames = await GetConfiguredProcessNamesAsync().ConfigureAwait(false);

            foreach (var exeName in exeNames)
            {
                var processName = Path.GetFileNameWithoutExtension(exeName);
                if (HasRunningProcess(processName))
                {
                    return true;
                }
            }
        }
        catch (Exception ex)
        {
            DebugLog.Info("GameProcessHelper", $"[GameProcessHelper] Failed to check game process: {ex.Message}");
        }

        return false;
    }

    public static async Task<string[]> GetConfiguredProcessNamesAsync()
    {
        var exeNames = await GameExeManager.GetExeNamesAsync().ConfigureAwait(false);
        return exeNames.Select(Path.GetFileNameWithoutExtension)
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    /// <summary>
    /// Checks the foreground window owner against the already resolved game process names.
    /// This avoids treating a background game as active while the user is typing in another app.
    /// </summary>
    public static bool IsGameForeground(IReadOnlyCollection<string> processNames)
    {
        if (processNames.Count == 0)
            return false;
        try
        {
            IntPtr foreground = GetForegroundWindow();
            if (foreground == IntPtr.Zero)
                return false;
            _ = GetWindowThreadProcessId(foreground, out uint processId);
            if (processId == 0)
                return false;
            using var process = Process.GetProcessById(checked((int)processId));
            return processNames.Contains(process.ProcessName, StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException
                                       or Win32Exception or NotSupportedException or OverflowException)
        {
            return false;
        }
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    public static bool HasRunningProcess(string? processName)
    {
        if (string.IsNullOrWhiteSpace(processName))
        {
            return false;
        }

        var processes = Process.GetProcessesByName(processName);
        var running = false;

        foreach (var process in processes)
        {
            using (process)
            {
                if (running)
                {
                    continue;
                }

                if (IsProcessAlive(() => process.HasExited))
                {
                    running = true;
                }
            }
        }

        return running;
    }

    internal static bool IsProcessAlive(Func<bool> hasExitedProbe)
    {
        try
        {
            return !hasExitedProbe();
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorAccessDenied)
        {
            // Access denied on HasExited indicates a running elevated/protected process (e.g. UAC or HoYoKProtect).
            return true;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
        catch (Win32Exception)
        {
            return false;
        }
    }
}
