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

using System.Text;
using StripWolf.Core.Models.StripWolfApi;
using StripWolf.Core.Services;
using Xunit;

namespace StripWolf.Core.Tests;

public sealed class StripWolfThumbnailBatchTests
{
    /// <summary>
    /// The example of StripWolf Server's docs/stripwolf-api.md ("POST thumbnails"), with a 3-byte image
    /// </summary>
    private static byte[] DocumentedAnswer()
    {
        var stream = new MemoryStream();
        stream.Write("SWT1"u8);
        WriteRecord(stream, 0, "series", "0SFXV9A0B1C2D", "0SFXV9Q7W1E2R", "image/jpeg", [0xff, 0xd8, 0xff]);
        WriteRecord(stream, 1, "book", "0SFXZ4M8W2K7T", "0SFXZ5K2J3H4G", "", []);
        WriteRecord(stream, 2, "series", "0SFY0000NOPE0", "", "", []);
        return stream.ToArray();
    }

    private static void WriteRecord(Stream stream, byte status, string kind, string id, string eTag, string mediaType, byte[] bytes)
    {
        stream.WriteByte(status);
        foreach (var value in new[] { kind, id, eTag, mediaType })
        {
            stream.WriteByte((byte)value.Length);
            stream.Write(Encoding.ASCII.GetBytes(value));
        }
        stream.Write([(byte)(bytes.Length >> 24), (byte)(bytes.Length >> 16), (byte)(bytes.Length >> 8), (byte)bytes.Length]);
        stream.Write(bytes);
    }

    [Fact]
    public async Task ReadAsync_TheDocumentedExample()
    {
        var records = await StripWolfThumbnailBatch.ReadAsync(new MemoryStream(DocumentedAnswer()), 3, TestContext.Current.CancellationToken);

        Assert.Equal(3, records.Count);
        Assert.Equal(new ThumbnailBatchRecord(ThumbnailBatchStatus.Ok, "series", "0SFXV9A0B1C2D", "0SFXV9Q7W1E2R", "image/jpeg", records[0].Bytes), records[0]);
        Assert.Equal(new byte[] { 0xff, 0xd8, 0xff }, records[0].Bytes);
        Assert.Equal(ThumbnailBatchStatus.Unchanged, records[1].Status);
        Assert.Equal("0SFXZ5K2J3H4G", records[1].ETag);
        Assert.Null(records[1].Bytes);
        Assert.Equal(ThumbnailBatchStatus.Missing, records[2].Status);
        Assert.Null(records[2].ETag);
    }

    [Fact]
    public async Task ReadAsync_BrokenOff_GivesTheCompleteRecords()
    {
        var answer = DocumentedAnswer();

        var records = await StripWolfThumbnailBatch.ReadAsync(new MemoryStream(answer[..^10]), 3, TestContext.Current.CancellationToken);

        Assert.Equal(2, records.Count);
    }

    [Fact]
    public async Task ReadAsync_WrongMagic_IsRefused()
    {
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            StripWolfThumbnailBatch.ReadAsync(new MemoryStream("<html>"u8.ToArray()), 1, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ReadAsync_HugeLength_IsRefused()
    {
        var stream = new MemoryStream();
        stream.Write("SWT1"u8);
        stream.WriteByte(0);
        foreach (var value in new[] { "book", "0B1", "0T1", "image/jpeg" })
        {
            stream.WriteByte((byte)value.Length);
            stream.Write(Encoding.ASCII.GetBytes(value));
        }
        stream.Write([0x7f, 0xff, 0xff, 0xff]);

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            StripWolfThumbnailBatch.ReadAsync(new MemoryStream(stream.ToArray()), 1, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Batcher_CollectsConcurrentRequestsIntoOneBatch()
    {
        var batches = new List<List<ThumbnailBatchRequestItem>>();
        var batcher = new StripWolfThumbnailBatcher((items, _) =>
        {
            lock (batches)
            {
                batches.Add(items.ToList());
            }
            return Task.FromResult<List<ThumbnailBatchRecord>?>(items
                .Select(item => item.Etag == "0T2"
                    ? new ThumbnailBatchRecord(ThumbnailBatchStatus.Unchanged, item.Kind, item.Id, "0T2", null, null)
                    : new ThumbnailBatchRecord(ThumbnailBatchStatus.Ok, item.Kind, item.Id, "0T" + item.Id, "image/jpeg", [1, 2]))
                .ToList());
        }, maxItems: 100, collectDelay: TimeSpan.FromMilliseconds(50));
        var fallbacks = 0;
        Task<KomgaThumbnailResponse> Fallback()
        {
            Interlocked.Increment(ref fallbacks);
            return Task.FromResult(new KomgaThumbnailResponse(false, null, null));
        }

        var first = batcher.FetchAsync("series", "1", null, Fallback);
        var second = batcher.FetchAsync("book", "2", "\"0T2\"", Fallback);
        var third = batcher.FetchAsync("book", "3", null, Fallback);
        await Task.WhenAll(first, second, third);

        var batch = Assert.Single(batches);
        Assert.Equal(new[] { "1", "2", "3" }, batch.Select(item => item.Id));
        Assert.Equal("0T2", batch[1].Etag);
        Assert.Equal(new byte[] { 1, 2 }, first.Result.Bytes);
        Assert.Equal("\"0T1\"", first.Result.ETag);
        Assert.True(second.Result.NotModified);
        Assert.Equal(0, fallbacks);
    }

    [Fact]
    public async Task Batcher_FullBatch_IsSentWithoutWaiting_AndSplit()
    {
        var sizes = new List<int>();
        var batcher = new StripWolfThumbnailBatcher((items, _) =>
        {
            lock (sizes)
            {
                sizes.Add(items.Count);
            }
            return Task.FromResult<List<ThumbnailBatchRecord>?>(items
                .Select(item => new ThumbnailBatchRecord(ThumbnailBatchStatus.Missing, item.Kind, item.Id, null, null, null)).ToList());
        }, maxItems: 2, collectDelay: TimeSpan.FromMilliseconds(50));

        var tasks = Enumerable.Range(0, 5)
            .Select(index => batcher.FetchAsync("book", index.ToString(System.Globalization.CultureInfo.InvariantCulture), null,
                () => Task.FromResult(new KomgaThumbnailResponse(false, null, null))))
            .ToList();
        await Task.WhenAll(tasks);

        Assert.Equal(5, sizes.Sum());
        Assert.All(sizes, size => Assert.InRange(size, 1, 2));
        Assert.All(tasks, task => Assert.Null(task.Result.Bytes));
    }

    [Fact]
    public async Task Batcher_RefusedOrShortBatch_FetchesTheRestOneByOne()
    {
        var batcher = new StripWolfThumbnailBatcher((items, _) => Task.FromResult<List<ThumbnailBatchRecord>?>(
            [new ThumbnailBatchRecord(ThumbnailBatchStatus.Ok, items[0].Kind, items[0].Id, "0T", "image/jpeg", [7])]),
            maxItems: 100, collectDelay: TimeSpan.FromMilliseconds(50));
        var fallbackIds = new List<string>();

        var tasks = new[] { "1", "2", "3" }.Select(id => batcher.FetchAsync("book", id, null, () =>
        {
            lock (fallbackIds)
            {
                fallbackIds.Add(id);
            }
            return Task.FromResult(new KomgaThumbnailResponse(false, [8], "\"single\""));
        })).ToList();
        await Task.WhenAll(tasks);

        Assert.Equal(new byte[] { 7 }, tasks[0].Result.Bytes);
        Assert.Equal(new[] { "2", "3" }, fallbackIds.Order());
        Assert.Equal(new byte[] { 8 }, tasks[2].Result.Bytes);
    }

    [Fact]
    public async Task Batcher_FailedBatch_FetchesEachOneByOne()
    {
        var batcher = new StripWolfThumbnailBatcher((_, _) => throw new HttpRequestException("down"), 100, TimeSpan.FromMilliseconds(10));

        var result = await batcher.FetchAsync("series", "1", null, () => Task.FromResult(new KomgaThumbnailResponse(false, [5], null)));

        Assert.Equal(new byte[] { 5 }, result.Bytes);
    }
}
