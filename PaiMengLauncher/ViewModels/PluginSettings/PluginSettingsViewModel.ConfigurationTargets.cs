/*
Copyright (c) PaiMengLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using System.Collections.ObjectModel;
using PaiMengLauncher.Helpers;
using PaiMengLauncher.Services;

namespace PaiMengLauncher.ViewModels;

public partial class PluginSettingsViewModel
{
    /// <summary>
    /// Selector entries are stable for the lifetime of the page. Built-ins occupy indexes 0/1;
    /// configuration targets from Plugins are appended in deterministic folder-name order.
    /// </summary>
    public ObservableCollection<PluginConfigurationTarget> ConfigurationTargets { get; } = new();

    private PluginConfigurationTarget? SelectedThirdPartyTarget =>
        SelectedPluginIndex >= 2 && SelectedPluginIndex < ConfigurationTargets.Count
            ? ConfigurationTargets[SelectedPluginIndex]
            : null;

    private void InitializeConfigurationTargets()
    {
        ConfigurationTargets.Clear();
        ConfigurationTargets.Add(new PluginConfigurationTarget(GetBuiltInTargetDisplayName(0),
            GetMainPluginFolderName(), Path.Combine(AppContext.BaseDirectory, "Plugins", GetMainPluginFolderName()),
            Path.Combine(AppContext.BaseDirectory, "Plugins", GetMainPluginFolderName(), "config.ini"),
            GetMainPluginEnabledPath()));
        ConfigurationTargets.Add(new PluginConfigurationTarget("PluginFPS".GetLocalized(), "FPS",
            Path.Combine(AppContext.BaseDirectory, "Plugins", "FPS"),
            Path.Combine(AppContext.BaseDirectory, "Plugins", "FPS", "config.ini"),
            GetFpsPluginEnabledPath()));

        var pluginsRoot = Path.Combine(AppContext.BaseDirectory, "Plugins");
        if (!Directory.Exists(pluginsRoot))
        {
            return;
        }

        string[] directories;
        try
        {
            directories = Directory.EnumerateDirectories(pluginsRoot)
                .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        catch (Exception ex)
        {
            DebugLog.Info("PluginSettingsViewModel",
                $"[PluginSettings] Failed to enumerate library configuration targets: {ex.Message}");
            return;
        }

        var usedDisplayNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ConfigurationTargets[0].DisplayName,
            ConfigurationTargets[1].DisplayName
        };

        foreach (var directory in directories)
        {
            try
            {
                var folderName = Path.GetFileName(directory);
                if (IsBuiltInPluginFolder(folderName))
                {
                    continue;
                }

                var configPath = FindPluginConfigFile(directory);
                if (configPath == null)
                {
                    continue;
                }

                var configData = new IniFile(configPath).ReadAll();
                if (!configData.TryGetValue("General", out var general))
                {
                    continue;
                }

                var displayName = ResolveTargetName(general, folderName);

                if (!usedDisplayNames.Add(displayName))
                {
                    displayName = $"{displayName} ({folderName})";
                    usedDisplayNames.Add(displayName);
                }

                var dllPath = FindPluginDllFile(directory, general.GetValueOrDefault("File"), folderName);
                ConfigurationTargets.Add(new PluginConfigurationTarget(displayName, folderName,
                    directory, configPath, dllPath));
            }
            catch (Exception ex)
            {
                DebugLog.Info("PluginSettingsViewModel",
                    $"[PluginSettings] Skipped unreadable configuration target '{directory}': {ex.Message}");
            }
        }
    }

    private string GetBuiltInTargetDisplayName(int index) =>
        index == 0
            ? IsLightweightMode
                ? "LightweightMode_PluginComboLabel".GetLocalized()
                : "PluginFuFuMain".GetLocalized()
            : "PluginFPS".GetLocalized();

    private void UpdateBuiltInTargetDisplayName()
    {
        if (ConfigurationTargets.Count > 0)
        {
            ConfigurationTargets[0].DisplayName = GetBuiltInTargetDisplayName(0);
        }
    }

    private bool IsBuiltInPluginFolder(string folderName) =>
        folderName.Equals("FPS", StringComparison.OrdinalIgnoreCase) ||
        folderName.Equals(LightweightPluginService.MainPluginFolderName, StringComparison.OrdinalIgnoreCase) ||
        folderName.Equals(PaiMengLauncher.Helpers.MainPluginPackageMigration.LegacyFolderName, StringComparison.OrdinalIgnoreCase) ||
        folderName.Equals(LightweightPluginService.LitePluginFolderName, StringComparison.OrdinalIgnoreCase);

    private static string? FindPluginConfigFile(string directory)
    {
        var standard = Path.Combine(directory, "config.ini");
        if (File.Exists(standard))
        {
            return standard;
        }

        return Directory.EnumerateFiles(directory, "*.ini", SearchOption.TopDirectoryOnly)
            .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
    }

    private static string ResolveTargetName(Dictionary<string, string> general, string folderName)
    {
        var name = general.GetValueOrDefault("Name")?.Trim();
        return string.IsNullOrWhiteSpace(name) ? folderName : name;
    }

    private static string FindPluginDllFile(string directory, string? declaredFile, string folderName)
    {
        var declared = string.IsNullOrWhiteSpace(declaredFile)
            ? null
            : Path.GetFileName(declaredFile.Trim());

        if (!string.IsNullOrWhiteSpace(declared))
        {
            var candidates = new List<string> { declared };
            if (declared.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            {
                candidates.Add(declared + ".disabled");
            }
            else if (!declared.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase))
            {
                candidates.Add(declared + ".dll");
                candidates.Add(declared + ".disabled");
                candidates.Add(declared + ".dll.disabled");
            }

            foreach (var candidate in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var path = Path.Combine(directory, candidate);
                if (File.Exists(path))
                {
                    return path;
                }
            }
        }

        try
        {
            var discovered = Directory.EnumerateFiles(directory, "*", SearchOption.TopDirectoryOnly)
                .Where(file => file.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ||
                               file.EndsWith(".dll.disabled", StringComparison.OrdinalIgnoreCase) ||
                               file.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase))
                .OrderBy(file => file.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                .ThenBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault();
            if (discovered != null)
            {
                return discovered;
            }
        }
        catch
        {
        }

        var fallbackName = !string.IsNullOrWhiteSpace(declared) && declared.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
            ? declared
            : folderName + ".dll";
        return Path.Combine(directory, fallbackName);
    }

    private string GetSelectedPluginFolderName() =>
        SelectedThirdPartyTarget?.FolderName ??
        (SelectedPluginIndex == 1 ? "FPS" : GetMainPluginFolderName());

    public void SelectPluginFromLibrary(string directoryPath)
    {
        var folderName = new DirectoryInfo(directoryPath).Name;
        var foundIndex = ConfigurationTargets
            .Select((target, index) => (target, index))
            .FirstOrDefault(pair => pair.target.FolderName.Equals(folderName, StringComparison.OrdinalIgnoreCase));
        var selectedIndex = foundIndex.target != null
            ? foundIndex.index
            : folderName.Equals("FPS", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
        SelectedPluginIndex = selectedIndex;
    }
}
