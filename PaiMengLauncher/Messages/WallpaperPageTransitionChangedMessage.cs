namespace PaiMengLauncher.Messages
{
    /// <summary>通知主窗口立即应用跨页壁纸的切入方式。</summary>
    public sealed class WallpaperPageTransitionChangedMessage
    {
        /// <summary>为 true 时直接铺满壁纸，不播放入场滑动或淡入动画。</summary>
        public bool UseDirectDisplay { get; }

        public WallpaperPageTransitionChangedMessage(bool useDirectDisplay) => UseDirectDisplay = useDirectDisplay;
    }
}
