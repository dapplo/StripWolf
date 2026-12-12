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

using StripWolf.Core.Services;
using Xunit;

namespace StripWolf.Core.Tests;

public sealed class KomgaThumbnailCacheTests : IDisposable
{
    private readonly TempDirectory _temp = new("thumbnails");

    public void Dispose() => _temp.Dispose();

    private string CreateFile(string name, int size, DateTime lastUsedUtc)
    {
        var path = Path.Combine(_temp.CreateDirectory("1", "books"), name);
        File.WriteAllBytes(path, new byte[size]);
        File.SetLastWriteTimeUtc(path, lastUsedUtc);
        File.SetLastAccessTimeUtc(path, lastUsedUtc);
        return path;
    }

    [Fact]
    public void Prune_BelowTheLimit_KeepsEverything()
    {
        var file = CreateFile("a.jpg", 100, DateTime.UtcNow);

        KomgaThumbnailCache.Prune(_temp.DirectoryPath, maxBytes: 1000, targetBytes: 500);

        Assert.True(File.Exists(file));
    }

    [Fact]
    public void Prune_AboveTheLimit_RemovesTheLeastRecentlyUsedFirst()
    {
        var oldest = CreateFile("oldest.jpg", 400, DateTime.UtcNow.AddDays(-3));
        var older = CreateFile("older.jpg", 400, DateTime.UtcNow.AddDays(-2));
        var newest = CreateFile("newest.jpg", 400, DateTime.UtcNow.AddDays(-1));

        KomgaThumbnailCache.Prune(_temp.DirectoryPath, maxBytes: 1000, targetBytes: 500);

        Assert.False(File.Exists(oldest));
        Assert.False(File.Exists(older));
        Assert.True(File.Exists(newest));
    }

    private string CreateCachedThumbnail(byte[] content, TimeSpan age, string? eTag)
    {
        var path = Path.Combine(_temp.CreateDirectory("2", "books"), "0BOOK1.jpg");
        File.WriteAllBytes(path, content);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow - age);
        if (eTag is not null)
        {
            File.WriteAllText(path + ".etag", eTag);
        }
        return path;
    }

    private sealed class Fetcher(KomgaThumbnailResponse response)
    {
        public List<string?> ETags { get; } = [];

        public Task<KomgaThumbnailResponse> FetchAsync(string? eTag, CancellationToken cancellationToken)
        {
            ETags.Add(eTag);
            return Task.FromResult(response);
        }
    }

    [Fact]
    public async Task GetOrFetchAsync_RecentWithETag_UsesTheCache()
    {
        var path = CreateCachedThumbnail([1, 2, 3], TimeSpan.FromMinutes(10), "\"v1\"");
        var fetcher = new Fetcher(new KomgaThumbnailResponse(false, [9], "\"v2\""));

        var (bytes, cachePath) = await KomgaThumbnailCache.GetOrFetchAsync(path, fetcher.FetchAsync, TestContext.Current.CancellationToken);

        Assert.Equal(new byte[] { 1, 2, 3 }, bytes);
        Assert.Equal(path, cachePath);
        Assert.Empty(fetcher.ETags);
    }

    [Fact]
    public async Task GetOrFetchAsync_OlderWithETag_NotModified_KeepsTheFileAndTouchesIt()
    {
        var path = CreateCachedThumbnail([1, 2, 3], TimeSpan.FromHours(2), "\"v1\"");
        var fetcher = new Fetcher(new KomgaThumbnailResponse(true, null, "\"v1\""));

        var (bytes, _) = await KomgaThumbnailCache.GetOrFetchAsync(path, fetcher.FetchAsync, TestContext.Current.CancellationToken);

        Assert.Equal(new byte[] { 1, 2, 3 }, bytes);
        Assert.Equal("\"v1\"", Assert.Single(fetcher.ETags));
        Assert.True(DateTime.UtcNow - File.GetLastWriteTimeUtc(path) < TimeSpan.FromMinutes(5));
        Assert.Equal("\"v1\"", File.ReadAllText(path + ".etag"));

        // Fresh again: the next request uses the cache
        await KomgaThumbnailCache.GetOrFetchAsync(path, fetcher.FetchAsync, TestContext.Current.CancellationToken);
        Assert.Single(fetcher.ETags);
    }

    [Fact]
    public async Task GetOrFetchAsync_OlderWithETag_Changed_ReplacesTheFileAndTheETag()
    {
        var path = CreateCachedThumbnail([1, 2, 3], TimeSpan.FromHours(2), "\"v1\"");
        var fetcher = new Fetcher(new KomgaThumbnailResponse(false, [4, 5], "\"v2\""));

        var (bytes, _) = await KomgaThumbnailCache.GetOrFetchAsync(path, fetcher.FetchAsync, TestContext.Current.CancellationToken);

        Assert.Equal(new byte[] { 4, 5 }, bytes);
        Assert.Equal(new byte[] { 4, 5 }, File.ReadAllBytes(path));
        Assert.Equal("\"v2\"", File.ReadAllText(path + ".etag"));
    }

    [Fact]
    public async Task GetOrFetchAsync_NewThumbnailWithoutETag_RemovesTheOldETag()
    {
        var path = CreateCachedThumbnail([1, 2, 3], TimeSpan.FromHours(2), "\"v1\"");
        var fetcher = new Fetcher(new KomgaThumbnailResponse(false, [4, 5], null));

        await KomgaThumbnailCache.GetOrFetchAsync(path, fetcher.FetchAsync, TestContext.Current.CancellationToken);

        Assert.False(File.Exists(path + ".etag"));
    }

    [Fact]
    public async Task GetOrFetchAsync_WithoutETag_IsKeptUntilMaxAge()
    {
        var path = CreateCachedThumbnail([1, 2, 3], TimeSpan.FromDays(2), eTag: null);
        var fetcher = new Fetcher(new KomgaThumbnailResponse(false, [4, 5], "\"v2\""));

        await KomgaThumbnailCache.GetOrFetchAsync(path, fetcher.FetchAsync, TestContext.Current.CancellationToken);
        Assert.Empty(fetcher.ETags);

        File.SetLastWriteTimeUtc(path, DateTime.UtcNow - KomgaThumbnailCache.MaxAge - TimeSpan.FromHours(1));
        var (bytes, _) = await KomgaThumbnailCache.GetOrFetchAsync(path, fetcher.FetchAsync, TestContext.Current.CancellationToken);

        Assert.Null(Assert.Single(fetcher.ETags));
        Assert.Equal(new byte[] { 4, 5 }, bytes);
        Assert.Equal("\"v2\"", File.ReadAllText(path + ".etag"));
    }

    [Fact]
    public async Task GetOrFetchAsync_ServerUnreachable_UsesTheCachedThumbnail()
    {
        var path = CreateCachedThumbnail([1, 2, 3], TimeSpan.FromHours(2), "\"v1\"");

        var (bytes, _) = await KomgaThumbnailCache.GetOrFetchAsync(path,
            (_, _) => throw new HttpRequestException("offline"), TestContext.Current.CancellationToken);

        Assert.Equal(new byte[] { 1, 2, 3 }, bytes);
    }

    [Fact]
    public void Prune_RemovesTheETagWithItsThumbnail()
    {
        var oldest = CreateFile("oldest.jpg", 400, DateTime.UtcNow.AddDays(-3));
        File.WriteAllText(oldest + ".etag", "\"v1\"");
        var newest = CreateFile("newest.jpg", 700, DateTime.UtcNow.AddDays(-1));
        File.WriteAllText(newest + ".etag", "\"v2\"");

        KomgaThumbnailCache.Prune(_temp.DirectoryPath, maxBytes: 1000, targetBytes: 800);

        Assert.False(File.Exists(oldest));
        Assert.False(File.Exists(oldest + ".etag"));
        Assert.True(File.Exists(newest));
        Assert.True(File.Exists(newest + ".etag"));
    }

    [Fact]
    public async Task GetOrFetchAsync_StripWolfCoverId_SameAsTheCachedETag_UsesTheCacheHoweverOld()
    {
        var path = CreateCachedThumbnail([1, 2, 3], TimeSpan.FromDays(400), "\"0THUMB1\"");
        var fetcher = new Fetcher(new KomgaThumbnailResponse(false, [9], "\"0THUMB1\""));

        var (bytes, _) = await KomgaThumbnailCache.GetOrFetchAsync(path, fetcher.FetchAsync, CancellationToken.None, currentETag: "0THUMB1");

        Assert.Equal(new byte[] { 1, 2, 3 }, bytes);
        Assert.Empty(fetcher.ETags);
    }

    [Fact]
    public async Task GetOrFetchAsync_StripWolfCoverId_Changed_FetchesAtOnce()
    {
        var path = CreateCachedThumbnail([1, 2, 3], TimeSpan.FromMinutes(1), "\"0THUMB1\"");
        var fetcher = new Fetcher(new KomgaThumbnailResponse(false, [9], "\"0THUMB2\""));

        var (bytes, _) = await KomgaThumbnailCache.GetOrFetchAsync(path, fetcher.FetchAsync, CancellationToken.None, currentETag: "0THUMB2");

        Assert.Equal(new byte[] { 9 }, bytes);
        Assert.Equal(new string?[] { "\"0THUMB1\"" }, fetcher.ETags);
        Assert.Equal("\"0THUMB2\"", File.ReadAllText(path + ".etag"));
    }

    [Theory]
    [InlineData("\"abc\"", "abc", true)]
    [InlineData("W/\"abc\"", "abc", true)]
    [InlineData("abc", "abd", false)]
    [InlineData(null, "abc", false)]
    public void SameETag_IgnoresQuotesAndTheWeakMarker(string? first, string second, bool expected)
    {
        Assert.Equal(expected, KomgaThumbnailCache.SameETag(first, second));
    }
}
