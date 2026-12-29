/*
Copyright (c) PaiMengLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using System.Collections.ObjectModel;
using Microsoft.UI.Xaml.Media.Imaging;

namespace PaiMengLauncher.Models;

public class ScreenshotItem
{
    public string FilePath
    {
        get;
        set;
    }

    public string FileName
    {
        get;
        set;
    }

    public DateTime CreationTime
    {
        get;
        set;
    }

    public BitmapImage ImageSource
    {
        get;
        set;
    }

    /// <summary>Full-resolution source used only when the detail viewer needs it.</summary>
    public BitmapImage FullImageSource
    {
        get;
        set;
    }

    public string SourceLabel
    {
        get;
        set;
    } = "";
}

public class ScreenshotGroup
{
    public string DateKey
    {
        get;
        set;
    }

    public ObservableCollection<ScreenshotItem> Items
    {
        get;
        set;
    } = new();
}
