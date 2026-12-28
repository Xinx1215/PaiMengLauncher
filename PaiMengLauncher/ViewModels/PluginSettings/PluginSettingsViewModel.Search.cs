using System.Collections.ObjectModel;
using PaiMengLauncher.Helpers;
using Microsoft.UI.Xaml;

namespace PaiMengLauncher.ViewModels;

public partial class PluginSettingsViewModel
{
    private string _settingSearchQuery = string.Empty;
    private string[] _settingSearchTokens = Array.Empty<string>();

    /// <summary>The settings shown by the page. The complete lists stay intact for editing and presets.</summary>
    public ObservableCollection<PluginSettingItem> VisibleSettings { get; } = new();

    public ObservableCollection<PluginSettingItem> VisiblePinnedSettings { get; } = new();

    public string SettingSearchQuery => _settingSearchQuery;

    public bool IsSettingSearchActive => _settingSearchTokens.Length > 0;

    public string SettingSearchResultText => string.Format(
        "PluginConfigPage_FilteredOptionCount".GetLocalized(),
        VisibleSettings.Count + VisiblePinnedSettings.Count,
        Settings.Count + PinnedSettings.Count);

    public Visibility SettingSearchEmptyVisibility
    {
        get
        {
            var presentationReady = !IsLoadingConfiguration && !HasConfigurationLoadError &&
                                    (IsConfigurationReady || !_deferConfigurationLoading);
            return presentationReady && IsSettingSearchActive &&
                   Settings.Count + PinnedSettings.Count > 0 &&
                   VisibleSettings.Count + VisiblePinnedSettings.Count == 0
                ? Visibility.Visible
                : Visibility.Collapsed;
        }
    }

    public void UpdateSettingSearch(string? query)
    {
        var normalized = (query ?? string.Empty).Trim();
        if (string.Equals(_settingSearchQuery, normalized, StringComparison.Ordinal))
        {
            return;
        }

        _settingSearchQuery = normalized;
        _settingSearchTokens = normalized.Split((char[]?)null,
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        // Never leave a hidden selection that can still be changed by batch actions.
        ClearSelection();
        RefreshVisibleSettings();
        OnPropertyChanged(nameof(SettingSearchQuery));
        NotifySettingSearchStateChanged();
    }

    public void ClearSettingSearch() => UpdateSettingSearch(string.Empty);

    private bool MatchesSettingSearch(PluginSettingItem item)
    {
        if (_settingSearchTokens.Length == 0)
        {
            return true;
        }

        foreach (var token in _settingSearchTokens)
        {
            if (!ContainsSearchText(item.DisplayName, token) &&
                !ContainsSearchText(item.RawDisplayName, token) &&
                !ContainsSearchText(item.SectionKey, token) &&
                !ContainsSearchText(GetSearchAliases(item), token))
            {
                return false;
            }
        }

        return true;
    }

    private static string GetSearchAliases(PluginSettingItem item)
    {
        var aliases = new List<string>();
        if (item.IsPinned)
        {
            aliases.Add("收藏 置顶 pinned favorite favourites");
        }
        else
        {
            aliases.Add("普通 常规 其他 regular others");
        }

        aliases.Add(item.Type.Trim().ToLowerInvariant() switch
        {
            "bool" or "boolean" => "开关 布尔 切换 toggle switch boolean",
            "int" or "integer" or "float" or "double" or "number" => "数值 数字 整数 小数 number numeric",
            "key" or "hotkey" => "键位 按键 快捷键 键盘 key hotkey keyboard",
            "string" or "text" => "文本 文字 字符串 text string",
            _ => string.Empty
        });

        if (item.SectionKey.Length > 0)
        {
            var resourceKey = $"Plugin_{item.SectionKey}";
            aliases.Add(resourceKey.GetLocalizedForCulture("zh-CN"));
            aliases.Add(resourceKey.GetLocalizedForCulture("en-US"));
        }

        return string.Join('\n', aliases);
    }

    private static bool ContainsSearchText(string? value, string token) =>
        !string.IsNullOrEmpty(value) &&
        value.Contains(token, StringComparison.CurrentCultureIgnoreCase);

    private void InsertVisibleSettingIfMatched(PluginSettingItem item, bool pinned)
    {
        if (!MatchesSettingSearch(item))
        {
            return;
        }

        InsertBySettingOrder(pinned ? VisiblePinnedSettings : VisibleSettings, item);
    }

    private void MoveVisibleSettingToPinGroup(PluginSettingItem item, bool pinned)
    {
        // A filtered-out item is not in either visible list; its full-list pin state still changes.
        var source = pinned ? VisibleSettings : VisiblePinnedSettings;
        var destination = pinned ? VisiblePinnedSettings : VisibleSettings;
        if (source.Remove(item) && !destination.Contains(item))
        {
            InsertBySettingOrder(destination, item);
        }
    }

    private void RefreshVisibleSettings()
    {
        // Translation can change which items match. Never retain selection on an item moved out of view.
        ClearSelection();
        VisibleSettings.Clear();
        VisiblePinnedSettings.Clear();
        foreach (var item in PinnedSettings)
        {
            InsertVisibleSettingIfMatched(item, pinned: true);
        }

        foreach (var item in Settings)
        {
            InsertVisibleSettingIfMatched(item, pinned: false);
        }

        NotifySettingSearchStateChanged();
    }

    internal void NotifySettingSearchStateChanged()
    {
        OnPropertyChanged(nameof(IsSettingSearchActive));
        OnPropertyChanged(nameof(SettingSearchResultText));
        OnPropertyChanged(nameof(SettingSearchEmptyVisibility));
    }
}
