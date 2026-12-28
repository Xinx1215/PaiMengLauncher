/*
Copyright (c) PaiMengLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using System.Text;
using PaiMengLauncher.Services;

namespace PaiMengLauncher.Helpers;

/// <summary>
/// Keeps the on-disk main-plugin package in step with the renamed launcher. Older releases used
/// FuFuPlugin/FufuLauncher.UnlockerIsland.dll; builds in between used the PaiMengLauncher names.
/// Only the main-plugin package is migrated here. Lightweight plugins keep their original names.
/// </summary>
public static class MainPluginPackageMigration
{
    public const string LegacyFolderName = "FuFuPlugin";
    public const string LegacyDllName = "FufuLauncher.UnlockerIsland.dll";
    public const string IntermediateDllName = "PaiMengLauncher.UnlockerIsland.dll";

    private static readonly string[] LegacyDefaultNames =
    {
        "FuFuPlugin",
        "PaiMengLauncher-Plugin"
    };

    /// <summary>Runs once at application startup, before any plugin directory is scanned.</summary>
    public static void MigrateLegacyPluginInstall()
    {
        try
        {
            string pluginsRoot = Path.Combine(AppContext.BaseDirectory, "Plugins");
            string legacyDir = Path.Combine(pluginsRoot, LegacyFolderName);
            string currentDir = LightweightPluginService.MainPluginDir;

            if (Directory.Exists(legacyDir))
            {
                if (!Directory.Exists(currentDir))
                {
                    try
                    {
                        Directory.CreateDirectory(pluginsRoot);
                        Directory.Move(legacyDir, currentDir);
                        DebugLog.Info("MainPluginMigration",
                            $"[MainPluginMigration] Moved main plugin directory '{legacyDir}' -> '{currentDir}'");
                    }
                    catch (Exception ex)
                    {
                        // The old DLL may still be loaded by a running game. A read-only copy gives
                        // the next launch the new canonical package without destroying the old one.
                        DebugLog.Info("MainPluginMigration",
                            $"[MainPluginMigration] Directory move failed, copying instead: {ex.Message}");
                        TryCopyDirectory(legacyDir, currentDir);
                    }
                }
                else if (!Directory.EnumerateFileSystemEntries(currentDir).Any())
                {
                    try
                    {
                        Directory.Delete(currentDir, false);
                        Directory.Move(legacyDir, currentDir);
                        DebugLog.Info("MainPluginMigration",
                            $"[MainPluginMigration] Replaced empty main plugin directory with legacy package");
                    }
                    catch (Exception ex)
                    {
                        DebugLog.Info("MainPluginMigration",
                            $"[MainPluginMigration] Failed to replace empty directory: {ex.Message}");
                        TryCopyDirectory(legacyDir, currentDir);
                    }
                }
                else if (!Directory.EnumerateFileSystemEntries(legacyDir).Any())
                {
                    try
                    {
                        Directory.Delete(legacyDir, false);
                        DebugLog.Info("MainPluginMigration",
                            "[MainPluginMigration] Removed empty legacy main plugin directory");
                    }
                    catch (Exception ex)
                    {
                        DebugLog.Info("MainPluginMigration",
                            $"[MainPluginMigration] Failed to remove empty legacy directory: {ex.Message}");
                    }
                }
                else
                {
                    // Never overwrite a populated canonical installation. The legacy folder is
                    // reserved and ignored by discovery, so it cannot be loaded twice.
                    DebugLog.Info("MainPluginMigration",
                        $"[MainPluginMigration] Canonical package already present; retained legacy folder for recovery");
                }
            }

            if (Directory.Exists(currentDir))
            {
                NormalizeInstalledDirectory(currentDir);
            }
        }
        catch (Exception ex)
        {
            DebugLog.Info("MainPluginMigration", $"[MainPluginMigration] Migration failed: {ex}");
        }
    }

    /// <summary>
    /// Normalizes a freshly extracted/downloaded main-plugin directory. The upstream package may
    /// still contain the former DLL name and an old [General] File/Name entry even though the
    /// launcher now installs it under PaiMengPlugin.
    /// </summary>
    public static bool NormalizeInstalledDirectory(string pluginDirectory)
    {
        try
        {
            if (!Directory.Exists(pluginDirectory)) return false;

            // Move the active module first, then its disabled variants.
            MoveLegacyFile(pluginDirectory, LegacyDllName, LightweightPluginService.MainPluginDllName);
            MoveLegacyFile(pluginDirectory, IntermediateDllName, LightweightPluginService.MainPluginDllName);
            MoveLegacyFile(pluginDirectory, LegacyDllName + ".disabled",
                LightweightPluginService.MainPluginDllName + ".disabled");
            MoveLegacyFile(pluginDirectory, IntermediateDllName + ".disabled",
                LightweightPluginService.MainPluginDllName + ".disabled");
            MoveLegacyFile(pluginDirectory, Path.GetFileNameWithoutExtension(LegacyDllName) + ".disabled",
                Path.GetFileNameWithoutExtension(LightweightPluginService.MainPluginDllName) + ".disabled");
            MoveLegacyFile(pluginDirectory, Path.GetFileNameWithoutExtension(IntermediateDllName) + ".disabled",
                Path.GetFileNameWithoutExtension(LightweightPluginService.MainPluginDllName) + ".disabled");

            string configPath = Path.Combine(pluginDirectory, "config.ini");
            if (File.Exists(configPath))
            {
                NormalizeManifest(configPath);
            }
            return true;
        }
        catch (Exception ex)
        {
            DebugLog.Info("MainPluginMigration",
                $"[MainPluginMigration] Failed to normalize '{pluginDirectory}': {ex.Message}");
            return false;
        }
    }

    private static void MoveLegacyFile(string directory, string oldName, string newName)
    {
        if (oldName.Equals(newName, StringComparison.OrdinalIgnoreCase)) return;
        string source = Path.Combine(directory, oldName);
        if (!File.Exists(source)) return;

        string destination = Path.Combine(directory, newName);
        if (!File.Exists(destination))
        {
            File.Move(source, destination);
            DebugLog.Info("MainPluginMigration",
                $"[MainPluginMigration] Renamed '{oldName}' -> '{newName}'");
            return;
        }

        // Keep an unexpected duplicate as a non-loadable backup. The canonical module wins.
        string backup = source + ".legacy";
        File.Move(source, backup, true);
        DebugLog.Info("MainPluginMigration",
            $"[MainPluginMigration] Kept duplicate '{oldName}' as '{Path.GetFileName(backup)}'");
    }

    private static bool IsLegacyModuleName(string value)
    {
        string file = Path.GetFileName(value.Trim().Trim('"'));
        string stem = Path.GetFileNameWithoutExtension(file);
        return file.Equals(LegacyDllName, StringComparison.OrdinalIgnoreCase) ||
               file.Equals(IntermediateDllName, StringComparison.OrdinalIgnoreCase) ||
               file.Equals("FuFuPlugin.dll", StringComparison.OrdinalIgnoreCase) ||
               stem.Equals(Path.GetFileNameWithoutExtension(LegacyDllName), StringComparison.OrdinalIgnoreCase) ||
               stem.Equals(Path.GetFileNameWithoutExtension(IntermediateDllName), StringComparison.OrdinalIgnoreCase) ||
               stem.Equals("FuFuPlugin", StringComparison.OrdinalIgnoreCase);
    }

    private static void NormalizeManifest(string configPath)
    {
        byte[] bytes = File.ReadAllBytes(configPath);
        bool hasBom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
        string text = Encoding.UTF8.GetString(bytes, hasBom ? 3 : 0, bytes.Length - (hasBom ? 3 : 0));
        if (text.Length == 0) return;

        string newline = text.Contains("\r\n") ? "\r\n" : "\n";
        string[] lines = text.Replace("\r\n", "\n").Split('\n');
        bool inGeneral = false;
        bool inCustomTitle = false;
        bool changed = false;
        for (int i = 0; i < lines.Length; i++)
        {
            string trimmed = lines[i].Trim();
            if (trimmed.StartsWith("[") && trimmed.EndsWith("]"))
            {
                inGeneral = trimmed.Equals("[General]", StringComparison.OrdinalIgnoreCase);
                inCustomTitle = trimmed.Equals("[CustomTitleText]", StringComparison.OrdinalIgnoreCase);
                continue;
            }
            int equals = lines[i].IndexOf('=');
            if (equals <= 0) continue;

            string key = lines[i][..equals].Trim();
            string value = lines[i][(equals + 1)..].Trim();
            string? replacement = null;
            if (inGeneral && key.Equals("File", StringComparison.OrdinalIgnoreCase) &&
                IsLegacyModuleName(value))
            {
                replacement = LightweightPluginService.MainPluginDllName;
            }
            else if (inGeneral && key.Equals("Name", StringComparison.OrdinalIgnoreCase) &&
                     LegacyDefaultNames.Contains(value.Trim('"'), StringComparer.OrdinalIgnoreCase))
            {
                replacement = "PaiMengPlugin";
            }
            else if (inCustomTitle && key.Equals("Value", StringComparison.OrdinalIgnoreCase) &&
                     value.Trim('"').Equals("Fufu" + "Launcher", StringComparison.OrdinalIgnoreCase))
            {
                // Only replace the untouched legacy default, never a user's custom title.
                replacement = "PaiMengLauncher";
            }

            if (replacement != null && !value.Equals(replacement, StringComparison.Ordinal))
            {
                lines[i] = lines[i][..(equals + 1)] + " " + replacement;
                changed = true;
            }
        }

        if (!changed) return;
        File.WriteAllText(configPath, string.Join(newline, lines), new UTF8Encoding(hasBom));
        DebugLog.Info("MainPluginMigration",
            $"[MainPluginMigration] Updated [General] module metadata in '{configPath}'");
    }

    private static void TryCopyDirectory(string sourceDir, string destinationDir)
    {
        try
        {
            Directory.CreateDirectory(destinationDir);
            foreach (string file in Directory.GetFiles(sourceDir))
            {
                string destination = Path.Combine(destinationDir, Path.GetFileName(file));
                if (!File.Exists(destination)) File.Copy(file, destination, false);
            }
            foreach (string directory in Directory.GetDirectories(sourceDir))
            {
                TryCopyDirectory(directory, Path.Combine(destinationDir, Path.GetFileName(directory)));
            }
        }
        catch (Exception ex)
        {
            DebugLog.Info("MainPluginMigration",
                $"[MainPluginMigration] Copy failed '{sourceDir}' -> '{destinationDir}': {ex.Message}");
        }
    }
}
