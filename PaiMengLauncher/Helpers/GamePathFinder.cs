/*
Copyright (c) PaiMengLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using System.Diagnostics;
using Microsoft.Win32;

namespace PaiMengLauncher.Helpers
{
    public static class GamePathFinder
    {
        public static async Task<string?> FindGamePathAsync()
        {
            DebugLog.Info("GamePathFinder", "[Debug] FindGamePath start");
            try
            {
                var exeNames = await GameExeManager.GetExeNamesAsync();

                // 1. 米哈游启动器/旧版启动器可能写入的注册表位置。
                foreach (var subKey in new[]
                         {
                             @"Software\miHoYo\HYP\1_1\hk4e_cn",
                             @"Software\miHoYo\Genshin Impact",
                             @"Software\miHoYo\原神"
                         })
                {
                    using var key = Registry.CurrentUser.OpenSubKey(subKey);
                    var value = key?.GetValue("GameInstallPath")?.ToString();
                    if (string.IsNullOrWhiteSpace(value)) continue;

                    foreach (var candidate in new[]
                             {
                                 Path.Combine(value, "Genshin Impact Game"),
                                 value?.TrimEnd('\\')
                             })
                    {
                        var found = TryMatch(exeNames, candidate);
                        if (found != null) return found;
                    }
                }

                // 2. 常见安装布局（国服 miHoYo Launcher、原版独立安装包、国际服 HoYoPlay）。
                var guesses = new List<string>();
                foreach (var drive in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady))
                {
                    var r = drive.RootDirectory.FullName;
                    guesses.AddRange(new[]
                    {
                        Path.Combine(r, "米哈游", "miHoYo Launcher", "games", "Genshin Impact Game"),
                        Path.Combine(r, "米哈游", "Genshin Impact Game"),
                        Path.Combine(r, "miHoYo Launcher", "games", "Genshin Impact Game"),
                        Path.Combine(r, "Program Files", "miHoYo Launcher", "games", "Genshin Impact Game"),
                        Path.Combine(r, "Program Files", "米哈游", "miHoYo Launcher", "games", "Genshin Impact Game"),
                        Path.Combine(r, "Program Files (x86)", "miHoYo Launcher", "games", "Genshin Impact Game"),
                        Path.Combine(r, "Program Files", "Genshin Impact", "Genshin Impact Game"),
                        Path.Combine(r, "Program Files (x86)", "Genshin Impact", "Genshin Impact Game"),
                        Path.Combine(r, "Genshin Impact", "Genshin Impact Game"),
                        Path.Combine(r, "Games", "Genshin Impact", "Genshin Impact Game"),
                        Path.Combine(r, "游戏", "Genshin Impact Game"),
                        Path.Combine(r, "HoYoPlay", "games", "Genshin Impact Game")
                    });
                }

                foreach (var basePath in guesses.Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    var found = TryMatch(exeNames, basePath);
                    if (found != null) return found;
                }

                // 3. 最后做有界的目录探测：只看各磁盘顶层里与米哈游/原神/游戏相关的目录。
                var scanned = await Task.Run(() => ScanLikelyRoots(exeNames));
                if (scanned != null)
                {
                    DebugLog.Info("GamePathFinder", $"[Debug] Game found by bounded scan: {scanned}");
                    return scanned;
                }
            }
            catch (Exception ex)
            {
                DebugLog.Info("GamePathFinder", $"[Debug] FindGamePath exception: {ex.Message}");
            }

            DebugLog.Info("GamePathFinder", "[Debug] FindGamePath found no path, returning null.");
            return null;
        }

        private static string? TryMatch(IEnumerable<string> exeNames, string? folder)
        {
            if (string.IsNullOrWhiteSpace(folder)) return null;
            try
            {
                if (!Directory.Exists(folder)) return null;
                foreach (var exeName in exeNames)
                {
                    var exePath = Path.Combine(folder, exeName);
                    if (File.Exists(exePath))
                    {
                        DebugLog.Info("GamePathFinder", $"[Debug] Game executable found: {exePath}");
                        return Path.GetDirectoryName(exePath);
                    }
                }
            }
            catch { }
            return null;
        }

        private static string? ScanLikelyRoots(List<string> exeNames)
        {
            var keywords = new[] { "米哈游", "原神", "miHoYo", "mihoyo", "hoyoverse", "hoyoplay", "genshin", "游戏", "games" };
            var skip = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "Windows", "Windows.old", "ProgramData", "Recovery", "PerfLogs", "$Recycle.Bin", "System Volume Information",
                "Users", "Documents and Settings", "Config.Msi", "MSOCache", "node_modules", ".git", "AppData", "WinSxS"
            };
            var queue = new Queue<(string Path, int Depth)>();
            var visited = 0;

            foreach (var drive in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady))
            {
                try
                {
                    foreach (var dir in Directory.EnumerateDirectories(drive.RootDirectory.FullName))
                    {
                        var name = Path.GetFileName(dir);
                        if (skip.Contains(name)) continue;
                        if (keywords.Any(k => name.Contains(k, StringComparison.OrdinalIgnoreCase)))
                            queue.Enqueue((dir, 0));
                    }
                }
                catch { }
            }

            while (queue.Count > 0 && visited < 12000)
            {
                var (dir, depth) = queue.Dequeue();
                visited++;
                var exact = TryMatch(exeNames, dir);
                if (exact != null) return exact;
                if (depth >= 6) continue;
                try
                {
                    foreach (var info in new DirectoryInfo(dir).EnumerateDirectories())
                    {
                        if ((info.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                        if (skip.Contains(info.Name)) continue;
                        queue.Enqueue((info.FullName, depth + 1));
                    }
                }
                catch { }
            }
            return null;
        }
    }
}
