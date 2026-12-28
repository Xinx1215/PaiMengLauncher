/*
Copyright (c) PaiMengLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using PaiMengLauncher.Helpers;
using PaiMengLauncher.Messages;
using PaiMengLauncher.Models;
using PaiMengLauncher.Services;
using Windows.Storage.Pickers;

namespace PaiMengLauncher.ViewModels;

public class PluginViewModel : INotifyPropertyChanged
{
    private readonly string _pluginsPath;
    private ObservableCollection<PluginItem> _plugins;
    private string _statusMessage;
    private bool _isLoading;
    private bool _isEmpty;
    public event EventHandler<string>? DuplicateDetected;

    public ObservableCollection<PluginItem> Plugins
    {
        get => _plugins;
        set
        {
            _plugins = value;
            OnPropertyChanged();
        }
    }

    public string StatusMessage
    {
        get => _statusMessage;
        set
        {
            _statusMessage = value;
            OnPropertyChanged();
        }
    }

    public bool IsLoading
    {
        get => _isLoading;
        set
        {
            _isLoading = value;
            OnPropertyChanged();
        }
    }

    public bool IsEmpty
    {
        get => _isEmpty;
        set
        {
            _isEmpty = value;
            OnPropertyChanged();
        }
    }

    public ICommand RefreshCommand
    {
        get;
    }

    public ICommand AddPluginCommand
    {
        get;
    }

    public ICommand EnableAllPluginsCommand
    {
        get;
    }

    public ICommand DisableAllPluginsCommand
    {
        get;
    }

    public ICommand TogglePluginCommand
    {
        get;
    }

    public ICommand DeletePluginCommand
    {
        get;
    }

    public ICommand SortCommand
    {
        get;
    }

    public ICommand OpenFolderCommand
    {
        get;
    }

    public PluginViewModel()
    {
        _pluginsPath = Path.Combine(AppContext.BaseDirectory, "Plugins");
        Plugins = new ObservableCollection<PluginItem>();

        RefreshCommand = new RelayCommand(LoadPlugins);
        AddPluginCommand = new RelayCommand(AddPluginAsync);
        EnableAllPluginsCommand = new RelayCommand(() => SetAllPlugins(true));
        DisableAllPluginsCommand = new RelayCommand(() => SetAllPlugins(false));
        TogglePluginCommand = new RelayCommand<PluginItem>(TogglePlugin);
        DeletePluginCommand = new RelayCommand<PluginItem>(DeletePlugin);
        SortCommand = new RelayCommand<string>(SortPlugins);
        OpenFolderCommand = new RelayCommand(OpenPluginFolder);
    }

    private void EnsureDirectoryExists()
    {
        if (!Directory.Exists(_pluginsPath))
        {
            Directory.CreateDirectory(_pluginsPath);
        }
    }

    private void UpdateIsEmpty()
    {
        IsEmpty = Plugins == null || Plugins.Count == 0;
    }

    private (string? Name, string? Developer, string? Description) GetPluginInfoFromConfig(string? configPath)
    {
        if (string.IsNullOrEmpty(configPath) || !File.Exists(configPath)) return (null, null, null);

        string? name = null;
        string? dev = null;
        string? desc = null;

        try
        {
            var lines = File.ReadAllLines(configPath);
            bool inGeneralSection = false;

            foreach (var line in lines)
            {
                var trimmed = line.Trim();
                if (string.IsNullOrWhiteSpace(trimmed)) continue;

                if (trimmed.StartsWith("[") && trimmed.EndsWith("]"))
                {
                    inGeneralSection = trimmed.Equals("[General]", StringComparison.OrdinalIgnoreCase);
                    continue;
                }

                if (inGeneralSection)
                {
                    var parts = trimmed.Split('=', 2);
                    if (parts.Length == 2)
                    {
                        var key = parts[0].Trim();
                        var val = parts[1].Trim();

                        if (key.Equals("Name", StringComparison.OrdinalIgnoreCase)) name = val;
                        else if (key.Equals("Developer", StringComparison.OrdinalIgnoreCase)) dev = val;
                        else if (key.Equals("Description", StringComparison.OrdinalIgnoreCase)) desc = val;
                    }
                }
            }
        }
        catch
        {
        }

        return (name, dev, desc);
    }

    public void LoadPlugins()
    {
        try
        {
            IsLoading = true;
            EnsureDirectoryExists();
            // 刷新是“读取磁盘快照并合并”，不是重置列表。先完整收集，再一次
            // 合并到现有条目，避免重建容器时开关被回收复用而显示/提交错误状态。
            var discovered = new List<PluginItem>();

            var rootDir = new DirectoryInfo(_pluginsPath);
            var subDirs = rootDir.GetDirectories();
            var nameConflictTracker = new Dictionary<string, List<string>>();
            var versionGuard = App.GetService<PluginGameVersionGuard>();

            foreach (var dir in subDirs)
            {
                // 升级期间新旧主插件目录可能短暂并存。规范目录优先，旧目录仅作恢复备份；
                // 不让它作为第二份“第三方插件”出现在管理列表或绕过主插件约束。
                if (dir.Name.Equals(Helpers.MainPluginPackageMigration.LegacyFolderName,
                        StringComparison.OrdinalIgnoreCase) &&
                    Directory.Exists(Path.Combine(_pluginsPath, LightweightPluginService.MainPluginFolderName)))
                {
                    continue;
                }

                var iniFile = dir.GetFiles("config.ini").FirstOrDefault()
                              ?? dir.GetFiles("*.ini").FirstOrDefault();

                var versionStatus = versionGuard.Inspect(dir.FullName, iniFile?.FullName);
                // Inspect 仅用于显示兼容性提示。刷新和管理页面打开过程绝不改写
                // 插件开关文件；只有用户明确拨动开关（或启动流程自己的策略）才更改状态。

                var dllFile = dir.GetFiles("*.dll").FirstOrDefault();
                var disabledFile = dir.GetFiles("*.dll.disabled").FirstOrDefault()
                                   ?? dir.GetFiles("*.disabled").FirstOrDefault();

                FileInfo? targetFile = dllFile ?? disabledFile;
                if (targetFile == null) continue;

                // 开关表达磁盘上实际保存的用户意图。兼容性单独显示在警告中：
                // 不兼容但文件仍启用时保持“开”，由加载计划负责跳过，绝不因刷新而翻转。
                bool isEnabled = dllFile != null;

                if (iniFile == null)
                {
                    string newConfigPath = Path.Combine(dir.FullName, "config.ini");
                    string configContent =
                        $"[General]\r\nFile = {targetFile.Name}\r\nName = {dir.Name}\r\nDescription = Auto-generated config\r\n";
                    File.WriteAllText(newConfigPath, configContent, Encoding.UTF8);
                    iniFile = new FileInfo(newConfigPath);
                }

                string displayName = targetFile.Name;
                string developer = "";
                string description = "";

                if (iniFile != null)
                {
                    var info = GetPluginInfoFromConfig(iniFile.FullName);
                    if (!string.IsNullOrEmpty(info.Name)) displayName = info.Name;
                    if (!string.IsNullOrEmpty(info.Developer)) developer = info.Developer;
                    if (!string.IsNullOrEmpty(info.Description)) description = info.Description;
                }

                if (!string.IsNullOrEmpty(description) &&
                    PluginContentTranslationService.Instance.TryGetCachedTranslation(description,
                        out var cachedDescription))
                {
                    description = cachedDescription;
                }

                if (!nameConflictTracker.ContainsKey(displayName))
                {
                    nameConflictTracker[displayName] = new List<string>();
                }

                nameConflictTracker[displayName].Add(dir.Name);

                var pluginItem = new PluginItem
                {
                    FileName = targetFile.Name,
                    DisplayName = displayName,
                    Developer = developer,
                    Description = description,
                    FullPath = targetFile.FullName,
                    DirectoryPath = dir.FullName,
                    ConfigFilePath = iniFile?.FullName,
                    IsEnabled = isEnabled,
                    FileSize = targetFile.Length,
                    DateModified = targetFile.LastWriteTime
                };

                ApplyGameVersionDisplay(pluginItem, versionStatus);
                discovered.Add(pluginItem);
            }

            MergeLoadedPlugins(discovered);
            StatusMessage = string.Format("Plugin_LoadDoneCount_Format".GetLocalized(), Plugins.Count);
            CheckForDuplicates(nameConflictTracker);
            QueueDescriptionTranslation(Plugins.ToArray());
        }
        catch (Exception ex)
        {
            StatusMessage = string.Format("Common_LoadFailed_Format".GetLocalized(), ex.Message);
            DebugLog.Info("PluginViewModel", $"[PluginVM] Load Error: {ex}");
        }
        finally
        {
            IsLoading = false;
            UpdateIsEmpty();
            TriggerPluginAudit();
        }
    }

    private void MergeLoadedPlugins(IReadOnlyList<PluginItem> discovered)
    {
        var existingByDirectory = new Dictionary<string, PluginItem>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in Plugins)
        {
            if (!string.IsNullOrEmpty(item.DirectoryPath))
            {
                existingByDirectory[item.DirectoryPath] = item;
            }
        }

        var currentDirectories = new HashSet<string>(
            discovered.Select(item => item.DirectoryPath),
            StringComparer.OrdinalIgnoreCase);

        // 保留当前顺序（包括用户选择的排序）。仅移除磁盘上已经不存在的条目。
        for (var index = Plugins.Count - 1; index >= 0; index--)
        {
            if (!currentDirectories.Contains(Plugins[index].DirectoryPath))
            {
                Plugins.RemoveAt(index);
            }
        }

        foreach (var loaded in discovered)
        {
            if (existingByDirectory.TryGetValue(loaded.DirectoryPath, out var current))
            {
                CopyPluginMetadata(current, loaded);
            }
            else
            {
                Plugins.Add(loaded);
            }
        }
    }

    private static void CopyPluginMetadata(PluginItem target, PluginItem source)
    {
        // 属性均为幂等 setter；先同步模型，再让 OneWay 绑定刷新 ToggleSwitch.IsOn。
        // 界面回写与模型相等时，OnPluginToggled 的守卫不会再提交一次切换。
        target.FileName = source.FileName;
        target.DisplayName = source.DisplayName;
        target.Developer = source.Developer;
        target.Description = source.Description;
        target.FullPath = source.FullPath;
        target.DirectoryPath = source.DirectoryPath;
        target.ConfigFilePath = source.ConfigFilePath;
        target.FileSize = source.FileSize;
        target.DateModified = source.DateModified;
        target.IsVersionBlocked = source.IsVersionBlocked;
        target.VersionBlockMessage = source.VersionBlockMessage;
        target.GameVersionText = source.GameVersionText;
        // IsEnabled 最后更新，让其他元数据先就绪；属性通知只更新显示。
        target.IsEnabled = source.IsEnabled;
    }

    private void TriggerPluginAudit()
    {
        try
        {
            if (Plugins.Count == 0) return;

            var entries = new List<PluginAuditEntry>(Plugins.Count);
            foreach (var item in Plugins)
            {
                entries.Add(new PluginAuditEntry(
                    new DirectoryInfo(item.DirectoryPath).Name,
                    item.FileName,
                    item.FullPath,
                    item.ConfigFilePath,
                    item.IsEnabled));
            }

            _ = App.GetService<PluginAuditReporter>().ScanAsync(entries);
        }
        catch (Exception ex)
        {
            DebugLog.Info("PluginViewModel", $"[PluginVM] Plugin audit trigger failed: {ex.Message}");
        }
    }

    private void CheckForDuplicates(Dictionary<string, List<string>> tracker)
    {
        var duplicates = tracker.Where(kv => kv.Value.Count > 1).ToList();

        if (duplicates.Any())
        {
            StringBuilder sb = new();
            sb.AppendLine("PluginPage_DuplicateDetectedHeader".GetLocalized());
            sb.AppendLine();

            foreach (var item in duplicates)
            {
                sb.AppendLine(string.Format("PluginPage_DuplicatePluginNameFormat".GetLocalized(), item.Key));
                sb.AppendLine("PluginPage_DuplicateConflictsHeader".GetLocalized());
                foreach (var folder in item.Value)
                {
                    sb.AppendLine(string.Format("PluginPage_DuplicateFolderItemFormat".GetLocalized(), folder));
                }

                sb.AppendLine();
            }

            sb.AppendLine("PluginPage_DuplicateHint".GetLocalized());

            DuplicateDetected?.Invoke(this, sb.ToString());
        }
    }

    private async void AddPluginAsync()
    {
        try
        {
            var path = await FilePickerService.PickOpenFileAsync(
                null,
                new[] { ("Plugin_PluginFiles".GetLocalized(), new[] { ".dll" }) },
                PickerLocationId.ComputerFolder,
                msg => StatusMessage = msg);
            if (!string.IsNullOrEmpty(path))
            {
                EnsureDirectoryExists();

                var fileName = Path.GetFileName(path);
                var folderName = Path.GetFileNameWithoutExtension(fileName);
                var destFolderPath = Path.Combine(_pluginsPath, folderName);

                var blockReason = App.GetService<LightweightPluginService>()
                    .GetInstallBlockReason(folderName, fileName);
                if (blockReason != null)
                {
                    StatusMessage = blockReason;
                    NotifyPluginOperationBlocked(blockReason);
                    return;
                }

                if (!Directory.Exists(destFolderPath))
                {
                    Directory.CreateDirectory(destFolderPath);
                }

                var destPath = Path.Combine(destFolderPath, fileName);
                File.Copy(path, destPath, true);

                await App.GetService<PluginProvenanceStore>()
                    .RecordAsync(folderName, PluginProvenanceStore.SourceLauncherImport, destPath, null);

                var configPath = Path.Combine(destFolderPath, "config.ini");
                if (!File.Exists(configPath))
                {
                    string configContent =
                        $"[General]\r\nFile = {fileName}\r\nName = {folderName}\r\nDescription = Auto-generated config\r\n";
                    File.WriteAllText(configPath, configContent, Encoding.UTF8);
                }

                StatusMessage = string.Format("Plugin_AddPlugin_Format".GetLocalized(), folderName);
                LoadPlugins();
            }
        }
        catch (Exception ex)
        {
            StatusMessage = string.Format("Plugin_AddFailed_Format".GetLocalized(), ex.Message);
        }
    }

    private static void ApplyGameVersionDisplay(PluginItem item, PluginGameVersionStatus status)
    {
        var parsed = status.Support is PluginGameVersionSupport.Supported
            or PluginGameVersionSupport.Unsupported
            or PluginGameVersionSupport.Unknown;

        item.GameVersionText = parsed && !string.IsNullOrEmpty(status.DeclaredRule)
            ? string.Format("PluginGameVersion_Supported_Format".GetLocalized(), status.DeclaredRule)
            : string.Empty;

        item.IsVersionBlocked = status.IsBlocked;
        item.VersionBlockMessage = !status.IsBlocked
            ? string.Empty
            : status.Support == PluginGameVersionSupport.Malformed
                ? "PluginGameVersion_CardMalformed".GetLocalized()
                : string.Format("PluginGameVersion_CardUnsupported_Format".GetLocalized(), status.GameVersion);
    }

    private void TogglePlugin(PluginItem? item)
    {
        if (item == null || !File.Exists(item.FullPath)) return;

        bool enabling = item.FullPath.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase);

        if (enabling)
        {
            var versionStatus = App.GetService<PluginGameVersionGuard>()
                .Inspect(item.DirectoryPath, item.ConfigFilePath);
            ApplyGameVersionDisplay(item, versionStatus);

            if (versionStatus.IsBlocked)
            {
                StatusMessage = versionStatus.BlockMessage;
                NotifyPluginOperationBlocked(versionStatus.BlockMessage);
                item.RefreshState();
                return;
            }

            var constraint = App.GetService<ConstraintService>();
            if (constraint.IsRestricted &&
                LightweightPluginService.IsMainPluginPackage(Path.GetFileName(item.DirectoryPath),
                    Path.GetFileName(item.FullPath)))
            {
                StatusMessage = constraint.BlockMessage;
                NotifyPluginOperationBlocked(constraint.BlockMessage);
                item.RefreshState();
                return;
            }

            var blockReason = App.GetService<LightweightPluginService>()
                .GetInstallBlockReason(null, Path.GetFileName(item.FullPath));
            if (blockReason != null)
            {
                StatusMessage = blockReason;
                NotifyPluginOperationBlocked(blockReason);
                item.RefreshState();
                return;
            }
        }

        string newPath = string.Empty;

        try
        {
            bool targetState;

            if (item.FullPath.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase))
            {
                newPath = item.FullPath.Substring(0, item.FullPath.Length - ".disabled".Length);
                targetState = true;
            }
            else
            {
                if (!item.FullPath.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                {
                    StatusMessage = "Plugin_UnrecognizedFile".GetLocalized();
                    return;
                }

                newPath = item.FullPath + ".disabled";
                targetState = false;
            }

            if (File.Exists(newPath))
            {
                StatusMessage = "Plugin_AddFailedAlreadyExists".GetLocalized();
                item.RefreshState();
                return;
            }

            File.Move(item.FullPath, newPath);
            item.FullPath = newPath;
            item.FileName = Path.GetFileName(newPath);
            item.IsEnabled = targetState;

            StatusMessage = string.Format("Plugin_StateChanged_Format".GetLocalized(),
                targetState ? "Common_Enable".GetLocalized() : "Common_Disable".GetLocalized(), item.DisplayName);
        }
        catch (Exception ex)
        {
            var lockedFile = FileLockHelper.FindLockedFile(item.FullPath, newPath);
            if (lockedFile != null)
            {
                StatusMessage = FileLockHelper.GetLockedFileMessage(lockedFile);
                NotifyPluginLockedFile(lockedFile);
                item.RefreshState();
                return;
            }

            StatusMessage = string.Format("Plugin_SwitchStateFailed_Format".GetLocalized(), ex.Message);
            item.RefreshState();
        }
    }

    private void SetAllPlugins(bool enabled)
    {
        if (IsLoading) return;

        // 逐项沿用单开关的全部检查（版本、约束、轻量模式、文件占用）。单项失败不影响
        // 其余项，最后只统计真正落盘成功的数量。
        var changed = 0;
        foreach (var item in Plugins.ToArray())
        {
            if (item.IsEnabled == enabled) continue;
            var before = item.IsEnabled;
            TogglePlugin(item);
            if (item.IsEnabled != before) changed++;
        }

        var action = (enabled ? "Common_Enable" : "Common_Disable").GetLocalized();
        StatusMessage = string.Format("Plugin_StateChanged_Format".GetLocalized(), action,
            $"{changed} / {Plugins.Count}");
    }

    private static void NotifyPluginLockedFile(string lockedFilePath)
    {
        WeakReferenceMessenger.Default.Send(new NotificationMessage(
            FileLockHelper.GetLockedFileTitle(),
            FileLockHelper.GetLockedFileMessage(lockedFilePath),
            NotificationType.Error,
            8000));
    }

    private static void NotifyPluginOperationBlocked(string message)
    {
        WeakReferenceMessenger.Default.Send(new NotificationMessage(
            "AdminWarningTitle".GetLocalized(),
            message,
            NotificationType.Warning,
            5000));
    }

    private void DeletePlugin(PluginItem? item)
    {
        if (item == null) return;

        if (Directory.Exists(item.DirectoryPath))
        {
            var lockedFile = FileLockHelper.FindLockedFileInDirectory(item.DirectoryPath);
            if (lockedFile != null)
            {
                StatusMessage = FileLockHelper.GetLockedFileMessage(lockedFile);
                NotifyPluginLockedFile(lockedFile);
                return;
            }
        }

        try
        {
            if (Directory.Exists(item.DirectoryPath))
            {
                Directory.Delete(item.DirectoryPath, true);
                Plugins.Remove(item);
                UpdateIsEmpty();
                StatusMessage = string.Format("Plugin_Deleted_Format".GetLocalized(), item.DisplayName);
            }
        }
        catch (Exception ex)
        {
            var lockedFile = FileLockHelper.FindLockedFileInDirectory(item.DirectoryPath);
            if (lockedFile != null)
            {
                StatusMessage = FileLockHelper.GetLockedFileMessage(lockedFile);
                NotifyPluginLockedFile(lockedFile);
                return;
            }

            StatusMessage = string.Format("Common_DeleteFailed_Format".GetLocalized(), ex.Message);
        }
    }

    public void PerformRename(PluginItem item, string newName)
    {
        try
        {
            var oldDir = item.DirectoryPath;
            var parentDir = Directory.GetParent(oldDir)?.FullName;
            if (parentDir == null) return;

            var newDir = Path.Combine(parentDir, newName);

            if (string.Equals(oldDir, newDir, StringComparison.OrdinalIgnoreCase)) return;

            if (Directory.Exists(newDir))
            {
                StatusMessage = "Plugin_RenameFailedExists".GetLocalized();
                return;
            }

            Directory.Move(oldDir, newDir);

            item.DirectoryPath = newDir;
            var fileName = Path.GetFileName(item.FullPath);
            item.FullPath = Path.Combine(newDir, fileName);

            if (item.HasConfig)
            {
                var configName = Path.GetFileName(item.ConfigFilePath);
                item.ConfigFilePath = Path.Combine(newDir, configName);
            }

            StatusMessage = "Plugin_RenameSuccess".GetLocalized();
        }
        catch (Exception ex)
        {
            var lockedFile = FileLockHelper.FindLockedFileInDirectory(item.DirectoryPath);
            if (lockedFile != null)
            {
                StatusMessage = FileLockHelper.GetLockedFileMessage(lockedFile);
                NotifyPluginLockedFile(lockedFile);
                return;
            }

            StatusMessage = string.Format("Plugin_RenameFailed_Format".GetLocalized(), ex.Message);
        }
    }

    private void SortPlugins(string? sortType)
    {
        if (string.IsNullOrEmpty(sortType)) return;

        var sorted = sortType switch
        {
            "Name" => Plugins.OrderBy(x => x.DisplayName),
            "Size" => Plugins.OrderByDescending(x => x.FileSize),
            "Date" => Plugins.OrderByDescending(x => x.DateModified),
            "Status" => Plugins.OrderByDescending(x => x.IsEnabled),
            _ => Plugins.OrderBy(x => x.DisplayName)
        };

        var list = sorted.ToList();
        Plugins.Clear();
        foreach (var item in list) Plugins.Add(item);

        StatusMessage = "Plugin_ListSorted".GetLocalized();
    }

    private void OpenPluginFolder()
    {
        try
        {
            EnsureDirectoryExists();
            Process.Start(new ProcessStartInfo
            {
                FileName = _pluginsPath,
                UseShellExecute = true,
                Verb = "open"
            });
        }
        catch
        {
        }
    }

    private int _descriptionTranslationVersion;

    private void QueueDescriptionTranslation(IReadOnlyList<PluginItem> items)
    {
        var version = Interlocked.Increment(ref _descriptionTranslationVersion);
        if (items.Count == 0 || !PluginContentTranslationService.Instance.ShouldTranslate)
        {
            return;
        }

        _ = TranslateDescriptionsAsync(version, items);
    }

    private async Task TranslateDescriptionsAsync(int version, IReadOnlyList<PluginItem> items)
    {
        var translator = PluginContentTranslationService.Instance;

        try
        {
            foreach (var item in items)
            {
                if (version != Volatile.Read(ref _descriptionTranslationVersion))
                {
                    return;
                }

                var original = item.Description;
                if (string.IsNullOrWhiteSpace(original))
                {
                    continue;
                }

                var translated = await translator.TranslateAsync(original, original);
                if (version != Volatile.Read(ref _descriptionTranslationVersion))
                {
                    return;
                }

                if (string.Equals(translated, original, StringComparison.Ordinal))
                {
                    continue;
                }

                PluginContentTranslationService.RunOnUiThread(() => item.Description = translated);
            }
        }
        catch (Exception ex)
        {
            DebugLog.Info("PluginViewModel", $"[PluginVM] Description translation failed: {ex.Message}");
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
