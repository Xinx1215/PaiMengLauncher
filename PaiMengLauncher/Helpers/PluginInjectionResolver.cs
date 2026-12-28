/*
Copyright (c) PaiMengLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using System.Text.Json;

namespace PaiMengLauncher.Helpers;

public readonly record struct PresetApplyResult(
    bool Applied,
    string PluginFolder,
    string PresetFilePath,
    string ConfigPath,
    string StateFilePath,
    string Reason);

public static class PluginInjectionResolver
{
    public const string MainPluginFolderName = "PaiMengPlugin";
    public const string MainPluginDllName = "PaiMengPlugin.dll";
    public const string LitePluginFolderName = "YuanShen-UnlockerLite";
    public const string LitePluginDllName = "YuanShen-UnlockerLite.dll";
    public const string LitePluginConfigName = "Config.ini";
    public const string FpsPluginFolderName = "FPS";

    public static bool ParseBoolSetting(string? raw, bool defaultValue = false)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return defaultValue;
        }

        var trimmed = raw.Trim().Trim('"');
        if (trimmed.Equals("true", StringComparison.OrdinalIgnoreCase) || trimmed == "1")
        {
            return true;
        }

        if (trimmed.Equals("false", StringComparison.OrdinalIgnoreCase) || trimmed == "0")
        {
            return false;
        }

        return defaultValue;
    }

    public static string ResolvePrimaryDllPath(
        string pluginsDir,
        bool isLightweightMode,
        string? defaultDllPath = null,
        Func<string, bool>? isPluginUsable = null)
    {
        var usable = isPluginUsable ?? (_ => true);
        var mainDllPath = Path.Combine(pluginsDir, MainPluginFolderName, MainPluginDllName);
        var liteDllPath = Path.Combine(pluginsDir, LitePluginFolderName, LitePluginDllName);

        var preferredDllPath = isLightweightMode ? liteDllPath : mainDllPath;
        if (IsUsableExistingDll(preferredDllPath, usable))
        {
            return preferredDllPath;
        }

        if (!string.IsNullOrWhiteSpace(defaultDllPath) && IsUsableExistingDll(defaultDllPath, usable))
        {
            return defaultDllPath;
        }

        var secondaryDllPath = isLightweightMode ? mainDllPath : liteDllPath;
        if (IsUsableExistingDll(secondaryDllPath, usable))
        {
            return secondaryDllPath;
        }

        try
        {
            if (Directory.Exists(pluginsDir))
            {
                var pluginDll = Directory.GetFiles(pluginsDir, "*.dll", SearchOption.AllDirectories)
                    .FirstOrDefault(file =>
                        !file.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase) &&
                        usable(file));

                if (!string.IsNullOrEmpty(pluginDll))
                {
                    return pluginDll;
                }
            }
        }
        catch (Exception ex)
        {
            DebugLog.Info("PluginInjectionResolver", $"[PluginInjectionResolver] Failed to scan plugins directory: {ex.Message}");
        }

        // Never return a path that was neither discovered nor verified to exist.
        return !string.IsNullOrWhiteSpace(defaultDllPath) && IsUsableExistingDll(defaultDllPath, usable)
            ? defaultDllPath
            : string.Empty;
    }

    /// <summary>
    /// Returns every local module enabled by a plugin's [General] File entry. Multiple plugins are
    /// independent modules and must all be mapped, rather than stopping after the first DLL.
    /// </summary>
    public static List<string> ResolveConfiguredDllPaths(string pluginsDir, Func<string, bool>? isPluginUsable = null)
    {
        var usable = isPluginUsable ?? (_ => true);
        var result = new List<string>();
        try
        {
            if (!Directory.Exists(pluginsDir)) return result;
            // A stable order makes the plan repeatable. Faults in one plugin's manifest must
            // not abort discovery for unrelated plugins that have not been visited yet.
            foreach (var directory in Directory.EnumerateDirectories(pluginsDir).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    // FuFuPlugin is a recovery source for one-time migration only. Never put its
                    // old assembly back into the launch plan alongside the canonical PaiMengPlugin.
                    if (Path.GetFileName(Path.TrimEndingDirectorySeparator(directory))
                        .Equals(MainPluginPackageMigration.LegacyFolderName, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    var configPath = ResolvePluginConfigPath(directory, pluginsDir);
                    if (!File.Exists(configPath)) continue;
                    var inGeneral = false;
                    string? fileName = null;
                    foreach (var raw in File.ReadLines(configPath))
                    {
                        var line = raw.Trim();
                        if (line.StartsWith("[") && line.EndsWith("]"))
                        {
                            inGeneral = line.Equals("[General]", StringComparison.OrdinalIgnoreCase);
                            continue;
                        }
                        if (!inGeneral || line.Length == 0 || line[0] == ';' || line[0] == '#') continue;
                        var eq = line.IndexOf('=');
                        if (eq <= 0) continue;
                        if (line[..eq].Trim().Equals("File", StringComparison.OrdinalIgnoreCase))
                        {
                            fileName = line[(eq + 1)..].Trim().Trim('"');
                            break;
                        }
                    }
                    if (string.IsNullOrWhiteSpace(fileName)) continue;
                    string fullPath;
                    try
                    {
                        fullPath = Path.GetFullPath(Path.IsPathRooted(fileName) ? fileName : Path.Combine(directory, fileName));
                        // Some plugin manifests omit the .dll suffix (for example
                        // "PaiMengPlugin"). Keep adding that suffix for compatibility.
                        // Older single-module loading appended the suffix implicitly; keep that
                        // compatibility when reading the multi-module manifest.
                        if (!fullPath.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                        {
                            fullPath += ".dll";
                        }
                    }
                    catch { continue; }
                    var root = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                    if (!fullPath.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue;
                    // File is a module owned by this plugin directory. Do not allow a
                    // nested bin\foo.dll to inherit the parent guard/compatibility state:
                    // compatibility is evaluated against the DLL's own directory.
                    var moduleDirectory = Path.GetDirectoryName(fullPath);
                    if (!string.Equals(Path.TrimEndingDirectorySeparator(moduleDirectory ?? string.Empty),
                            Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory)),
                            StringComparison.OrdinalIgnoreCase)) continue;
                    if (!fullPath.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) || !File.Exists(fullPath)) continue;
                    if (!usable(fullPath)) continue;
                    if (!result.Contains(fullPath, StringComparer.OrdinalIgnoreCase)) result.Add(fullPath);
                }
                catch (Exception ex)
                {
                    DebugLog.Info("PluginInjectionResolver", $"[PluginInjectionResolver] Skipped unreadable plugin manifest in '{directory}': {ex.Message}");
                }
            }
        }
        catch (Exception ex)
        {
            DebugLog.Info("PluginInjectionResolver", $"[PluginInjectionResolver] Failed to enumerate configured modules: {ex.Message}");
        }
        return result;
    }

    /// <summary>
    /// Builds the actual injection plan from enabled [General] File entries, with the selected
    /// canonical main/lite module promoted to the first slot. When no plugin is declared, only
    /// the launcher's own verified default module can be used; unrelated DLLs are never scanned.
    /// </summary>
    public static List<string> ResolveInjectionPlan(
        string pluginsDir,
        bool isLightweightMode,
        string? defaultDllPath = null,
        Func<string, bool>? isPluginUsable = null)
    {
        var usable = isPluginUsable ?? (_ => true);
        var paths = ResolveConfiguredDllPaths(pluginsDir, usable);
        var canonicalMainPath = Path.GetFullPath(Path.Combine(pluginsDir, MainPluginFolderName, MainPluginDllName));
        var canonicalLitePath = Path.GetFullPath(Path.Combine(pluginsDir, LitePluginFolderName, LitePluginDllName));
        // Main and lightweight are mutually exclusive launch modes. Enforce that in the plan
        // itself, not only by best-effort file renaming: an unreadable/read-only plugin folder
        // must not make a lightweight launch load the main plugin (or vice versa).
        var excludedModePath = isLightweightMode ? canonicalMainPath : canonicalLitePath;
        paths.RemoveAll(path => path.Equals(excludedModePath, StringComparison.OrdinalIgnoreCase));
        var preferredPath = Path.Combine(
            pluginsDir,
            isLightweightMode ? LitePluginFolderName : MainPluginFolderName,
            isLightweightMode ? LitePluginDllName : MainPluginDllName);
        if (IsUsableExistingDll(preferredPath, usable))
        {
            // The selected primary plugin has always been loaded even when its normalized
            // config omits the suffix or the manifest cannot be parsed. Only force the
            // canonical main/lite file verified above; never scan arbitrary helper DLLs.
            preferredPath = Path.GetFullPath(preferredPath);
            paths.RemoveAll(path => path.Equals(preferredPath, StringComparison.OrdinalIgnoreCase));
            if (isLightweightMode)
            {
                paths.RemoveAll(path => path.Equals(canonicalMainPath, StringComparison.OrdinalIgnoreCase));
            }
            paths.Insert(0, preferredPath);
        }
        if (paths.Count == 0 && !string.IsNullOrWhiteSpace(defaultDllPath) &&
            IsUsableExistingDll(defaultDllPath, usable))
        {
            paths.Add(Path.GetFullPath(defaultDllPath));
        }
        return paths;
    }

    public static string ResolvePluginConfigPath(string pluginDirectory, string pluginsDir)
    {
        if (string.IsNullOrEmpty(pluginDirectory) || !Directory.Exists(pluginDirectory))
        {
            return Path.Combine(pluginsDir, MainPluginFolderName, "config.ini");
        }

        var folderName = Path.GetFileName(Path.TrimEndingDirectorySeparator(pluginDirectory));
        if (folderName.Equals(LitePluginFolderName, StringComparison.OrdinalIgnoreCase))
        {
            var liteConfig = Path.Combine(pluginDirectory, LitePluginConfigName);
            if (File.Exists(liteConfig))
            {
                return liteConfig;
            }
        }

        var lowerCaseConfig = Path.Combine(pluginDirectory, "config.ini");
        if (File.Exists(lowerCaseConfig))
        {
            return lowerCaseConfig;
        }

        var upperCaseConfig = Path.Combine(pluginDirectory, LitePluginConfigName);
        if (File.Exists(upperCaseConfig))
        {
            return upperCaseConfig;
        }

        return lowerCaseConfig;
    }

    public static string ResolvePresetDirectory(string presetsRootDir, string pluginFolderName) =>
        pluginFolderName.Equals(MainPluginFolderName, StringComparison.OrdinalIgnoreCase)
            ? presetsRootDir
            : Path.Combine(presetsRootDir, pluginFolderName);

    public static PresetApplyResult TryApplyPreset(
        string presetId,
        string? preferredPluginDirectory,
        string pluginsDir,
        string presetsRootDir,
        string? fallbackPresetsRootDir,
        Action<string, Dictionary<string, Dictionary<string, string>>> applyConfigToIni)
    {
        var normalizedPresetId = presetId?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(normalizedPresetId))
        {
            return new PresetApplyResult(false, string.Empty, string.Empty, string.Empty, string.Empty,
                "Preset ID is empty.");
        }

        try
        {
            var preferredFolder = string.IsNullOrWhiteSpace(preferredPluginDirectory)
                ? MainPluginFolderName
                : Path.GetFileName(Path.TrimEndingDirectorySeparator(preferredPluginDirectory));

            var match = FindPresetMatch(normalizedPresetId, preferredFolder, presetsRootDir, fallbackPresetsRootDir);
            if (match == null)
            {
                var reason =
                    $"Preset '{normalizedPresetId}' was not found (preferred folder: '{preferredFolder}', presets root: '{presetsRootDir}').";
                DebugLog.Info("PluginInjectionResolver", $"[Preset] {reason}");
                return new PresetApplyResult(false, preferredFolder, string.Empty, string.Empty, string.Empty, reason);
            }

            var targetPluginDir = Path.Combine(pluginsDir, match.PluginFolder);
            if (!Directory.Exists(targetPluginDir) &&
                !string.IsNullOrWhiteSpace(preferredPluginDirectory) &&
                Directory.Exists(preferredPluginDirectory) &&
                string.Equals(Path.GetFileName(Path.TrimEndingDirectorySeparator(preferredPluginDirectory)),
                    match.PluginFolder, StringComparison.OrdinalIgnoreCase))
            {
                targetPluginDir = preferredPluginDirectory;
            }

            var iniPath = ResolvePluginConfigPath(targetPluginDir, pluginsDir);
            var content = File.ReadAllText(match.PresetFilePath);
            using var doc = JsonDocument.Parse(content);

            if (!doc.RootElement.TryGetProperty("ConfigData", out var configData) ||
                configData.ValueKind != JsonValueKind.Object)
            {
                var reason = $"Preset file '{match.PresetFilePath}' does not contain a valid ConfigData object.";
                DebugLog.Info("PluginInjectionResolver", $"[Preset] {reason}");
                return new PresetApplyResult(false, match.PluginFolder, match.PresetFilePath, iniPath, string.Empty,
                    reason);
            }

            var rawDict = JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, string>?>>(
                configData.GetRawText());
            if (rawDict == null)
            {
                var reason = $"Preset file '{match.PresetFilePath}' ConfigData deserialized to null.";
                DebugLog.Info("PluginInjectionResolver", $"[Preset] {reason}");
                return new PresetApplyResult(false, match.PluginFolder, match.PresetFilePath, iniPath, string.Empty,
                    reason);
            }

            var sanitized = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var section in rawDict)
            {
                if (section.Key.Equals("General", StringComparison.OrdinalIgnoreCase) || section.Value == null)
                {
                    continue;
                }

                sanitized[section.Key] = new Dictionary<string, string>(section.Value, StringComparer.OrdinalIgnoreCase);
            }

            applyConfigToIni(iniPath, sanitized);

            var stateFile = Path.Combine(match.PresetsDirectory, "active_state.json");
            var stateDict = new Dictionary<string, string> { { "ActiveId", match.PresetId } };
            File.WriteAllText(stateFile, JsonSerializer.Serialize(stateDict));

            DebugLog.Info("PluginInjectionResolver",
                $"[Preset] Applied preset '{match.PresetId}' for folder '{match.PluginFolder}' -> '{iniPath}'");
            return new PresetApplyResult(true, match.PluginFolder, match.PresetFilePath, iniPath, stateFile,
                string.Empty);
        }
        catch (Exception ex)
        {
            var reason = $"Failed to apply preset '{normalizedPresetId}': {ex.Message}";
            DebugLog.Info("PluginInjectionResolver", $"[Preset] {reason}");
            return new PresetApplyResult(false, string.Empty, string.Empty, string.Empty, string.Empty, reason);
        }
    }

    private static bool IsUsableExistingDll(string path, Func<string, bool> isPluginUsable) =>
        !string.IsNullOrWhiteSpace(path) &&
        !path.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase) &&
        File.Exists(path) &&
        isPluginUsable(path);

    private static PresetMatch? FindPresetMatch(
        string presetId,
        string preferredFolder,
        string presetsRootDir,
        string? fallbackPresetsRootDir)
    {
        var candidateFolders = new List<string>();
        AddUniqueFolder(candidateFolders, preferredFolder);
        AddUniqueFolder(candidateFolders, MainPluginFolderName);
        AddUniqueFolder(candidateFolders, LitePluginFolderName);
        AddUniqueFolder(candidateFolders, FpsPluginFolderName);

        var candidateRoots = new List<string>();
        if (!string.IsNullOrWhiteSpace(presetsRootDir))
        {
            candidateRoots.Add(presetsRootDir);
        }

        if (!string.IsNullOrWhiteSpace(fallbackPresetsRootDir) &&
            !string.Equals(presetsRootDir, fallbackPresetsRootDir, StringComparison.OrdinalIgnoreCase))
        {
            candidateRoots.Add(fallbackPresetsRootDir);
        }

        foreach (var folder in candidateFolders)
        {
            var includeLegacyMain = folder.Equals(MainPluginFolderName, StringComparison.OrdinalIgnoreCase);

            foreach (var root in candidateRoots)
            {
                var presetsDir = ResolvePresetDirectory(root, folder);
                var match = FindPresetInDirectory(presetId, folder, presetsDir, includeLegacyMain);
                if (match != null)
                {
                    return match;
                }
            }
        }

        return null;
    }

    private static PresetMatch? FindPresetInDirectory(
        string presetId,
        string folder,
        string presetsDir,
        bool includeLegacyMain)
    {
        foreach (var readDir in GetReadDirectories(presetsDir, includeLegacyMain))
        {
            if (!Directory.Exists(readDir))
            {
                continue;
            }

            foreach (var file in Directory.EnumerateFiles(readDir, "*.json"))
            {
                if (Path.GetFileName(file).Equals("active_state.json", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                try
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(file));
                    if (doc.RootElement.TryGetProperty("Id", out var idElement) &&
                        idElement.ValueKind == JsonValueKind.String)
                    {
                        var filePresetId = idElement.GetString()?.Trim();
                        if (!string.IsNullOrEmpty(filePresetId) &&
                            string.Equals(filePresetId, presetId, StringComparison.OrdinalIgnoreCase) &&
                            doc.RootElement.TryGetProperty("ConfigData", out var configElement) &&
                            configElement.ValueKind == JsonValueKind.Object)
                        {
                            return new PresetMatch(folder, presetsDir, file, filePresetId);
                        }
                    }
                }
                catch (Exception ex)
                {
                    DebugLog.Info("PluginInjectionResolver", $"[Preset] Failed to inspect preset file '{file}': {ex.Message}");
                }
            }
        }

        return null;
    }

    private static IEnumerable<string> GetReadDirectories(string directory, bool includeLegacyMain)
    {
        yield return directory;
        if (includeLegacyMain)
        {
            yield return Path.Combine(directory, MainPluginFolderName);
            yield return Path.Combine(directory, MainPluginPackageMigration.LegacyFolderName);
        }
    }

    private static void AddUniqueFolder(List<string> list, string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder))
        {
            return;
        }

        if (!list.Any(existing => existing.Equals(folder, StringComparison.OrdinalIgnoreCase)))
        {
            list.Add(folder);
        }
    }

    private sealed record PresetMatch(
        string PluginFolder,
        string PresetsDirectory,
        string PresetFilePath,
        string PresetId);
}
