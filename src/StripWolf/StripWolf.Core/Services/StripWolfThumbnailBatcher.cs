// StripWolf - an open source comic book reader
// Copyright (C) 2026 Dapplo - Robin Krom
//
// For more information see: https://github.com/dapplo/StripWolf
// The StripWolf project is hosted on GitHub https://github.com/dapplo/StripWolf
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.
//
// This program is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
// GNU General Public License for more details.
//
// You should have received a copy of the GNU General Public License
// along with this program.  If not, see <https://www.gnu.org/licenses/>.

using StripWolf.Core.Models.Komga;
using StripWolf.Core.Models.StripWolfApi;

namespace StripWolf.Core.Services;

/// <summary>
/// Collects the cover requests of a StripWolf Server that arrive within a few milliseconds (a grid page of cards) and fetches
/// them with one <c>POST api/stripwolf/v1/thumbnails</c> instead of one request per cover. Only used for a StripWolf Server
/// with the <see cref="StripWolfCapabilities.ThumbnailBatchFeature"/> feature; Komga keeps its one request per cover.
/// Covers the batch doesn't deliver (refused batch, broken connection) are fetched one by one with the fallback request.
/// </summary>
public sealed class StripWolfThumbnailBatcher
{
    /// <summary>
    /// How long the first request of a batch waits for more
    /// </summary>
    internal static readonly TimeSpan CollectDelay = TimeSpan.FromMilliseconds(30);

    private readonly Func<IReadOnlyList<ThumbnailBatchRequestItem>, CancellationToken, Task<List<ThumbnailBatchRecord>?>> _sendBatch;
    private readonly int _maxItems;
    private readonly TimeSpan _collectDelay;
    private readonly object _lock = new();
    private readonly SemaphoreSlim _batchSlots = new(2, 2);
    private readonly SemaphoreSlim _fallbackSlots = new(4, 4);
    private List<PendingCover> _pending = [];

    private sealed record PendingCover(ThumbnailBatchRequestItem Item, Func<Task<KomgaThumbnailResponse>> Fallback, TaskCompletionSource<KomgaThumbnailResponse> Result);

    public StripWolfThumbnailBatcher(KomgaApiService komgaApiService, int maxItems)
        : this((items, ct) => komgaApiService.GetThumbnailBatchAsync(items, ct), maxItems, CollectDelay)
    {
        KomgaApiService = komgaApiService;
    }

    internal StripWolfThumbnailBatcher(
        Func<IReadOnlyList<ThumbnailBatchRequestItem>, CancellationToken, Task<List<ThumbnailBatchRecord>?>> sendBatch,
        int maxItems,
        TimeSpan collectDelay)
    {
        _sendBatch = sendBatch;
        _maxItems = Math.Max(1, maxItems);
        _collectDelay = collectDelay;
    }

    /// <summary>
    /// The service the batches are sent with (null in tests)
    /// </summary>
    public KomgaApiService? KomgaApiService { get; }

    /// <summary>
    /// Fetches one cover as part of a batch
    /// </summary>
    /// <param name="kind"><see cref="ThumbnailBatchRequestItem.SeriesKind"/> or <see cref="ThumbnailBatchRequestItem.BookKind"/></param>
    /// <param name="id">The series or book id</param>
    /// <param name="cachedETag">The ETag of the cached cover, the server then answers "unchanged" when it is still current</param>
    /// <param name="fallback">The single request, used when the batch doesn't deliver this cover</param>
    public Task<KomgaThumbnailResponse> FetchAsync(string kind, string id, string? cachedETag, Func<Task<KomgaThumbnailResponse>> fallback)
    {
        var pending = new PendingCover(
            new ThumbnailBatchRequestItem { Kind = kind, Id = id, Etag = string.IsNullOrEmpty(cachedETag) ? null : cachedETag.Trim().Trim('"') },
            fallback,
            new TaskCompletionSource<KomgaThumbnailResponse>(TaskCreationOptions.RunContinuationsAsynchronously));

        List<PendingCover>? full = null;
        bool first;
        lock (_lock)
        {
            _pending.Add(pending);
            first = _pending.Count == 1;
            if (_pending.Count >= _maxItems)
            {
                full = _pending;
                _pending = [];
            }
        }

        if (full is not null)
        {
            _ = SendAsync(full);
        }
        else if (first)
        {
            _ = FlushAfterDelayAsync();
        }

        return pending.Result.Task;
    }

    private async Task FlushAfterDelayAsync()
    {
        await Task.Delay(_collectDelay).ConfigureAwait(false);
        List<PendingCover> batch;
        lock (_lock)
        {
            if (_pending.Count == 0)
            {
                // Sent already because it was full
                return;
            }
            batch = _pending;
            _pending = [];
        }

        await SendAsync(batch).ConfigureAwait(false);
    }

    private async Task SendAsync(List<PendingCover> batch)
    {
        List<ThumbnailBatchRecord>? records = null;
        await _batchSlots.WaitAsync().ConfigureAwait(false);
        try
        {
            records = await _sendBatch(batch.Select(pending => pending.Item).ToList(), CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Logger.Info($"StripWolf Server thumbnail batch of {batch.Count} cover(s) failed, fetching them one by one: {ex.Message}");
        }
        finally
        {
            _batchSlots.Release();
        }

        for (var index = 0; index < batch.Count; index++)
        {
            var pending = batch[index];
            var record = records is not null && index < records.Count ? records[index] : null;
            if (record is not null
                && string.Equals(record.Kind, pending.Item.Kind, StringComparison.Ordinal)
                && string.Equals(record.Id, pending.Item.Id, StringComparison.Ordinal))
            {
                pending.Result.TrySetResult(ToResponse(record));
                continue;
            }

            // Not delivered (refused or broken batch, or a record out of order): the single request
            _ = FallbackAsync(pending);
        }
    }

    private static KomgaThumbnailResponse ToResponse(ThumbnailBatchRecord record)
    {
        var eTag = string.IsNullOrEmpty(record.ETag) ? null : $"\"{record.ETag}\"";
        return record.Status switch
        {
            ThumbnailBatchStatus.Ok when record.Bytes is { Length: > 0 } => new KomgaThumbnailResponse(false, record.Bytes, eTag),
            ThumbnailBatchStatus.Unchanged => new KomgaThumbnailResponse(true, null, eTag),
            _ => new KomgaThumbnailResponse(false, null, null)
        };
    }

    private async Task FallbackAsync(PendingCover pending)
    {
        await _fallbackSlots.WaitAsync().ConfigureAwait(false);
        try
        {
            pending.Result.TrySetResult(await pending.Fallback().ConfigureAwait(false));
        }
        catch (Exception ex)
        {
            pending.Result.TrySetException(ex);
        }
        finally
        {
            _fallbackSlots.Release();
        }
    }
}
