/*
Copyright (c) PaiMengLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using PaiMengLauncher.Contracts.Services;
using PaiMengLauncher.Helpers;
using PaiMengLauncher.Services.AuthTicket;
using PaiMengLauncher.Services.GameServer;
using PaiMengLauncher.ViewModels;

namespace PaiMengLauncher.Services;

public partial class GameLauncherService : IGameLauncherService
{
    private readonly ILocalSettingsService _localSettingsService;
    private readonly IGameConfigService _gameConfigService;
    private readonly ILauncherService _launcherService;
    private readonly ControlPanelViewModel _controlPanelModel;
    private readonly GameServerConfigurationService _gameServerConfigurationService;
    private readonly LightweightPluginService _lightweightPluginService;
    private readonly PluginGameVersionGuard _pluginGameVersionGuard;
    private readonly ConstraintService _constraintService;
    private readonly IScreenshotService _screenshotService;
    private readonly QuickFpsHotkeyService _quickFpsHotkeyService;
    private readonly IAuthTicketService _authTicketService;
    private readonly AccountManager _accountManager;
    private readonly GameRegistrySnapshot _registrySnapshot = new();
    private readonly CodeSigning.ModTrustGate _modTrustGate;

    // The UI toggle, startup path and readback all share this gate. In particular a launch
    // immediately after changing the switch must not read the old database value.
    private readonly SemaphoreSlim _injectionSettingGate = new(1, 1);

    public GameLauncherService(
        ILocalSettingsService localSettingsService,
        IGameConfigService gameConfigService,
        ILauncherService launcherService,
        ControlPanelViewModel controlPanelModel,
        IScreenshotService screenshotService,
        QuickFpsHotkeyService quickFpsHotkeyService,
        IAuthTicketService authTicketService,
        AccountManager accountManager,
        GameServerConfigurationService gameServerConfigurationService,
        LightweightPluginService lightweightPluginService,
        PluginGameVersionGuard pluginGameVersionGuard,
        ConstraintService constraintService,
        CodeSigning.ModTrustGate modTrustGate)
    {
        _localSettingsService = localSettingsService;
        _gameConfigService = gameConfigService;
        _launcherService = launcherService;
        _controlPanelModel = controlPanelModel;
        _screenshotService = screenshotService;
        _quickFpsHotkeyService = quickFpsHotkeyService;
        _authTicketService = authTicketService;
        _accountManager = accountManager;
        _gameServerConfigurationService = gameServerConfigurationService;
        _lightweightPluginService = lightweightPluginService;
        _pluginGameVersionGuard = pluginGameVersionGuard;
        _constraintService = constraintService;
        _modTrustGate = modTrustGate;
    }
}
