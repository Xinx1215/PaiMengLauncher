/*
Copyright (c) PaiMengLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using PaiMengLauncher.Contracts.Services;
using PaiMengLauncher.Services;

namespace PaiMengLauncher.ViewModels;

/// <summary>
/// Presentation-only snapshot for a bound game role. The raw role and its game UID
/// remain available for switching and copying only while they are not hidden.
/// </summary>
public sealed class BoundRoleDisplayItem
{
    public BoundRoleDisplayItem(GameRoleInfo role, PrivacySettingsService privacy)
    {
        Nickname = privacy.HideGameName ? privacy.HiddenValue : role.nickname;
        RegionName = role.region_name;
        LevelText = privacy.HideGameLevel ? privacy.HiddenValue : $"Lv. {role.level}";
        Subtitle = $"{RegionName} | {LevelText}";
        GameUid = privacy.HideGameUid ? privacy.HiddenValue : role.game_uid;
        CopyGameUid = privacy.HideGameUid ? string.Empty : role.game_uid;
        CanCopyGameUid = !privacy.HideGameUid;
    }

    public string Nickname { get; }
    public string RegionName { get; }
    public string LevelText { get; }
    public string Subtitle { get; }
    public string GameUid { get; }
    public string CopyGameUid { get; }
    public bool CanCopyGameUid { get; }
}
