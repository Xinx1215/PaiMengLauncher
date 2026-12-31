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
    private static readonly TimeSpan ParallelIdleTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan ParallelConnectTimeout = TimeSpan.FromSeconds(6);
    private static readonly TimeSpan ParallelAttemptTimeout = TimeSpan.FromSeconds(45);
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
        List<DownloadSource> sources = BuildDownloadSources(update);
        long completedBytes = 0;
        int lastPercent = 0;
        object progressGate = new();

        void ReportCompleted(long bytes)
        {
            // Keep one percent back until the complete file has passed SHA-256.
            int percent = totalSize == 0 ? 99 : (int)Math.Min(99, bytes * 100 / totalSize);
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
        using var downloadCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        object failureGate = new();
        Exception? firstFailure = null;

        async Task RunWorkerAsync()
        {
            try
            {
                while (true)
                {
                    int chunkIndex = Interlocked.Increment(ref nextChunk);
                    if (chunkIndex >= chunkCount)
                        return;

                    long start = (long)chunkIndex * ParallelChunkSize;
                    int length = (int)Math.Min(ParallelChunkSize, totalSize - start);
                    Exception? lastError = null;
                    bool succeeded = false;
                    foreach (DownloadSource source in OrderSources(sources))
                    {
                        downloadCts.Token.ThrowIfCancellationRequested();
                        foreach (HttpClient transport in source.Transports)
                        {
                            long chunkBytes = 0;
                            var attemptWatch = Stopwatch.StartNew();
                            try
                            {
                                await DownloadRangeAsync(transport, source.Uri, start, length, totalSize, handle,
                                    read =>
                                    {
                                        chunkBytes += read;
                                        long completed = Interlocked.Add(ref completedBytes, read);
                                        ReportCompleted(completed);
                                    }, downloadCts.Token).ConfigureAwait(false);
                                source.Health.RecordSuccess(attemptWatch.ElapsedMilliseconds, length);
                                _diagnostic?.Invoke(
                                    $"chunk {chunkIndex + 1}/{chunkCount} {source.Id} ok {length}B in {attemptWatch.ElapsedMilliseconds}ms");
                                lastError = null;
                                succeeded = true;
                                break;
                            }
                            catch (OperationCanceledException) when (downloadCts.Token.IsCancellationRequested)
                            {
                                if (chunkBytes > 0)
                                    Interlocked.Add(ref completedBytes, -chunkBytes);
                                throw;
                            }
                            catch (Exception ex) when (ex is OperationCanceledException or HttpRequestException
                                or IOException or TimeoutException or InvalidDataException)
                            {
                                if (chunkBytes > 0)
                                    Interlocked.Add(ref completedBytes, -chunkBytes);
                                source.Health.RecordFailure(
                                    ex is SourceThrottledException throttled ? throttled.RetryAfter : null);
                                _diagnostic?.Invoke(
                                    $"chunk {chunkIndex + 1}/{chunkCount} {source.Id} fail after {attemptWatch.ElapsedMilliseconds}ms at {chunkBytes}B: {ex.GetType().Name} {ex.Message}");
                                lastError = ex is OperationCanceledException
                                    ? new TimeoutException("A download source stalled.")
                                    : ex;
                                // An HTTP error or a protocol violation is a property of this
                                // origin. A transport error may be specific to the proxy or to
                                // the direct connection, so try the other transport first.
                                if (ex is HttpRequestException { StatusCode: not null } or InvalidDataException)
                                    break;
                            }
                        }

                        if (succeeded)
                            break;
                    }

                    if (!succeeded)
                        throw new IOException(
                            $"Update segment {chunkIndex + 1}/{chunkCount} failed on every available source.",
                            lastError);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is OperationCanceledException or HttpRequestException
                or IOException or TimeoutException or InvalidDataException)
            {
                lock (failureGate)
                    firstFailure ??= ex;
                // A failed worker must not leave the other seven connections waiting
                // on slow mirrors. Abort them now and let the official resumable
                // downloader (or the next update attempt) take over immediately.
                downloadCts.Cancel();
                throw;
            }
        }

        try
        {
            await Task.WhenAll(Enumerable.Range(0, workerCount).Select(_ => Task.Run(RunWorkerAsync)))
                .ConfigureAwait(false);
        }
        catch when (!cancellationToken.IsCancellationRequested)
        {
            Exception failure;
            lock (failureGate)
                failure = firstFailure ?? new IOException("Parallel update download failed.");
            if (failure is IOException ioFailure)
                throw ioFailure;
            throw new IOException("Parallel update download failed.", failure);
        }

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

    private List<DownloadSource> BuildDownloadSources(GithubReleaseUpdate update)
    {
        HttpClient[] mirrorTransports = _downloadClients.Length == 1
            ? [_downloadClients[0]]
            : [_downloadClients[^1], _downloadClients[0]];
        HttpClient[] officialTransports = _downloadClients.Length == 1
            ? [_downloadClients[0]]
            : [_downloadClients[0], _downloadClients[^1]];

        var sources = new List<DownloadSource>();
        int order = 0;
        bool officialAdded = false;
        for (int i = 0; i < _downloadMirrors.Length; i++)
        {
            string origin = _downloadMirrors[i];
            sources.Add(new DownloadSource(origin, new Uri(origin + update.DownloadUrl, UriKind.Absolute),
                mirrorTransports, order++, isOfficial: false));
        }

        // GitHub's signed release asset is an authoritative last-resort range
        // source. Real measurements on proxied connections showed that it can
        // answer a 1 MiB range in 20+ seconds, so it must never sit between
        // healthy public mirror origins during the normal fast path.
        sources.Add(new DownloadSource("official", new Uri(update.DownloadUrl, UriKind.Absolute),
            officialTransports, order, isOfficial: true));

        return sources;
    }

    private static List<DownloadSource> OrderSources(List<DownloadSource> sources)
    {
        long now = Environment.TickCount64;
        return sources
            .OrderBy(source => source.IsOfficial ? 1 : 0)
            .ThenBy(source => source.Health.IsCoolingDown(now) ? 1 : 0)
            .ThenBy(source => source.Health.IsCoolingDown(now) ? source.Health.CooldownRemainingMs(now) : 0)
            // Once an origin has delivered a verified range, stay with it while
            // it is healthy. Probing every other mirror after each success made
            // the eight workers collectively wait on slower unexplored origins.
            .ThenBy(source => source.Health.HasSamples ? 0 : 1)
            .ThenBy(source => source.Health.Score)
            .ThenBy(source => source.Order)
            .ToList();
    }

    private async Task DownloadRangeAsync(HttpClient transport, Uri uri, long start, int length, long totalSize,
        SafeFileHandle handle, Action<int> onBytes, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.TryAddWithoutValidation("User-Agent", _userAgent);
        request.Headers.Range = new RangeHeaderValue(start, start + length - 1);
        using var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        attemptCts.CancelAfter(ParallelAttemptTimeout);

        HttpResponseMessage response;
        using (var connectCts = CancellationTokenSource.CreateLinkedTokenSource(attemptCts.Token))
        {
            connectCts.CancelAfter(ParallelConnectTimeout);
            try
            {
                response = await transport.SendAsync(request, HttpCompletionOption.ResponseHeadersRead,
                    connectCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new TimeoutException("A download source did not respond in time.");
            }
        }

        using (response)
        {
            if (response.StatusCode != HttpStatusCode.PartialContent)
            {
                if (response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable)
                {
                    throw new SourceThrottledException(
                        $"Download source returned HTTP {(int)response.StatusCode}.", GetRetryAfter(response));
                }

                throw new HttpRequestException(
                    $"Download source returned HTTP {(int)response.StatusCode} instead of a byte range.",
                    null, response.StatusCode);
            }

            ContentRangeHeaderValue? contentRange = response.Content.Headers.ContentRange;
            if (contentRange?.From != start || contentRange.To != start + length - 1 ||
                contentRange.Length != totalSize ||
                response.Content.Headers.ContentLength is long advertised && advertised != length)
            {
                throw new InvalidDataException("Download source returned a different byte range.");
            }

            byte[] buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
            long chunkBytes = 0;
            try
            {
                using var idleCts = CancellationTokenSource.CreateLinkedTokenSource(attemptCts.Token);
                idleCts.CancelAfter(ParallelIdleTimeout);
                Stream input;
                try
                {
                    input = await response.Content.ReadAsStreamAsync(idleCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    throw new TimeoutException("A download source stalled before sending data.");
                }

                await using (input)
                {
                    while (chunkBytes < length)
                    {
                        idleCts.CancelAfter(ParallelIdleTimeout);
                        int read;
                        try
                        {
                            read = await input.ReadAsync(buffer.AsMemory(0,
                                (int)Math.Min(buffer.Length, length - chunkBytes)), idleCts.Token)
                                .ConfigureAwait(false);
                        }
                        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                        {
                            throw new TimeoutException("A download source stalled while reading a byte range.");
                        }

                        if (read == 0)
                            break;
                        try
                        {
                            await RandomAccess.WriteAsync(handle, buffer.AsMemory(0, read), start + chunkBytes,
                                attemptCts.Token).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                        {
                            throw new TimeoutException("Writing the update segment timed out.");
                        }

                        chunkBytes += read;
                        onBytes(read);
                    }
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }

            if (chunkBytes != length)
                throw new IOException("The update source closed a byte range before it completed.");
        }
    }

    private static TimeSpan? GetRetryAfter(HttpResponseMessage response)
    {
        RetryConditionHeaderValue? retryAfter = response.Headers.RetryAfter;
        if (retryAfter?.Delta is { } delta && delta > TimeSpan.Zero)
            return delta;
        if (retryAfter?.Date is { } date)
        {
            TimeSpan until = date - DateTimeOffset.UtcNow;
            if (until > TimeSpan.Zero)
                return until;
        }

        return null;
    }

    private sealed class DownloadSource
    {
        public DownloadSource(string id, Uri uri, HttpClient[] transports, int order, bool isOfficial)
        {
            Id = id;
            Uri = uri;
            Transports = transports;
            Order = order;
            IsOfficial = isOfficial;
        }

        public string Id { get; }
        public Uri Uri { get; }
        public HttpClient[] Transports { get; }
        public int Order { get; }
        public bool IsOfficial { get; }
        public SourceHealth Health { get; } = new();
    }

    private sealed class SourceHealth
    {
        private readonly object _gate = new();
        private int _failures;
        private long _cooldownUntil;
        private double _millisecondsPerByte;

        public bool IsCoolingDown(long now)
        {
            lock (_gate)
                return _cooldownUntil > now;
        }

        public long CooldownRemainingMs(long now)
        {
            lock (_gate)
                return Math.Max(0, _cooldownUntil - now);
        }

        public double Score
        {
            get
            {
                lock (_gate)
                    return _millisecondsPerByte;
            }
        }

        public bool HasSamples
        {
            get
            {
                lock (_gate)
                    return _millisecondsPerByte > 0;
            }
        }

        public void RecordSuccess(long elapsedMilliseconds, int bytes)
        {
            lock (_gate)
            {
                _failures = 0;
                _cooldownUntil = 0;
                double sample = elapsedMilliseconds / (double)Math.Max(1, bytes);
                _millisecondsPerByte = _millisecondsPerByte <= 0
                    ? sample
                    : _millisecondsPerByte * 0.7 + sample * 0.3;
            }
        }

        public void RecordFailure(TimeSpan? retryAfter)
        {
            lock (_gate)
            {
                _failures++;
                double seconds = Math.Min(120, 5 * Math.Pow(2, Math.Min(_failures - 1, 5)));
                if (retryAfter is { } requested)
                    seconds = Math.Max(seconds, Math.Min(600, requested.TotalSeconds));
                _cooldownUntil = Environment.TickCount64 + (long)(seconds * 1000);
            }
        }
    }

    private sealed class SourceThrottledException : IOException
    {
        public SourceThrottledException(string message, TimeSpan? retryAfter) : base(message)
        {
            RetryAfter = retryAfter;
        }

        public TimeSpan? RetryAfter { get; }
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
