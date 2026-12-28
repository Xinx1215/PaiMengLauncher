# 派蒙启动器 · PaiMengLauncher

一个面向 Windows 的非官方、第三方原神辅助启动器与插件管理器。本仓库是派蒙启动器的**开源源码仓库**，当前源码版本为 **v1.7.5.8（离线精简分支）**。

> 本项目不是米哈游 / HoYoverse / Cognosphere 的官方产品，也与它们不存在关联。项目使用了公开的 FufuLauncher（芙芙启动器）相关源码并进行独立修改；除源码继承与署名关系外，本项目与原作者、芙芙重制版作者不存在隶属、合作、授权、代运营或背书关系。原始 MIT 许可证与版权声明见 [LICENSE](LICENSE)。

## 这个分支做了什么

- **独立品牌与程序结构**：主程序、更新器、程序集与命名空间迁移为 `PaiMengLauncher`；主插件目录为 `Plugins\PaiMengPlugin`，目标文件为 `PaiMengPlugin.dll`，并提供旧目录、旧文件名和禁用状态的迁移识别。
- **插件管理**：统一配置界面可选择插件库内带配置文件的所有插件；支持布尔、数值、文本与快捷键配置、搜索、收藏及多套预设，写入后回读当前配置。
- **界面与资源**：派蒙图标使用高清母图并嵌入多尺寸图标；提供可选的“在非主页展示壁纸”（默认关闭）；插件配置工具栏支持收起顶栏、插件管理、打开当前插件目录、重新读取配置和启动游戏。
- **离线协议**：用户协议内置在中英文版本中，启动时不需要从网络读取协议或等待机器翻译；协议说明了非官方性质、第三方插件及账号风险。
- **离线精简与遥测**：v1.7.5.8 停用遥测收集与上传，相关开关显示为已停用；停用应用内在线更新、插件商店等依赖上游服务的入口。部分地址使用本机无效占位地址，**不代表程序中所有功能都完全离线**，详见 [PRIVACY.md](PRIVACY.md)。
- **稳定性与性能修复**：修复设置保存失败仍显示成功、预设切换先改指针再写配置、部分壁纸加载竞态；移除插件批量加载的人为延时；改进 FPS 悬浮窗的停止、订阅顺序和空闲开销；加强旧数据/旧插件迁移的只读回退与兼容。

完整的源码打包说明见 [源码说明.md](源码说明.md)。

## 功能概览

派蒙启动器在保留启动、账号与游戏管理、插件注入、配置预设、个性化背景、实时便笺、截图与若干游戏工具的基础上，重点维护离线可用路径。此分支仍处于持续整理阶段，不同在线功能的可用性取决于上游接口和本地配置；请以实际界面及源码为准。

插件注入、游戏参数修改等可能违反游戏运营方的用户协议，并可能导致警告、功能限制、账号封禁或存档损失。第三方插件由其各自作者独立提供。是否使用及承担何种风险由使用者自行决定。

## 构建

要求：Windows 10 19041 或更新版本 / Windows 11（x64）、.NET SDK 10.0.100 或兼容的更新 feature band；首次还原依赖需要访问 NuGet。主程序目标框架为 `net8.0-windows10.0.26100.0`。

```powershell
dotnet restore .\PaiMengLauncher\PaiMengLauncher.csproj -r win-x64
dotnet build .\PaiMengLauncher\PaiMengLauncher.csproj -c Release -p:Platform=x64 -r win-x64 --no-restore -m:1
```

独立 WPF 更新器的构建：

```powershell
dotnet restore .\UpdatePaiMengLauncher\UpdatePaiMengLauncher.csproj
dotnet build .\UpdatePaiMengLauncher\UpdatePaiMengLauncher.csproj -c Release --no-restore
```

主程序是非 MSIX 打包应用，运行时需要完整的输出目录；不要把单个 EXE 单独复制运行。安装脚本位于 [installer/PaiMengLauncher.iss](installer/PaiMengLauncher.iss)，真实的 Inno Setup 构建通常还需要按本机目录调整输出路径、准备发布暂存目录以及管理员清单修补工具。仓库不包含用户数据、私人签名密钥或安装产物。

## 数据与兼容

- 数据根目录默认是 `%LOCALAPPDATA%\PaiMengLauncherWhite`，自定义数据与缓存目录由 `Settings\paths.json` 管理；隔离测试可使用环境变量 `FUFU_LAUNCHER_DATA_ROOT`。
- 旧版本的数据目录、主插件目录与 DLL 名称会在必要时迁移或作为回退读取；旧加密格式、证书主题、上游公开地址等保留用于兼容，因此源码中仍能看到历史技术名称。
- 随项目保留的 `Assets`、字体、图标与默认插件二进制来自公开上游或相关权利人，各自许可证和声明仍然适用；本仓库没有重新授权第三方资产或插件二进制。

## 许可证与致谢

派蒙启动器的修改部分沿仓库根目录的 MIT 许可证发布；原始版权归 Dev. CodeCubist 及原项目贡献者所有。感谢 FufuLauncher 公开源码与相关开源组件。使用、分发或二次修改前请保留 [LICENSE](LICENSE) 及适用的第三方声明。

---

## English summary

**PaiMengLauncher** is an unofficial, third-party Windows helper launcher and plugin manager for Genshin Impact, independently modified from the publicly available FufuLauncher codebase. It is not affiliated with or endorsed by HoYoverse, miHoYo, Cognosphere, or the original FufuLauncher authors. Version **1.7.5.8** is an offline-focused source snapshot with telemetry disabled, an offline built-in agreement, improved plugin configuration, high-DPI branding, and stability fixes. Game modifications may violate the game's terms and risk account restrictions. See [LICENSE](LICENSE) and [源码说明.md](源码说明.md) for licensing and build details.
