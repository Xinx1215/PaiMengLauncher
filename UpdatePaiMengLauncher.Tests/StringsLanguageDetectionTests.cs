using Updater;
using Xunit;

namespace UpdatePaiMengLauncher.Tests;

public sealed class StringsLanguageDetectionTests
{
    [Theory]
    [InlineData(new[] { "UpdatePaiMengLauncher.exe", "--lang=vi-VN" }, "en", "vi-VN")]
    [InlineData(new[] { "UpdatePaiMengLauncher.exe", "--lang", "vi-VN" }, "zh", "vi-VN")]
    [InlineData(new[] { "UpdatePaiMengLauncher.exe", "--lang=zh-CN" }, "zh", "zh-CN")]
    [InlineData(new[] { "UpdatePaiMengLauncher.exe", "--lang=zh-CN" }, "en", "en-US")]
    [InlineData(new[] { "UpdatePaiMengLauncher.exe", "--lang=en-US" }, "zh", "zh-CN")]
    [InlineData(new[] { "UpdatePaiMengLauncher.exe", "--lang=fr-FR" }, "zh", "zh-CN")]
    [InlineData(new[] { "UpdatePaiMengLauncher.exe", "--lang=fr-FR" }, "de", "en-US")]
    [InlineData(new[] { "UpdatePaiMengLauncher.exe" }, "vi", "vi-VN")]
    [InlineData(new[] { "UpdatePaiMengLauncher.exe" }, "zh", "zh-CN")]
    [InlineData(new[] { "UpdatePaiMengLauncher.exe" }, "de", "en-US")]
    public void DetectLanguagePreservesNonVietnameseBehavior(string[] args, string systemIso, string expected)
    {
        Assert.Equal(expected, Strings.DetectLanguage(args, systemIso));
    }
}
