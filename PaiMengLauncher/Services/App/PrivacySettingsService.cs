/*
Copyright (c) PaiMengLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Messaging;
using PaiMengLauncher.Contracts.Services;
using PaiMengLauncher.Helpers;
using PaiMengLauncher.Messages;

namespace PaiMengLauncher.Services;

/// <summary>
/// Local-only display preferences. Hiding a value never changes account data,
/// API responses, play-time history or game files.
/// </summary>
public sealed partial class PrivacySettingsService : ObservableObject
{
    private const string KeyPrefix = "Privacy.";
    private readonly ILocalSettingsService _settings;
    private bool _isLoading;

    [ObservableProperty] private bool _hideMiyousheName;
    [ObservableProperty] private bool _hideMiyousheUid;
    [ObservableProperty] private bool _hideGameUid;
    [ObservableProperty] private bool _hideGameName;
    [ObservableProperty] private bool _hideGameLevel;
    [ObservableProperty] private bool _hideIpRegion;
    [ObservableProperty] private bool _hideGender;
    [ObservableProperty] private bool _hideTotalPlayTime;
    [ObservableProperty] private bool _hideAveragePlayTime;
    [ObservableProperty] private bool _hideDailyPlayTime;
    [ObservableProperty] private bool _hideCommunityLikes;
    [ObservableProperty] private bool _hideCommunityPosts;
    [ObservableProperty] private bool _hideCommunityReplies;

    public string HiddenValue => "Privacy_HiddenValue".GetLocalized();

    public PrivacySettingsService(ILocalSettingsService settings)
    {
        _settings = settings;
    }

    public async Task LoadAsync()
    {
        _isLoading = true;
        try
        {
            HideMiyousheName = await ReadBooleanAsync(nameof(HideMiyousheName));
            HideMiyousheUid = await ReadBooleanAsync(nameof(HideMiyousheUid));
            HideGameUid = await ReadBooleanAsync(nameof(HideGameUid));
            HideGameName = await ReadBooleanAsync(nameof(HideGameName));
            HideGameLevel = await ReadBooleanAsync(nameof(HideGameLevel));
            HideIpRegion = await ReadBooleanAsync(nameof(HideIpRegion));
            HideGender = await ReadBooleanAsync(nameof(HideGender));
            HideTotalPlayTime = await ReadBooleanAsync(nameof(HideTotalPlayTime));
            HideAveragePlayTime = await ReadBooleanAsync(nameof(HideAveragePlayTime));
            HideDailyPlayTime = await ReadBooleanAsync(nameof(HideDailyPlayTime));
            HideCommunityLikes = await ReadBooleanAsync(nameof(HideCommunityLikes));
            HideCommunityPosts = await ReadBooleanAsync(nameof(HideCommunityPosts));
            HideCommunityReplies = await ReadBooleanAsync(nameof(HideCommunityReplies));
        }
        finally
        {
            _isLoading = false;
        }
    }

    private async Task<bool> ReadBooleanAsync(string propertyName)
    {
        try
        {
            object? value = await _settings.ReadSettingAsync(KeyPrefix + propertyName);
            return value switch
            {
                bool flag => flag,
                string text => bool.TryParse(text, out bool parsed) && parsed,
                _ => false
            };
        }
        catch (Exception ex)
        {
            DebugLog.Info(nameof(PrivacySettingsService),
                $"Unable to read {propertyName}; keeping it visible ({ex.GetType().Name}).");
            return false;
        }
    }

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (_isLoading || string.IsNullOrEmpty(e.PropertyName))
            return;

        bool? value = e.PropertyName switch
        {
            nameof(HideMiyousheName) => HideMiyousheName,
            nameof(HideMiyousheUid) => HideMiyousheUid,
            nameof(HideGameUid) => HideGameUid,
            nameof(HideGameName) => HideGameName,
            nameof(HideGameLevel) => HideGameLevel,
            nameof(HideIpRegion) => HideIpRegion,
            nameof(HideGender) => HideGender,
            nameof(HideTotalPlayTime) => HideTotalPlayTime,
            nameof(HideAveragePlayTime) => HideAveragePlayTime,
            nameof(HideDailyPlayTime) => HideDailyPlayTime,
            nameof(HideCommunityLikes) => HideCommunityLikes,
            nameof(HideCommunityPosts) => HideCommunityPosts,
            nameof(HideCommunityReplies) => HideCommunityReplies,
            _ => null
        };
        if (value is null)
            return;

        WeakReferenceMessenger.Default.Send(new PrivacySettingsChangedMessage());
        _ = SaveAsync(e.PropertyName, value.Value);
    }

    private async Task SaveAsync(string propertyName, bool value)
    {
        try
        {
            if (!await _settings.TrySaveSettingAsync(KeyPrefix + propertyName, value))
                DebugLog.Warn(nameof(PrivacySettingsService), $"Failed to persist {propertyName}.");
        }
        catch (Exception ex)
        {
            DebugLog.Warn(nameof(PrivacySettingsService),
                $"Failed to persist {propertyName} ({ex.GetType().Name}).");
        }
    }
}
