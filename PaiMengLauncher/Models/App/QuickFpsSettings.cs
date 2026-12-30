/*
Copyright (c) PaiMengLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

namespace PaiMengLauncher.Models;

public sealed class QuickFpsSettings
{
    public const int SlotCount = 5;
    public const int MinHotkeyFps = 60;
    public const int MaxFps = 100000;

    private static readonly int[] DefaultSlotFps = [30, 60, 90, 120, 144];

    public bool Enabled
    {
        get;
        set;
    }

    public bool SwitchPresetsEnabled
    {
        get;
        set;
    } = true;

    public bool AdjustEnabled
    {
        get;
        set;
    } = false;

    public bool ListenOnlyWhileGameRunning
    {
        get;
        set;
    } = true;

    public int AdjustStep
    {
        get;
        set;
    } = 10;

    public int IncreaseKey
    {
        get;
        set;
    } = 0;

    public int DecreaseKey
    {
        get;
        set;
    } = 0;

    public int[] SlotFps
    {
        get;
        set;
    } = [30, 60, 90, 120, 144];

    public int[] SlotKeys
    {
        get;
        set;
    } = new int[SlotCount];

    /// <summary>Missing in pre-1.7.6.6 settings; non-null values keep later key choices intact.</summary>
    public int? SettingsVersion { get; set; }

    public void Normalize()
    {
        if (SettingsVersion is null)
        {
            // Old builds silently enabled arrow-key adjustment by default. Migrate
            // only that untouched default; explicitly chosen keys remain supported.
            if (AdjustEnabled && IncreaseKey == 0x26 && DecreaseKey == 0x28)
            {
                AdjustEnabled = false;
                IncreaseKey = 0;
                DecreaseKey = 0;
            }
            SettingsVersion = 2;
        }
        AdjustStep = Math.Clamp(AdjustStep, 1, MaxFps);
        IncreaseKey = NormalizeKey(IncreaseKey, 0);
        DecreaseKey = NormalizeKey(DecreaseKey, 0);

        var fps = new int[SlotCount];
        var keys = new int[SlotCount];
        for (var i = 0; i < SlotCount; i++)
        {
            fps[i] = SlotFps != null && i < SlotFps.Length
                ? Math.Clamp(SlotFps[i], 1, MaxFps)
                : DefaultSlotFps[i];
            keys[i] = SlotKeys != null && i < SlotKeys.Length
                ? NormalizeKey(SlotKeys[i], 0)
                : 0;
        }

        SlotFps = fps;
        SlotKeys = keys;

        // Slots are matched before adjustment keys. Remove duplicate bindings so
        // every configured action has one unambiguous key.
        var used = new HashSet<int>();
        if (SwitchPresetsEnabled)
        {
            for (var i = 0; i < keys.Length; i++)
            {
                if (keys[i] == 0) continue;
                if (!used.Add(keys[i])) keys[i] = 0;
            }
        }
        if (AdjustEnabled)
        {
            if (IncreaseKey != 0 && !used.Add(IncreaseKey)) IncreaseKey = 0;
            if (DecreaseKey != 0 && !used.Add(DecreaseKey)) DecreaseKey = 0;
        }
    }

    public QuickFpsSettings Clone() => new()
    {
        Enabled = Enabled,
        SwitchPresetsEnabled = SwitchPresetsEnabled,
        AdjustEnabled = AdjustEnabled,
        ListenOnlyWhileGameRunning = ListenOnlyWhileGameRunning,
        AdjustStep = AdjustStep,
        IncreaseKey = IncreaseKey,
        DecreaseKey = DecreaseKey,
        SlotFps = (int[])SlotFps.Clone(),
        SlotKeys = (int[])SlotKeys.Clone()
        , SettingsVersion = SettingsVersion
    };

    private static int NormalizeKey(int key, int fallback) => key is >= 0 and < 256 ? key : fallback;
}
