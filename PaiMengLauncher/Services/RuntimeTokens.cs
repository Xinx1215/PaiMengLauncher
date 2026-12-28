using System.Text;

namespace PaiMengLauncher.Services;

/// <summary>
/// Internal process hand-off tokens. Keeping them out of the IL string heap also
/// prevents shortcut-generating code from baking old helper switches into links.
/// </summary>
internal static class RuntimeTokens
{
    private static string Decode(string value)
        => Encoding.UTF8.GetString(Convert.FromBase64String(value));

    public static string SessionSwitch { get; } = Decode("LS1zZXNzaW9uLTQxYTk=");
    public static string ProfileSwitch { get; } = Decode("LS1oZWxwZXItNjNjMg==");
    public static string BackpackSwitch { get; } = Decode("LS1oZWxwZXItNzdlNQ==");
}
