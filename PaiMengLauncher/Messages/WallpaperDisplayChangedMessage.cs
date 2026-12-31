/*
Copyright (c) PaiMengLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using Microsoft.UI.Xaml.Media;

namespace PaiMengLauncher.Messages
{
    /// <summary>主页当前实际显示的壁纸，供其他页面背景与图像源预览共用。</summary>
    public sealed class WallpaperDisplayChangedMessage
    {
        public WallpaperDisplayChangedMessage(ImageSource imageSource, string? sourceFilePath = null)
        {
            ImageSource = imageSource;
            SourceFilePath = sourceFilePath;
        }

        public ImageSource ImageSource { get; }

        /// <summary>Original local image path, retained for the frosted-backdrop fallback.</summary>
        public string? SourceFilePath { get; }
    }
}
