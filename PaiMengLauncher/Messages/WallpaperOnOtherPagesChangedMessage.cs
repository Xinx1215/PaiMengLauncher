namespace PaiMengLauncher.Messages
{
    /// <summary>通知主窗口立即应用“在非主页展示壁纸”的持久化设置。</summary>
    public sealed class WallpaperOnOtherPagesChangedMessage
    {
        public bool IsEnabled { get; }

        public WallpaperOnOtherPagesChangedMessage(bool isEnabled) => IsEnabled = isEnabled;
    }
}
