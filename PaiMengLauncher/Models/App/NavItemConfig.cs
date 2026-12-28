using System.ComponentModel;

namespace PaiMengLauncher.Models;

public class NavItemConfig : INotifyPropertyChanged
{
    public string DisplayName
    {
        get;
        init;
    } = "";

    private bool _isUserVisible = true;

    public bool IsUserVisible
    {
        get => _isUserVisible;
        set
        {
            if (IsForceVisible || _isUserVisible == value) return;
            _isUserVisible = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsUserVisible)));
            VisibilityChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public bool IsForceVisible
    {
        get;
        init;
    }

    /// <summary>
    /// 控制此项目的侧栏可见性是否可由用户在设置中修改。
    /// 即使禁用开关，也保留项目以及已保存的可见性状态。
    /// </summary>
    public bool IsVisibilityToggleEnabled
    {
        get;
        init;
    } = true;

    public event PropertyChangedEventHandler? PropertyChanged;
    public event EventHandler? VisibilityChanged;
}
