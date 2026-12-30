/*
Copyright (c) PaiMengLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using System.Buffers;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;
using PaiMengLauncher.Models.App;

namespace PaiMengLauncher.Services;

/// <summary>
/// Network client for the public GitHub Releases API and asset download.
/// It does not discover update sources from any other service. A direct
/// transport may be supplied as a fallback for proxies that rate-limit or
/// interrupt GitHub requests; the release URL and SHA-256 remain authoritative.
/// </summary>
public sealed class GithubReleaseClient
{
    private const int BufferSize = 128 * 1024;
    private const int DefaultDownloadAttempts = 4;
    private const int ParallelChunkSize = 1024 * 1024;
    private const int ParallelConnections = 8;
    private const long ParallelThresholdBytes = 1024 * 1024;
    private static readonly TimeSpan DefaultRetryDelay = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan DefaultIdleTimeout = TimeSpan.FromSeconds(45);
    private static readonly TimeSpan ParallelIdleTimeout = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan ParallelAttemptTimeout = TimeSpan.FromSeconds(8);
    // Mirrors only transport the already validated official release URL. Every
    // segment is checked for the exact requested range and the complete file is
    // verified against the SHA-256 digest published by GitHub before use.
    private static readonly string[] DefaultDownloadMirrors =
    [
        "https://cdn.gh-proxy.org/",
        "https://cdn.gh-proxy.com/",
        "https://v6.gh-proxy.org/",
        "https://gh-proxy.org/",
        "https://fastgit.cc/"
    ];

    private readonly HttpClient[] _apiClients;
    private readonly HttpClient[] _downloadClients;
    private readonly string[] _downloadMirrors;
    private readonly Uri _latestReleaseUri;
    private readonly string _userAgent;
    private readonly int _maxDownloadAttempts;
    private readonly TimeSpan _retryDelay;
    private readonly TimeSpan _idleTimeout;
    private readonly Action<string>? _diagnostic;

    public GithubReleaseClient(HttpClient apiClient, HttpClient downloadClient, string userAgent,
        Uri? latestReleaseUri = null, HttpClient? fallbackApiClient = null,
        HttpClient? fallbackDownloadClient = null, int maxDownloadAttempts = DefaultDownloadAttempts,
        TimeSpan? retryDelay = null, TimeSpan? idleTimeout = null,
        IEnumerable<string>? downloadMirrors = null, Action<string>? diagnostic = null)
    {
        ArgumentNullException.ThrowIfNull(apiClient);
        ArgumentNullException.ThrowIfNull(downloadClient);
        if (maxDownloadAttempts is < 1 or > 8)
            throw new ArgumentOutOfRangeException(nameof(maxDownloadAttempts));

        _userAgent = string.IsNullOrWhiteSpace(userAgent) ? "PaiMengLauncher" : userAgent.Trim();
        _latestReleaseUri = latestReleaseUri ?? new Uri(GithubReleaseUpdatePolicy.LatestReleaseApiUrl);
        _apiClients = BuildTransports(apiClient, fallbackApiClient);
        _downloadClients = BuildTransports(downloadClient, fallbackDownloadClient);
        _downloadMirrors = BuildMirrorOrigins(downloadMirrors);
        _diagnostic = diagnostic;
        _maxDownloadAttempts = maxDownloadAttempts;
        _retryDelay = retryDelay ?? DefaultRetryDelay;
        _idleTimeout = idleTimeout ?? DefaultIdleTimeout;
        if (_retryDelay < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(retryDelay));
        if (_idleTimeout <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(idleTimeout));
    }

    public async Task<GithubReleaseUpdate> FetchLatestReleaseAsync(CancellationToken cancellationToken = default)
    {
        Exception? lastError = null;
        foreach (HttpClient apiClient in _apiClients)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                using var idle = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                idle.CancelAfter(_idleTimeout);
                using var request = new HttpRequestMessage(HttpMethod.Get, _latestReleaseUri);
                request.Headers.TryAddWithoutValidation("User-Agent", _userAgent);
                request.Headers.Accept.ParseAdd("application/vnd.github+json");
                request.Headers.TryAddWithoutValidation("X-GitHub-Api-Version", "2022-11-28");

                using var response = await apiClient
                    .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, idle.Token).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    throw new HttpRequestException(
                        $"GitHub release API returned HTTP {(int)response.StatusCode}.", null,
                        response.StatusCode);
                }

                var json = await response.Content.ReadAsStringAsync(idle.Token).ConfigureAwait(false);
                return GithubReleaseUpdatePolicy.ParseLatestRelease(json);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException)
            {
                // A stalled proxy must be retryable through the direct transport
                // instead of aborting the whole update check.
                lastError = new TimeoutException("GitHub release API transport timed out.");
            }
            catch (Exception ex) when (IsRetryable(ex))
            {
                lastError = ex;
            }
        }

        throw lastError ?? new InvalidOperationException("No GitHub release API transport is available.");
    }

    public async Task<string> DownloadInstallerAsync(GithubReleaseUpdate update, string destinationDirectory,
        IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        GithubReleaseUpdatePolicy.ValidateUpdate(update);
        if (string.IsNullOrWhiteSpace(destinationDirectory))
            throw new ArgumentException("A destination directory is required.", nameof(destinationDirectory));

        var directory = Path.GetFullPath(destinationDirectory);
        Directory.CreateDirectory(directory);
        var destination = Path.Combine(directory, update.InstallerName);
        if (File.Exists(destination))
        {
            if (await HasExpectedHashAsync(destination, update, cancellationToken).ConfigureAwait(false))
            {
                progress?.Report(1d);
                return destination;
            }

            File.Delete(destination);
        }

        var temporary = destination + ".part";
        if (ShouldUseParallelDownload(update))
        {
            try
            {
                return await DownloadInstallerParallelAsync(update, destination, temporary, progress,
                    cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                DeleteTemporary(temporary);
                throw;
            }
            catch (Exception ex)
            {
                // Keep the official resumable downloader as a compatibility net.
                // A cancelled fan-out is also retried sequentially; an external
                // cancellation was handled above.
                if (ex is not (OperationCanceledException or HttpRequestException or IOException
                    or TimeoutException or InvalidDataException))
                    throw;
                DeleteTemporary(temporary);
            }
        }

        for (var attempt = 0; attempt < _maxDownloadAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var discardPartial = false;
            try
            {
                long offset = File.Exists(temporary) ? new FileInfo(temporary).Length : 0;
                if (offset > update.InstallerSize)
                {
                    DeleteTemporary(temporary);
                    offset = 0;
                }

                if (offset == update.InstallerSize)
                {
                    if (await HasExpectedHashAsync(temporary, update, cancellationToken).ConfigureAwait(false))
                    {
                        File.Move(temporary, destination, overwrite: true);
                        progress?.Report(1d);
                        return destination;
                    }

                    DeleteTemporary(temporary);
                    offset = 0;
                }

                HttpClient transport = _downloadClients[attempt % _downloadClients.Length];
                using var request = new HttpRequestMessage(HttpMethod.Get, update.DownloadUrl);
                request.Headers.TryAddWithoutValidation("User-Agent", _userAgent);
                if (offset > 0)
                    request.Headers.Range = new RangeHeaderValue(offset, null);

                using var idle = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                idle.CancelAfter(_idleTimeout);
                try
                {
                    using HttpResponseMessage response = await transport.SendAsync(
                        request, HttpCompletionOption.ResponseHeadersRead, idle.Token).ConfigureAwait(false);
                    if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable && offset > 0)
                    {
                        discardPartial = true;
                        throw new InvalidDataException("The server rejected the saved download range.");
                    }

                    if (!response.IsSuccessStatusCode)
                    {
                        throw new HttpRequestException(
                            $"GitHub installer download returned HTTP {(int)response.StatusCode}.", null,
                            response.StatusCode);
                    }

                    var isPartialResponse = response.StatusCode == HttpStatusCode.PartialContent;
                    if (offset > 0)
                    {
                        if (isPartialResponse)
                        {
                            ContentRangeHeaderValue? range = response.Content.Headers.ContentRange;
                            if (range?.From != offset || range.Length != update.InstallerSize)
                            {
                                discardPartial = true;
                                throw new InvalidDataException(
                                    "The server returned a different installer range.");
                            }
                        }
                        else if (response.StatusCode == HttpStatusCode.OK)
                        {
                            // A mirror ignored Range. Restart at byte zero instead of appending a full body.
                            offset = 0;
                        }
                        else
                        {
                            discardPartial = true;
                            throw new InvalidDataException("The installer server returned an unsupported status.");
                        }
                    }
                    else if (response.StatusCode != HttpStatusCode.OK)
                    {
                        discardPartial = true;
                        throw new InvalidDataException("The installer server returned an unsupported status.");
                    }

                    long? advertised = response.Content.Headers.ContentLength;
                    long expectedBodyLength = update.InstallerSize - offset;
                    if (advertised is long length && length != expectedBodyLength)
                    {
                        discardPartial = true;
                        throw new InvalidDataException(
                            "Downloaded installer length does not match the GitHub release asset.");
                    }

                    byte[] buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
                    try
                    {
                        idle.CancelAfter(_idleTimeout);
                        await using Stream input = await response.Content.ReadAsStreamAsync(idle.Token)
                            .ConfigureAwait(false);
                        await using (var output = new FileStream(temporary,
                            offset > 0 ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.None,
                            BufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan))
                        {
                            long total = offset;
                            var lastPercent = update.InstallerSize == 0 ? 100 : (int)Math.Min(100,
                                total * 100 / update.InstallerSize);
                            while (true)
                            {
                                idle.CancelAfter(_idleTimeout);
                                int read = await input.ReadAsync(buffer.AsMemory(0, buffer.Length), idle.Token)
                                    .ConfigureAwait(false);
                                if (read == 0)
                                    break;
                                if (total + read > update.InstallerSize ||
                                    total + read > GithubReleaseUpdatePolicy.MaxInstallerBytes)
                                {
                                    discardPartial = true;
                                    throw new InvalidDataException(
                                        "Downloaded installer is larger than the GitHub release asset.");
                                }

                                idle.CancelAfter(_idleTimeout);
                                await output.WriteAsync(buffer.AsMemory(0, read), idle.Token).ConfigureAwait(false);
                                total += read;
                                var percent = (int)Math.Min(100, total * 100 / update.InstallerSize);
                                if (percent != lastPercent)
                                {
                                    lastPercent = percent;
                                    progress?.Report(percent / 100d);
                                }
                            }

                            idle.CancelAfter(_idleTimeout);
                            await output.FlushAsync(idle.Token).ConfigureAwait(false);
                        }

                        if (new FileInfo(temporary).Length < update.InstallerSize)
                            throw new IOException("The installer connection ended before the download completed.");
                    }
                    finally
                    {
                        ArrayPool<byte>.Shared.Return(buffer);
                    }
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    throw new TimeoutException("The installer download stalled for too long.");
                }

                if (!await HasExpectedHashAsync(temporary, update, cancellationToken).ConfigureAwait(false))
                {
                    discardPartial = true;
                    throw new InvalidDataException("Downloaded installer failed SHA-256 verification.");
                }

                File.Move(temporary, destination, overwrite: true);
                progress?.Report(1d);
                return destination;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // A user cancellation keeps the verified-range partial for the next click.
                throw;
            }
            catch (Exception ex) when (IsRetryable(ex))
            {
                if (discardPartial)
                    DeleteTemporary(temporary);
                if (attempt + 1 >= _maxDownloadAttempts)
                    throw;
                if (_retryDelay > TimeSpan.Zero)
                    await Task.Delay(_retryDelay, cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                if (discardPartial)
                    DeleteTemporary(temporary);
                throw;
            }
        }

        throw new InvalidOperationException("Installer download exhausted all retry attempts.");
    }

    private bool ShouldUseParallelDownload(GithubReleaseUpdate update) =>
        _downloadMirrors.Length > 0 && update.InstallerSize >= ParallelThresholdBytes;

    private async Task<string> DownloadInstallerParallelAsync(GithubReleaseUpdate update, string destination,
        string temporary, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        long totalSize = update.InstallerSize;
        int chunkCount = (int)((totalSize + ParallelChunkSize - 1) / ParallelChunkSize);
        int workerCount = Math.Min(ParallelConnections, chunkCount);
        HttpClient transport = _downloadClients[^1];
        long completedBytes = 0;
        int lastPercent = 0;
        object progressGate = new();

        void ReportCompleted(long bytes)
        {
            int percent = totalSize == 0 ? 100 : (int)Math.Min(100, bytes * 100 / totalSize);
            lock (progressGate)
            {
                if (percent <= lastPercent)
                    return;
                lastPercent = percent;
                progress?.Report(percent / 100d);
            }
        }

        await using var output = new FileStream(temporary, FileMode.Create, FileAccess.ReadWrite,
            FileShare.None, BufferSize, FileOptions.Asynchronous | FileOptions.RandomAccess);
        output.SetLength(totalSize);
        SafeFileHandle handle = output.SafeFileHandle;
        int nextChunk = -1;
        progress?.Report(0d);

        async Task RunWorkerAsync()
        {
            while (true)
            {
                int chunkIndex = Interlocked.Increment(ref nextChunk);
                if (chunkIndex >= chunkCount)
                    return;

                long start = (long)chunkIndex * ParallelChunkSize;
                int length = (int)Math.Min(ParallelChunkSize, totalSize - start);
                Exception? lastError = null;
                int mirrorIndex = 0;
                int primaryRetriesRemaining = 1;
                int attemptsRemaining = _downloadMirrors.Length + 1;
                while (attemptsRemaining-- > 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    string origin = _downloadMirrors[mirrorIndex];
                    Uri uri = new(origin + update.DownloadUrl, UriKind.Absolute);
                    long chunkBytes = 0;
                    var attemptWatch = Stopwatch.StartNew();
                    try
                    {
                        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
                        request.Headers.TryAddWithoutValidation("User-Agent", _userAgent);
                        request.Headers.Range = new RangeHeaderValue(start, start + length - 1);
                        using var attemptTimeout =
                            CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                        attemptTimeout.CancelAfter(ParallelAttemptTimeout);
                        using var idle = CancellationTokenSource.CreateLinkedTokenSource(attemptTimeout.Token);
                        idle.CancelAfter(_idleTimeout < ParallelIdleTimeout ? _idleTimeout : ParallelIdleTimeout);
                        using HttpResponseMessage response = await transport.SendAsync(request,
                            HttpCompletionOption.ResponseHeadersRead, idle.Token).ConfigureAwait(false);

                        if (response.StatusCode != HttpStatusCode.PartialContent)
                        {
                            throw new HttpRequestException(
                                $"Download mirror returned HTTP {(int)response.StatusCode} instead of a byte range.",
                                null, response.StatusCode);
                        }

                        ContentRangeHeaderValue? contentRange = response.Content.Headers.ContentRange;
                        if (contentRange?.From != start || contentRange.To != start + length - 1 ||
                            contentRange.Length != totalSize ||
                            response.Content.Headers.ContentLength is long advertised && advertised != length)
                        {
                            throw new InvalidDataException("Download mirror returned a different byte range.");
                        }

                        byte[] buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
                        try
                        {
                            await using Stream input = await response.Content.ReadAsStreamAsync(idle.Token)
                                .ConfigureAwait(false);
                            while (chunkBytes < length)
                            {
                                idle.CancelAfter(_idleTimeout < ParallelIdleTimeout ? _idleTimeout : ParallelIdleTimeout);
                                int read = await input.ReadAsync(buffer.AsMemory(0,
                                    (int)Math.Min(buffer.Length, length - chunkBytes)), idle.Token)
                                    .ConfigureAwait(false);
                                if (read == 0)
                                    break;
                                await RandomAccess.WriteAsync(handle, buffer.AsMemory(0, read),
                                    start + chunkBytes, idle.Token).ConfigureAwait(false);
                                chunkBytes += read;
                                long completed = Interlocked.Add(ref completedBytes, read);
                                ReportCompleted(completed);
                            }
                        }
                        finally
                        {
                            ArrayPool<byte>.Shared.Return(buffer);
                        }

                        if (chunkBytes != length)
                            throw new IOException("The update mirror closed a byte range before it completed.");
                        _diagnostic?.Invoke(
                            $"chunk {chunkIndex + 1}/{chunkCount} {origin} ok {chunkBytes}B in {attemptWatch.ElapsedMilliseconds}ms");
                        lastError = null;
                        break;
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        _diagnostic?.Invoke(
                            $"chunk {chunkIndex + 1}/{chunkCount} {origin} fail after {attemptWatch.ElapsedMilliseconds}ms at {chunkBytes}B: {ex.GetType().Name} {ex.Message}");
                        if (chunkBytes > 0)
                            Interlocked.Add(ref completedBytes, -chunkBytes);
                        if (ex is not (OperationCanceledException or HttpRequestException or IOException
                            or TimeoutException or InvalidDataException))
                            throw;
                        lastError = ex is OperationCanceledException
                            ? new TimeoutException("A download mirror stalled.")
                            : ex;
                        if (mirrorIndex == 0 && primaryRetriesRemaining > 0 &&
                            ex is OperationCanceledException or TimeoutException or IOException)
                        {
                            primaryRetriesRemaining--;
                            continue;
                        }
                        mirrorIndex++;
                        if (mirrorIndex >= _downloadMirrors.Length)
                            break;
                    }
                }

                if (lastError != null)
                    throw new IOException($"Update segment {chunkIndex + 1}/{chunkCount} failed on every mirror.",
                        lastError);
            }
        }

        await Task.WhenAll(Enumerable.Range(0, workerCount).Select(_ => Task.Run(RunWorkerAsync)))
            .ConfigureAwait(false);
        await output.FlushAsync(cancellationToken).ConfigureAwait(false);
        output.SetLength(totalSize);
        await output.DisposeAsync().ConfigureAwait(false);

        if (!await HasExpectedHashAsync(temporary, update, cancellationToken).ConfigureAwait(false))
        {
            DeleteTemporary(temporary);
            throw new InvalidDataException("Downloaded installer failed SHA-256 verification.");
        }

        File.Move(temporary, destination, overwrite: true);
        progress?.Report(1d);
        return destination;
    }

    private static HttpClient[] BuildTransports(HttpClient primary, HttpClient? fallback) =>
        fallback is null || ReferenceEquals(primary, fallback) ? [primary] : [primary, fallback];

    private static string[] BuildMirrorOrigins(IEnumerable<string>? mirrors)
    {
        IEnumerable<string> source = mirrors ?? DefaultDownloadMirrors;
        return source.Where(value => Uri.TryCreate(value, UriKind.Absolute, out Uri? uri) &&
                                     uri.Scheme == Uri.UriSchemeHttps)
            .Select(value => value.TrimEnd('/') + "/")
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static bool IsRetryable(Exception exception) =>
        exception is HttpRequestException or IOException or TimeoutException or InvalidDataException
            or System.Text.Json.JsonException;

    private static void DeleteTemporary(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
        }
    }

    private static async Task<bool> HasExpectedHashAsync(string path, GithubReleaseUpdate update,
        CancellationToken cancellationToken)
    {
        try
        {
            var file = new FileInfo(path);
            if (file.Length != update.InstallerSize)
                return false;

            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
                BufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan);
            using var sha256 = SHA256.Create();
            var actual = await sha256.ComputeHashAsync(stream, cancellationToken).ConfigureAwait(false);
            var expected = Convert.FromHexString(update.Sha256);
            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
