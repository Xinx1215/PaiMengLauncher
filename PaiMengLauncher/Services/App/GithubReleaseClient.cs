/*
Copyright (c) PaiMengLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using System.Buffers;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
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
    private static readonly TimeSpan DefaultRetryDelay = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan DefaultIdleTimeout = TimeSpan.FromSeconds(45);

    private readonly HttpClient[] _apiClients;
    private readonly HttpClient[] _downloadClients;
    private readonly Uri _latestReleaseUri;
    private readonly string _userAgent;
    private readonly int _maxDownloadAttempts;
    private readonly TimeSpan _retryDelay;
    private readonly TimeSpan _idleTimeout;

    public GithubReleaseClient(HttpClient apiClient, HttpClient downloadClient, string userAgent,
        Uri? latestReleaseUri = null, HttpClient? fallbackApiClient = null,
        HttpClient? fallbackDownloadClient = null, int maxDownloadAttempts = DefaultDownloadAttempts,
        TimeSpan? retryDelay = null, TimeSpan? idleTimeout = null)
    {
        ArgumentNullException.ThrowIfNull(apiClient);
        ArgumentNullException.ThrowIfNull(downloadClient);
        if (maxDownloadAttempts is < 1 or > 8)
            throw new ArgumentOutOfRangeException(nameof(maxDownloadAttempts));

        _userAgent = string.IsNullOrWhiteSpace(userAgent) ? "PaiMengLauncher" : userAgent.Trim();
        _latestReleaseUri = latestReleaseUri ?? new Uri(GithubReleaseUpdatePolicy.LatestReleaseApiUrl);
        _apiClients = BuildTransports(apiClient, fallbackApiClient);
        _downloadClients = BuildTransports(downloadClient, fallbackDownloadClient);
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

    private static HttpClient[] BuildTransports(HttpClient primary, HttpClient? fallback) =>
        fallback is null || ReferenceEquals(primary, fallback) ? [primary] : [primary, fallback];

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
