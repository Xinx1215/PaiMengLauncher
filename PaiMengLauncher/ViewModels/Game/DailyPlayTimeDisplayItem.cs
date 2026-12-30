/*
Copyright (c) PaiMengLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using PaiMengLauncher.Models;
using PaiMengLauncher.Services;

namespace PaiMengLauncher.ViewModels;

/// <summary>
/// Display-only daily play-time row. Hiding daily play time masks the duration while
/// keeping the calendar row so the history count itself is not changed.
/// </summary>
public sealed class DailyPlayTimeDisplayItem
{
    public DailyPlayTimeDisplayItem(GamePlayTimeRecord record, PrivacySettingsService privacy)
    {
        DayOfWeek = record.DayOfWeek;
        DisplayDate = record.DisplayDate;
        DisplayTime = privacy.HideDailyPlayTime ? privacy.HiddenValue : record.DisplayTime;
    }

    public string DayOfWeek { get; }
    public string DisplayDate { get; }
    public string DisplayTime { get; }
}
