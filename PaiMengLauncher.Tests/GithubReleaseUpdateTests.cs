using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PaiMengLauncher.Models.App;
using PaiMengLauncher.Services;
using Xunit;

namespace PaiMengLauncher.Tests;

public sealed class GithubReleaseUpdateTests
{
    private const string Version = "1.7.6.0";
    private const string InstallerName = "PaiMeng_Setup_v1.7.6.0.exe";
    private const string DownloadUrl =
        "https://github.com/Xinx1215/PaiMengLauncher/releases/download/v1.7.6.0/PaiMeng_Setup_v1.7.6.0.exe";
    private static readonly byte[] Payload = Encoding.UTF8.GetBytes("verified pai-meng installer payload");

    [Theory]
    [InlineData("v1.7.6.0", "1.7.6.0")]
    [InlineData("1.7.6", "1.7.6.0")]
    [InlineData("V2.0", "2.0.0.0")]
    public void StableVersionParsingNormalizesComponents(string input, string expected)
    {
        Assert.True(GithubReleaseUpdatePolicy.TryParseStableVersion(input, out var version));
        Assert.Equal(expected, GithubReleaseUpdatePolicy.FormatVersion(version));
    }

    [Theory]
    [InlineData("")]
    [InlineData("v1.7.6-beta")]
    [InlineData("v1.7.6.0+meta")]
    [InlineData("v1.a.0.0")]
    [InlineData("1.2.3.4.5")]
    [InlineData("v-1.0.0.0")]
    public void UnstableOrMalformedVersionsAreRejected(string input)
    {
        Assert.False(GithubReleaseUpdatePolicy.TryParseStableVersion(input, out _));
    }

    [Fact]
    public void NewerVersionComparisonUsesAllComponents()
    {
        Assert.True(GithubReleaseUpdatePolicy.IsNewerVersion("1.7.6.0", "1.7.5.10"));
        Assert.True(GithubReleaseUpdatePolicy.IsNewerVersion("1.8", "1.7.9.9"));
        Assert.False(GithubReleaseUpdatePolicy.IsNewerVersion("1.7.5.9", "1.7.5.10"));
        Assert.False(GithubReleaseUpdatePolicy.IsNewerVersion("1.7.6.0", "1.7.6"));
        Assert.False(GithubReleaseUpdatePolicy.IsNewerVersion("invalid", "1.7.5.9"));
    }

    [Fact]
    public void PolicyParsesNotesAndSelectsTheVerifiableInstaller()
    {
        var digest = Digest(Payload);
        var json = BuildReleaseJson(digest: digest, extraAssets:
        [
            new Dictionary<string, object?>
            {
                ["name"] = "notes.zip", ["size"] = 123L, ["digest"] = digest,
                ["browser_download_url"] = "https://github.com/Xinx1215/PaiMengLauncher/releases/download/v1.7.6.0/notes.zip"
            },
            new Dictionary<string, object?>
            {
                ["name"] = "PaiMeng_Setup_v1.7.5.10.exe", ["size"] = Payload.Length, ["digest"] = digest,
                ["browser_download_url"] = "https://github.com/Xinx1215/PaiMengLauncher/releases/download/v1.7.6.0/PaiMeng_Setup_v1.7.5.10.exe"
            }
        ]);

        var update = GithubReleaseUpdatePolicy.ParseLatestRelease(json);

        Assert.Equal("v1.7.6.0", update.Tag);
        Assert.Equal(Version, update.Version);
        Assert.Equal("PaiMeng Launcher 1.7.6.0", update.ReleaseName);
        Assert.Equal("## 更新内容\n- 修复若干问题", update.ReleaseNotes);
        Assert.Equal(InstallerName, update.InstallerName);
        Assert.Equal(digest, update.Sha256);
        Assert.Equal(Payload.Length, update.InstallerSize);
        Assert.Equal(DownloadUrl, update.DownloadUrl);
        Assert.NotNull(update.PublishedAt);
    }

    [Fact]
    public void PolicyRejectsDraftPrereleaseMissingDigestAndUntrustedUrls()
    {
        var cases = new Func<string>[]
        {
            () => BuildReleaseJson(draft: true),
            () => BuildReleaseJson(prerelease: true),
            () => BuildReleaseJson(omitDigest: true),
            () => BuildReleaseJson(digest: "sha256:1234"),
            () => BuildReleaseJson(downloadUrl: DownloadUrl.Replace("github.com", "evil.example")),
            () => BuildReleaseJson(downloadUrl: DownloadUrl.Replace("/Xinx1215/", "/Other/")),
            () => BuildReleaseJson(assetName: "PaiMeng_Setup_v1.7.5.10.exe"),
            () => BuildReleaseJson(assetName: "notes.zip"),
            () => BuildReleaseJson().Replace("https://github.com/Xinx1215/PaiMengLauncher/releases/tag/v1.7.6.0",
                "http://github.com/Xinx1215/PaiMengLauncher/releases/tag/v1.7.6.0")
        };

        foreach (var invalidJson in cases)
            Assert.Throws<InvalidDataException>(() => GithubReleaseUpdatePolicy.ParseLatestRelease(invalidJson()));
    }

    [Fact]
    public async Task ClientRequestsOnlyTheOfficialLatestReleaseEndpoint()
    {
        var handler = new StubHandler(request =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal(GithubReleaseUpdatePolicy.LatestReleaseApiUrl, request.RequestUri!.AbsoluteUri);
            Assert.Equal("PaiMengLauncher/1.7.6.0", request.Headers.UserAgent.ToString());
            Assert.Contains("application/vnd.github+json", request.Headers.Accept.ToString());
            Assert.Equal("2022-11-28", Assert.Single(request.Headers.GetValues("X-GitHub-Api-Version")));
            return JsonResponse(BuildReleaseJson());
        });
        using var httpClient = new HttpClient(handler);
        var client = new GithubReleaseClient(httpClient, httpClient, "PaiMengLauncher/1.7.6.0");

        var update = await client.FetchLatestReleaseAsync();

        Assert.Equal(Version, update.Version);
        Assert.Equal(1, handler.RequestCount);
    }

    [Fact]
    public async Task DownloadStreamsVerifiesSha256ReportsProgressAndReusesVerifiedFile()
    {
        var root = CreateTemporaryDirectory();
        try
        {
            var digest = Digest(Payload);
            var json = BuildReleaseJson(digest: digest);
            var update = GithubReleaseUpdatePolicy.ParseLatestRelease(json);
            var handler = new StubHandler(request =>
            {
                Assert.Equal(HttpMethod.Get, request.Method);
                Assert.Equal(update.DownloadUrl, request.RequestUri!.AbsoluteUri);
                return BinaryResponse(Payload);
            });
            using var httpClient = new HttpClient(handler);
            var client = new GithubReleaseClient(httpClient, httpClient, "PaiMengLauncher/1.7.6.0",
                maxDownloadAttempts: 3, retryDelay: TimeSpan.Zero);
            var progress = new InlineProgress();

            var path = await client.DownloadInstallerAsync(update, root, progress);

            Assert.Equal(Path.Combine(root, InstallerName), path);
            Assert.Equal(Payload, await File.ReadAllBytesAsync(path));
            Assert.Equal(1d, progress.Values[^1]);
            Assert.All(progress.Values, value => Assert.InRange(value, 0d, 1d));
            Assert.Equal(1, handler.RequestCount);
            Assert.False(File.Exists(path + ".part"));

            progress.Values.Clear();
            var cachedPath = await client.DownloadInstallerAsync(update, root, progress);

            Assert.Equal(path, cachedPath);
            Assert.Equal(1, handler.RequestCount);
            Assert.Equal(new[] { 1d }, progress.Values);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task DownloadRejectsWrongDigestWithoutLeavingInstallerOrPartial()
    {
        var root = CreateTemporaryDirectory();
        try
        {
            var update = GithubReleaseUpdatePolicy.ParseLatestRelease(BuildReleaseJson(digest: new string('0', 64)));
            var handler = new StubHandler(_ => BinaryResponse(Payload));
            using var httpClient = new HttpClient(handler);
            var client = new GithubReleaseClient(httpClient, httpClient, "PaiMengLauncher/1.7.6.0",
                maxDownloadAttempts: 3, retryDelay: TimeSpan.Zero);

            await Assert.ThrowsAsync<InvalidDataException>(() =>
                client.DownloadInstallerAsync(update, root));

            Assert.Empty(Directory.EnumerateFileSystemEntries(root));
            Assert.Equal(3, handler.RequestCount);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ApiUsesDirectFallbackWhenProxyRequestsAreRateLimited()
    {
        var primary = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.Forbidden)
        {
            Content = new StringContent("API rate limit exceeded")
        });
        var fallback = new StubHandler(_ => JsonResponse(BuildReleaseJson()));
        using var primaryClient = new HttpClient(primary);
        using var fallbackClient = new HttpClient(fallback);
        var client = new GithubReleaseClient(primaryClient, primaryClient, "PaiMengLauncher/1.7.6.0",
            fallbackApiClient: fallbackClient, fallbackDownloadClient: fallbackClient);

        var update = await client.FetchLatestReleaseAsync();

        Assert.Equal(Version, update.Version);
        Assert.Equal(1, primary.RequestCount);
        Assert.Equal(1, fallback.RequestCount);
    }

    [Fact]
    public async Task ApiUsesDirectFallbackWhenProxyTransportTimesOut()
    {
        var primary = new StubHandler(_ => throw new TaskCanceledException("simulated proxy timeout"));
        var fallback = new StubHandler(_ => JsonResponse(BuildReleaseJson()));
        using var primaryClient = new HttpClient(primary);
        using var fallbackClient = new HttpClient(fallback);
        var client = new GithubReleaseClient(primaryClient, primaryClient, "PaiMengLauncher/1.7.6.0",
            fallbackApiClient: fallbackClient, fallbackDownloadClient: fallbackClient);

        var update = await client.FetchLatestReleaseAsync();

        Assert.Equal(Version, update.Version);
        Assert.Equal(1, primary.RequestCount);
        Assert.Equal(1, fallback.RequestCount);
    }

    [Fact]
    public void InstallerHandoffPreservesCustomInstallDirectoryAndRequestsRelaunch()
    {
        string arguments = Helpers.UpdateInstallerLaunch.BuildArguments(@"E:\派蒙 启动器\PaiMengLauncher\");

        Assert.Contains("/DIR=\"E:\\派蒙 启动器\\PaiMengLauncher\"", arguments);
        Assert.Contains("/SILENT", arguments);
        Assert.Contains("/RELAUNCH=1", arguments);
        Assert.Contains("/FORCECLOSEAPPLICATIONS", arguments);
        Assert.DoesNotContain("PaiMengLauncher\\\"", arguments);
    }

    [Fact]
    public void InstallerHandoffRejectsRelativeOrEmptyDirectory()
    {
        Assert.Throws<ArgumentException>(() => Helpers.UpdateInstallerLaunch.BuildArguments("   "));
        Assert.Throws<ArgumentException>(() => Helpers.UpdateInstallerLaunch.BuildArguments(@"relative\path"));
    }

    [Fact]
    public async Task DownloadFallsBackToDirectTransportAfterProxyForbidden()
    {
        var root = CreateTemporaryDirectory();
        try
        {
            var update = GithubReleaseUpdatePolicy.ParseLatestRelease(BuildReleaseJson());
            var primary = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.Forbidden));
            var fallback = new StubHandler(_ => BinaryResponse(Payload));
            using var primaryClient = new HttpClient(primary);
            using var fallbackClient = new HttpClient(fallback);
            var client = new GithubReleaseClient(primaryClient, primaryClient, "PaiMengLauncher/1.7.6.0",
                fallbackApiClient: fallbackClient, fallbackDownloadClient: fallbackClient, retryDelay: TimeSpan.Zero);

            var path = await client.DownloadInstallerAsync(update, root);

            Assert.Equal(Payload, await File.ReadAllBytesAsync(path));
            Assert.Equal(1, primary.RequestCount);
            Assert.Equal(1, fallback.RequestCount);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ParallelDownloadFetchesVerifiedRangesThroughMirror()
    {
        var root = CreateTemporaryDirectory();
        try
        {
            byte[] payload = new byte[5 * 1024 * 1024 + 123];
            RandomNumberGenerator.Fill(payload);
            var update = GithubReleaseUpdatePolicy.ParseLatestRelease(
                BuildReleaseJson(digest: Digest(payload), payloadSize: payload.Length));
            var ranges = new ConcurrentBag<(long From, long To)>();
            var mirror = new StubHandler(request =>
            {
                Assert.StartsWith("https://mirror.test/https://github.com/", request.RequestUri!.AbsoluteUri);
                Assert.NotNull(request.Headers.Range);
                var range = Assert.Single(request.Headers.Range!.Ranges);
                long from = range.From!.Value;
                long to = range.To!.Value;
                ranges.Add((from, to));
                return RangeResponse(payload, from, to);
            });
            var official = new StubHandler(_ => throw new InvalidOperationException("Official transport must not be used."));
            using var officialClient = new HttpClient(official);
            using var mirrorClient = new HttpClient(mirror);
            var client = new GithubReleaseClient(officialClient, officialClient, "PaiMengLauncher/1.7.6.0",
                fallbackDownloadClient: mirrorClient, retryDelay: TimeSpan.Zero,
                downloadMirrors: ["https://mirror.test/"]);
            var progress = new InlineProgress();

            var downloaded = await client.DownloadInstallerAsync(update, root, progress);

            Assert.Equal(Path.Combine(root, InstallerName), downloaded);
            Assert.Equal(payload, await File.ReadAllBytesAsync(downloaded));
            Assert.Equal(0, official.RequestCount);
            Assert.Equal(6, mirror.RequestCount);
            Assert.Equal(1d, progress.Values[^1]);
            Assert.Equal(6, ranges.Count);
            for (int i = 0; i < 5; i++)
                Assert.Contains(((long)i * 1024 * 1024, (long)(i + 1) * 1024 * 1024 - 1), ranges);
            Assert.Contains((5L * 1024 * 1024, payload.Length - 1L), ranges);
            Assert.False(File.Exists(downloaded + ".part"));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ParallelDownloadUsesAnotherMirrorAfterAChunkFailure()
    {
        var root = CreateTemporaryDirectory();
        try
        {
            byte[] payload = new byte[2 * 1024 * 1024 + 17];
            RandomNumberGenerator.Fill(payload);
            var update = GithubReleaseUpdatePolicy.ParseLatestRelease(
                BuildReleaseJson(digest: Digest(payload), payloadSize: payload.Length));
            var mirror = new StubHandler(request =>
            {
                if (request.RequestUri!.Host == "broken.test")
                    return new HttpResponseMessage(HttpStatusCode.BadGateway);
                var range = Assert.Single(request.Headers.Range!.Ranges);
                return RangeResponse(payload, range.From!.Value, range.To!.Value);
            });
            var official = new StubHandler(_ => throw new InvalidOperationException("Official transport must not be used."));
            using var officialClient = new HttpClient(official);
            using var mirrorClient = new HttpClient(mirror);
            var client = new GithubReleaseClient(officialClient, officialClient, "PaiMengLauncher/1.7.6.0",
                fallbackDownloadClient: mirrorClient, retryDelay: TimeSpan.Zero,
                downloadMirrors: ["https://broken.test/", "https://working.test/"]);

            var downloaded = await client.DownloadInstallerAsync(update, root);

            Assert.Equal(payload, await File.ReadAllBytesAsync(downloaded));
            Assert.Equal(6, mirror.RequestCount);
            Assert.Equal(0, official.RequestCount);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ParallelDownloadRejectsCorruptMirrorAndFallsBackToOfficial()
    {
        var root = CreateTemporaryDirectory();
        try
        {
            byte[] payload = new byte[2 * 1024 * 1024 + 31];
            RandomNumberGenerator.Fill(payload);
            var update = GithubReleaseUpdatePolicy.ParseLatestRelease(
                BuildReleaseJson(digest: Digest(payload), payloadSize: payload.Length));
            var mirror = new StubHandler(request =>
            {
                var range = Assert.Single(request.Headers.Range!.Ranges);
                long from = range.From!.Value;
                long to = range.To!.Value;
                byte[] corrupt = new byte[to - from + 1];
                var response = new HttpResponseMessage(HttpStatusCode.PartialContent)
                {
                    Content = new ByteArrayContent(corrupt)
                };
                response.Content.Headers.ContentRange =
                    new ContentRangeHeaderValue(from, to, payload.Length);
                return response;
            });
            var official = new StubHandler(_ => BinaryResponse(payload));
            using var officialClient = new HttpClient(official);
            using var mirrorClient = new HttpClient(mirror);
            var client = new GithubReleaseClient(officialClient, officialClient, "PaiMengLauncher/1.7.6.0",
                fallbackDownloadClient: mirrorClient, retryDelay: TimeSpan.Zero,
                downloadMirrors: ["https://mirror.test/"]);

            var downloaded = await client.DownloadInstallerAsync(update, root);

            Assert.Equal(payload, await File.ReadAllBytesAsync(downloaded));
            Assert.Equal(3, mirror.RequestCount);
            Assert.Equal(1, official.RequestCount);
            Assert.False(File.Exists(downloaded + ".part"));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task DownloadResumesFromVerifiedRangeAndChecksWholeFileDigest()
    {
        var root = CreateTemporaryDirectory();
        try
        {
            var update = GithubReleaseUpdatePolicy.ParseLatestRelease(BuildReleaseJson());
            var partial = Payload[..9];
            var remainder = Payload[9..];
            var path = Path.Combine(root, InstallerName);
            await File.WriteAllBytesAsync(path + ".part", partial);
            string? requestedRange = null;
            var handler = new StubHandler(request =>
            {
                requestedRange = request.Headers.Range?.ToString();
                var response = new HttpResponseMessage(HttpStatusCode.PartialContent)
                {
                    Content = new ByteArrayContent(remainder)
                };
                response.Content.Headers.ContentRange =
                    new System.Net.Http.Headers.ContentRangeHeaderValue(partial.Length,
                        Payload.Length - 1, Payload.Length);
                return response;
            });
            using var httpClient = new HttpClient(handler);
            var client = new GithubReleaseClient(httpClient, httpClient, "PaiMengLauncher/1.7.6.0",
                retryDelay: TimeSpan.Zero);

            var downloaded = await client.DownloadInstallerAsync(update, root);

            Assert.Equal($"bytes={partial.Length}-", requestedRange);
            Assert.Equal(Payload, await File.ReadAllBytesAsync(downloaded));
            Assert.False(File.Exists(downloaded + ".part"));
            Assert.Equal(1, handler.RequestCount);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task RunnerChecksImmediatelyThenRepeatsAtIntervalUntilCancelled()
    {
        var calls = 0;
        var timestamps = new ConcurrentQueue<long>();
        var stopwatch = Stopwatch.StartNew();
        using var cts = new CancellationTokenSource();
        var runner = new PeriodicUpdateCheckRunner(_ =>
        {
            timestamps.Enqueue(stopwatch.ElapsedMilliseconds);
            if (Interlocked.Increment(ref calls) == 3)
                cts.Cancel();
            return Task.CompletedTask;
        }, TimeSpan.FromMilliseconds(120));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => runner.RunAsync(cts.Token));

        var measured = timestamps.ToArray();
        Assert.Equal(3, measured.Length);
        Assert.True(measured[0] < 100);
        Assert.True(measured[1] - measured[0] >= 80);
        Assert.True(measured[2] - measured[1] >= 80);
    }

    private static string BuildReleaseJson(bool draft = false, bool prerelease = false, string? digest = null,
        string? downloadUrl = null, string? assetName = null, IEnumerable<Dictionary<string, object?>>? extraAssets = null,
        bool omitDigest = false, long? payloadSize = null)
    {
        assetName ??= InstallerName;
        digest ??= Digest(Payload);
        if (!digest.StartsWith("sha256:", StringComparison.Ordinal))
            digest = "sha256:" + digest;
        var asset = new Dictionary<string, object?>
        {
            ["name"] = assetName,
            ["size"] = payloadSize ?? (long)Payload.Length,
            ["digest"] = digest,
            ["browser_download_url"] = downloadUrl ?? DownloadUrl
        };
        if (omitDigest)
            asset.Remove("digest");
        var assets = new List<Dictionary<string, object?>> { asset };
        if (extraAssets != null)
            assets.AddRange(extraAssets);

        return JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["tag_name"] = "v" + Version,
            ["name"] = "PaiMeng Launcher 1.7.6.0",
            ["body"] = "## 更新内容\n- 修复若干问题",
            ["html_url"] = "https://github.com/Xinx1215/PaiMengLauncher/releases/tag/v1.7.6.0",
            ["published_at"] = "2026-12-29T00:00:00Z",
            ["draft"] = draft,
            ["prerelease"] = prerelease,
            ["assets"] = assets
        });
    }

    private static string Digest(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private static HttpResponseMessage JsonResponse(string json) =>
        new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static HttpResponseMessage BinaryResponse(byte[] payload) => new(HttpStatusCode.OK)
    {
        Content = new ByteArrayContent(payload)
    };

    private static HttpResponseMessage RangeResponse(byte[] source, long from, long to)
    {
        var response = new HttpResponseMessage(HttpStatusCode.PartialContent)
        {
            Content = new ByteArrayContent(source, (int)from, (int)(to - from + 1))
        };
        response.Content.Headers.ContentRange = new ContentRangeHeaderValue(from, to, source.Length);
        return response;
    }

    private static string CreateTemporaryDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), "paimeng-update-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }

    private sealed class InlineProgress : IProgress<double>
    {
        public List<double> Values { get; } = [];
        public void Report(double value) => Values.Add(value);
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        private int _requestCount;
        public int RequestCount => _requestCount;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Interlocked.Increment(ref _requestCount);
            return Task.FromResult(responder(request));
        }
    }
}
