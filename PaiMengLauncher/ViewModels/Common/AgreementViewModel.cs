/*
Copyright (c) PaiMengLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PaiMengLauncher.Constants;
using PaiMengLauncher.Contracts.Services;
using PaiMengLauncher.Helpers;
using PaiMengLauncher.Services;
using Microsoft.UI.Xaml;
using System.Text;
using System.Diagnostics;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace PaiMengLauncher.ViewModels
{
    public partial class AgreementViewModel : ObservableObject
    {
        private readonly ILocalSettingsService _localSettingsService;
        private CancellationTokenSource? _agreementTranslationCts;
        public AgreementDocument Agreement { get; } = new();

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(AgreementVisibility))]
        [NotifyPropertyChangedFor(nameof(IconCheckVisibility))]
        [NotifyPropertyChangedFor(nameof(DataDirVisibility))]
        [NotifyPropertyChangedFor(nameof(CompleteVisibility))]
        private bool _isIconCheckMode;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(AgreementVisibility))]
        [NotifyPropertyChangedFor(nameof(IconCheckVisibility))]
        [NotifyPropertyChangedFor(nameof(DataDirVisibility))]
        [NotifyPropertyChangedFor(nameof(TrustVisibility))]
        [NotifyPropertyChangedFor(nameof(CompleteVisibility))]
        private bool _isDataDirMode;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(AgreementVisibility))]
        [NotifyPropertyChangedFor(nameof(IconCheckVisibility))]
        [NotifyPropertyChangedFor(nameof(DataDirVisibility))]
        [NotifyPropertyChangedFor(nameof(TrustVisibility))]
        [NotifyPropertyChangedFor(nameof(CompleteVisibility))]
        private bool _isTrustMode;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(AgreementVisibility))]
        [NotifyPropertyChangedFor(nameof(IconCheckVisibility))]
        [NotifyPropertyChangedFor(nameof(DataDirVisibility))]
        [NotifyPropertyChangedFor(nameof(TrustVisibility))]
        [NotifyPropertyChangedFor(nameof(CompleteVisibility))]
        private bool _isCompleteMode;

        [ObservableProperty] private string _dataPath = Helpers.AppPaths.DataDir;

        [ObservableProperty] private string _cachePath = Helpers.AppPaths.CacheDir;

        [ObservableProperty] private bool _isTelemetryEnabled;

        public Visibility AgreementVisibility =>
            (!IsIconCheckMode && !IsDataDirMode && !IsTrustMode && !IsCompleteMode)
                ? Visibility.Visible
                : Visibility.Collapsed;

        public Visibility IconCheckVisibility =>
            (IsIconCheckMode && !IsDataDirMode && !IsTrustMode && !IsCompleteMode)
                ? Visibility.Visible
                : Visibility.Collapsed;

        public Visibility DataDirVisibility =>
            (IsDataDirMode && !IsTrustMode && !IsCompleteMode) ? Visibility.Visible : Visibility.Collapsed;

        public Visibility TrustVisibility =>
            (IsTrustMode && !IsCompleteMode) ? Visibility.Visible : Visibility.Collapsed;

        public Visibility CompleteVisibility => IsCompleteMode ? Visibility.Visible : Visibility.Collapsed;

        public Visibility HintVisibility =>
            (Agreement.HasRead || HasAgreementLoadFailed || IsAgreementLoading)
                ? Visibility.Collapsed
                : Visibility.Visible;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(LoadingVisibility))]
        [NotifyPropertyChangedFor(nameof(HintVisibility))]
        private bool _isAgreementLoading;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(AgreementErrorVisibility))]
        [NotifyPropertyChangedFor(nameof(HintVisibility))]
        [NotifyPropertyChangedFor(nameof(SkipHintVisibility))]
        [NotifyPropertyChangedFor(nameof(CanAcceptAgreement))]
        private bool _hasAgreementLoadFailed;

        public Visibility LoadingVisibility => IsAgreementLoading ? Visibility.Visible : Visibility.Collapsed;

        public Visibility AgreementErrorVisibility =>
            HasAgreementLoadFailed ? Visibility.Visible : Visibility.Collapsed;

        public Visibility SkipHintVisibility =>
            HasAgreementLoadFailed ? Visibility.Visible : Visibility.Collapsed;

        public bool CanAcceptAgreement => Agreement.HasRead || HasAgreementLoadFailed;

        private static bool IsSimplifiedChinese
        {
            get
            {
                var culture = ResourceExtensions.CurrentCulture;
                if (string.IsNullOrWhiteSpace(culture))
                {
                    culture = Windows.System.UserProfile.GlobalizationPreferences.Languages.FirstOrDefault();
                }

                return culture != null && culture.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
            }
        }

        public async Task InitializeAgreementTextAsync()
        {
            if (IsAgreementLoading || Agreement.Text.Length > 0) return;

            Agreement.IsChecked = false;
            IsAgreementLoading = true;
            HasAgreementLoadFailed = false;

            // The agreement is part of the application itself. Keep it available offline
            // instead of depending on the upstream agreement server, which this fork
            // intentionally does not use.
            Agreement.ShowOriginal(GetBundledAgreementText(IsSimplifiedChinese));
            HasAgreementLoadFailed = false;
            IsAgreementLoading = false;
        }

        private static string GetBundledAgreementText(bool simplifiedChinese) => simplifiedChinese
            ? """
派蒙启动器用户协议与风险告知
更新日期：2026年12月28日

欢迎使用派蒙启动器（以下简称“本启动器”）。请在使用前完整阅读本协议。继续使用、勾选同意或启用任何功能，即表示你已理解并接受以下内容。

一、工具性质与来源关系
1. 本启动器是非官方、第三方的原神辅助启动与插件管理工具，不是游戏官方产品。
2. 本启动器使用了公开的 FufuLauncher／芙芙启动器相关开源代码及衍生修改。除对上述源码的继承、使用与署名关系外，本启动器与芙芙作者、芙芙重制版作者及其关联方不存在隶属、雇佣、合作、授权、代运营或背书关系。
3. 本启动器所用源码为公开项目代码及维护者独立修改，并非由芙芙作者为本启动器提供、发布或背书的官方版本。开源组件仍受各自许可证和版权声明约束。
4. 本启动器与米哈游／HoYoverse／Cognosphere及其关联公司亦无关联。“原神”等名称、商标、游戏内容与虚拟资产归其权利人所有。

二、第三方插件与修改功能
1. 启动器可能加载官方风格插件、第三方插件、注入模块、性能或画面修改。各插件由其作者独立提供，维护者不保证其功能、安全性、兼容性、持续可用性或合法性。
2. 请只启用来源可信、自己理解用途的插件，并自行备份配置。插件的更新、数据收集、网络请求或账号操作由插件作者及其行为负责。

三、账号及使用风险
1. 使用本启动器、游戏插件、注入、帧率解锁、画面修改或其他非官方功能，可能违反游戏运营方的用户协议、规则或检测政策，并可能导致警告、功能限制、数据异常、账号暂时或永久封禁、虚拟财产或存档损失。
2. 维护者不保证账号安全、不被检测、不被封禁或解除处罚，也不承诺任何功能的商业可用性、无错误或不中断。是否使用及承担相应风险由你自行决定。

四、免责声明
1. 在适用法律允许的最大范围内，对于因下载、安装、使用、无法使用或依赖本启动器、其插件、更新或相关服务而造成的账号封禁、限制、扣分、数据丢失或损坏、虚拟财产损失、设备故障、运行异常、时间或利润损失及其他直接或间接损失，维护者不承担责任。
2. 本启动器按“现状”和“现有可用功能”提供。你可随时停止使用并卸载启动器；卸载不会自动撤销运营方依据其规则作出的处罚。

五、合规与安全
1. 你应遵守所在地法律法规及游戏规则，仅为个人合法用途使用本启动器，不得利用其从事侵权、恶意攻击、传播恶意程序或其他违法活动。
2. 请妥善保管账号与设备信息。第三方插件、非官方下载源、修改版安装包或他人代操作带来的风险由使用者自行承担。

六、其他
本协议随版本更新；重大内容调整将在后续版本中提示。若不同意本协议，请退出并勿使用本启动器。
"""
            : """
Paimon Launcher User Agreement and Risk Notice
Last updated: December 28, 2026

Welcome to Paimon Launcher ("the Launcher"). Read this agreement in full before use. Continuing to use the Launcher, checking the agreement box, or enabling any feature means that you understand and accept the following terms.

1. Nature and source of the project
This is an unofficial, third-party helper launcher and plugin manager for Genshin Impact. It is not a game-official product and is not affiliated with miHoYo, HoYoverse, Cognosphere, or their affiliates. Game names, trademarks, content, and virtual assets belong to their respective rights holders.
The Launcher uses publicly available FufuLauncher open-source code and modifications derived from it. Apart from that source-code lineage and the attribution required by the applicable licenses, the Launcher has no affiliation, employment, partnership, authorization, agency, or endorsement relationship with the authors of Fufu Launcher or its remastered edition. Its source code comes from the public project and independent modifications; it is not an official build provided, published, or endorsed by those authors. Open-source components remain subject to their own licenses and copyright notices.

2. Third-party plugins and modifications
The Launcher may load plugins, injected modules, performance tweaks, or visual modifications supplied by independent authors. Their functionality, security, compatibility, availability, and legality are not guaranteed. Enable only plugins that you understand and trust, and back up your own configuration. Plugin updates, data collection, network requests, or account actions are the responsibility of the respective plugin authors.

3. Account and usage risks
Using the Launcher, plugins, injection, frame-rate unlocking, visual modifications, or other unofficial features may violate the game operator's terms, rules, or enforcement policies. It may result in warnings, feature restrictions, data anomalies, temporary or permanent account bans, or loss of virtual property or saves. The maintainer does not guarantee account safety, undetectability, immunity from or reversal of penalties, or that any feature will be commercially available, error-free, or uninterrupted. You decide whether to use the Launcher and accept the associated risks.

4. Disclaimer of liability
To the maximum extent permitted by applicable law, the maintainer accepts no liability for account bans, restrictions, penalties, data loss or corruption, virtual-property loss, device failure, operational errors, loss of time or profits, or other direct or indirect loss arising from downloading, installing, using, being unable to use, or relying on the Launcher, its plugins, updates, or related services.
The Launcher is provided "as is" and "as available." You may stop using it and uninstall it at any time. Uninstalling the Launcher does not reverse a penalty imposed by the game operator under its rules.

5. Compliance and security
Follow applicable laws and game rules. Use the Launcher only for lawful personal purposes. Keep your account and device credentials secure. Risks introduced by third-party plugins, unofficial download sources, modified installers, or another person operating the Launcher on your behalf are borne by the user.

6. Changes
This agreement may be updated with new releases. Material changes will be presented in a later version. If you do not agree, exit and do not use the Launcher.
""";

        private async Task TranslateAgreementInBackgroundAsync(string remoteText, string targetLang)
        {
            _agreementTranslationCts?.Cancel();
            using var translationCts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            _agreementTranslationCts = translationCts;

            try
            {
                var (translated, allSucceeded) = await TranslationService.Instance.TryTranslateParagraphAsync(
                    remoteText, $"en|{targetLang}", translationCts.Token);
                if (!translationCts.IsCancellationRequested && allSucceeded)
                {
                    Agreement.TryShowTranslation(remoteText, translated);
                }
            }
            catch
            {
                // Keep already-displayed remoteText on cancellation or translation failure.
            }
            finally
            {
                if (ReferenceEquals(_agreementTranslationCts, translationCts))
                {
                    _agreementTranslationCts = null;
                }
            }
        }

        private static bool IsUsableAgreement(string text)
        {
            if (string.IsNullOrWhiteSpace(text) || text.Length < 80) return false;

            var head = text[..Math.Min(200, text.Length)];
            return !head.Contains("<html", StringComparison.OrdinalIgnoreCase) &&
                   !head.Contains("<!DOCTYPE", StringComparison.OrdinalIgnoreCase);
        }

        private static async Task<string> FetchAgreementTextAsync(string url)
        {
            var handler = new HttpClientHandler
            {
                AutomaticDecompression = System.Net.DecompressionMethods.All
            };

            using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(8) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64)");

            var bytes = await client.GetByteArrayAsync(url);
            var text = Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF');
            return text.Replace("\r\n", "\n").Replace('\r', '\n').Trim();
        }

        public IAsyncRelayCommand TroubleshootIconsCommand
        {
            get;
        }

        public IAsyncRelayCommand BrowseDataPathCommand
        {
            get;
        }

        public IAsyncRelayCommand BrowseCachePathCommand
        {
            get;
        }

        [ObservableProperty] [NotifyPropertyChangedFor(nameof(PathErrorVisibility))]
        private string _pathError = string.Empty;

        public Visibility PathErrorVisibility =>
            string.IsNullOrEmpty(PathError) ? Visibility.Collapsed : Visibility.Visible;

        public AgreementViewModel(ILocalSettingsService localSettingsService)
        {
            _localSettingsService = localSettingsService;
            Agreement.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName != nameof(AgreementDocument.HasRead)) return;
                OnPropertyChanged(nameof(HintVisibility));
                OnPropertyChanged(nameof(CanAcceptAgreement));
            };

            TroubleshootIconsCommand = new AsyncRelayCommand(OnIconsMissingAsync);
            BrowseDataPathCommand = new AsyncRelayCommand(PickDataPathAsync);
            BrowseCachePathCommand = new AsyncRelayCommand(PickCachePathAsync);
        }

        public void EnterIconCheckStep()
        {
            IsIconCheckMode = true;
        }

        public void EnterDataDirStep()
        {
            IsDataDirMode = true;
        }

        public async Task InitTelemetryChoiceAsync()
        {
            IsTelemetryEnabled = await TelemetryOptIn.ResolveEnabledAsync(_localSettingsService);
        }

        public async Task<bool> TryPrepareDataDirStepAsync()
        {
            try
            {
                var validationError = Helpers.AppPaths.ValidateCustomPaths(DataPath, CachePath);
                if (validationError != null)
                {
                    PathError = validationError;
                    return false;
                }

                if (!Helpers.AppPaths.SaveCustomPaths(DataPath, CachePath))
                {
                    PathError = string.Format("StoragePath_Error_SaveFailed".GetLocalized(),
                        "StoragePath_Error_MigrationActive".GetLocalized());
                    return false;
                }

                DataPath = Helpers.AppPaths.DataDir;
                CachePath = Helpers.AppPaths.CacheDir;
                Helpers.AppPaths.FinalizeFirstRun();

                await TelemetryOptIn.SaveUserChoiceAsync(_localSettingsService, IsTelemetryEnabled);

                PathError = string.Empty;
                return true;
            }
            catch (Exception ex)
            {
                PathError = string.Format("StoragePath_Error_SaveFailed".GetLocalized(), ex.Message);
                DebugLog.Info("AgreementViewModel", $"[Agreement] TryPrepareDataDirStep failed: {ex}");
                return false;
            }
        }

        public void EnterTrustStep()
        {
            IsTrustMode = true;
        }

        public void EnterCompleteStep()
        {
            IsCompleteMode = true;
        }

        public async Task<bool> SaveAgreementAcceptedAsync()
        {
            try
            {
                if (await _localSettingsService.TrySaveSettingAsync("UserAgreementAccepted", true))
                {
                    return true;
                }

                PathError = string.Format("StoragePath_Error_SaveFailed".GetLocalized(), "UserAgreementAccepted");
                return false;
            }
            catch (Exception ex)
            {
                PathError = string.Format("StoragePath_Error_SaveFailed".GetLocalized(), ex.Message);
                DebugLog.Info("AgreementViewModel", $"[Agreement] SaveAgreementAcceptedAsync failed: {ex}");
                return false;
            }
        }

        public bool TryRestart()
        {
            if (AppRestartHelper.TryRestart())
            {
                return true;
            }

            DebugLog.Info("AgreementViewModel", "[Agreement] Manual restart failed");
            return false;
        }

        private Task OnIconsMissingAsync()
        {
            return Task.CompletedTask;
        }

        private async Task PickDataPathAsync()
        {
            var folder = await PickFolderAsync();
            if (folder != null)
            {
                PathError = string.Empty;
                DataPath = folder;
            }
        }

        private async Task PickCachePathAsync()
        {
            var folder = await PickFolderAsync();
            if (folder != null)
            {
                PathError = string.Empty;
                CachePath = folder;
            }
        }

        private static async Task<string?> PickFolderAsync()
            => await FilePickerService.PickFolderAsync(null, PickerLocationId.ComputerFolder);
    }
}
