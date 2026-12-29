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

using System.Text.Json;
using StripWolf.Core.Data;
using StripWolf.Core.Models;

namespace StripWolf.Core.Services;

/// <summary>
/// What the reader still wants to read and which series they set aside. The marks are stored on this device and work without a server; those
/// on books and series of a StripWolf Server are synced with the server's user, so the browser and other devices show the same ones.
/// Reading ends a mark by itself (see <see cref="ReadingMarkState"/>). Komga has no such marks: its comics are marked on this device only.
/// </summary>
public sealed class ReadingMarkService(DatabaseService databaseService, KomgaApiServiceFactory komgaApiServiceFactory, SettingsService settingsService)
{
    /// <summary>One exchange with a server at a time: an answer must not overwrite what another one just stored</summary>
    private readonly SemaphoreSlim _serverSemaphore = new(1, 1);

    /// <summary>Marks were set or taken away, here or by the sync; raised on any thread</summary>
    public event EventHandler? MarksChanged;

    /// <summary>The marks as they are now, for every comic of the library</summary>
    public async Task<ReadingMarkState> GetStateAsync()
    {
        var marks = await databaseService.GetReadingMarksAsync();
        return new ReadingMarkState(marks, marks.Count == 0 ? [] : await databaseService.GetComicsAsync(), StripWolfServers());
    }

    /// <summary>Sets a mark or takes it away; a StripWolf Server is told right after, or with the next sync</summary>
    public async Task SetAsync(ReadingMarkKind kind, ReadingTarget target, bool set)
    {
        await databaseService.SaveReadingMarkAsync(new ReadingMark
        {
            Key = ReadingMark.CreateKey(kind, target),
            TargetKey = target.Key,
            Kind = kind,
            ServerId = target.ServerId,
            BookId = target.BookId,
            SeriesId = target.SeriesId,
            ChangedUtcTicks = DateTime.UtcNow.Ticks,
            Removed = !set,
            Pending = target.ServerId is not null
        });
        MarksChanged?.Invoke(this, EventArgs.Empty);
        if (target.ServerId is { } serverId)
        {
            _ = Task.Run(() => SyncServerAsync(serverId));
        }
    }

    /// <summary>
    /// Sends the changes of this device and takes over the marks of the servers. Connection errors are logged, the next sync tries again.
    /// </summary>
    public Task SyncAllAsync() => SyncServersAsync(null);

    /// <summary>As <see cref="SyncAllAsync"/> for one server</summary>
    public Task SyncServerAsync(int serverId) => SyncServersAsync(serverId);

    private async Task SyncServersAsync(int? onlyServerId)
    {
        var settings = settingsService.LoadSettings();
        if (!settings.SyncReadProgress)
        {
            return;
        }

        foreach (var server in settings.Servers.Where(server => server.Type == ServerType.StripWolf && (onlyServerId is null || server.Id == onlyServerId)))
        {
            try
            {
                await SyncAsync(server, komgaApiServiceFactory.GetForServer(server));
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or JsonException)
            {
                Logger.Warning($"StripWolf Server '{server.Name}': the reading marks could not be synced: {ex.Message}");
            }
        }
    }

    private async Task SyncAsync(KomgaServer server, KomgaApiService api)
    {
        if (!await api.SupportsReadingMarksAsync())
        {
            return;
        }

        var changed = false;
        await _serverSemaphore.WaitAsync();
        try
        {
            foreach (var chunk in (await databaseService.GetPendingReadingMarksAsync(server.Id)).Chunk(ReadingMarks.BatchMaxItems))
            {
                await api.PutReadingMarksAsync([.. chunk.Select(mark => new ReadingMarkBatchItemDto(
                    mark.Kind == ReadingMarkKind.WantToRead ? ReadingMarks.WantToRead : ReadingMarks.SetAside,
                    !mark.Removed, mark.SeriesId, mark.BookId, new DateTimeOffset(mark.ChangedUtcTicks, TimeSpan.Zero)))]);
                // Whatever the server made of them (newer changes win, a book can be gone): its marks are read next
                await databaseService.MarkReadingMarksSentAsync(chunk);
                // The server's lists are other ones now
                changed = true;
            }

            var askedAt = DateTime.UtcNow;
            var marks = await api.GetReadingMarksAsync();
            changed |= await databaseService.ReplaceSyncedReadingMarksAsync(server.Id, [.. marks.Select(mark => ToLocal(server.Id, mark, askedAt)).OfType<ReadingMark>()], askedAt);
        }
        finally
        {
            _serverSemaphore.Release();
        }

        if (changed)
        {
            MarksChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private static ReadingMark? ToLocal(int serverId, ReadingMarkDto mark, DateTime askedAtUtc)
    {
        ReadingMarkKind? kind = mark.Mark switch
        {
            ReadingMarks.WantToRead => ReadingMarkKind.WantToRead,
            ReadingMarks.SetAside => ReadingMarkKind.SetAside,
            _ => null
        };
        var target = mark.SeriesId is { } seriesId ? ReadingTarget.ServerSeries(serverId, seriesId)
            : mark.BookId is { } bookId ? ReadingTarget.ServerBook(serverId, bookId) : null;
        return kind is null || target is null ? null : new ReadingMark
        {
            Key = ReadingMark.CreateKey(kind.Value, target),
            TargetKey = target.Key,
            Kind = kind.Value,
            ServerId = serverId,
            BookId = target.BookId,
            SeriesId = target.SeriesId,
            // Never later than now: a server clock ahead must not make its marks look like newer changes of this device
            ChangedUtcTicks = Math.Min(mark.Date.UtcTicks, askedAtUtc.Ticks)
        };
    }

    private HashSet<int> StripWolfServers() =>
        [.. settingsService.LoadSettings().Servers.Where(server => server.Type == ServerType.StripWolf).Select(server => server.Id)];
}

/// <summary>
/// The marks at one moment, without those that reading ended:
/// <list type="bullet">
/// <item>a book leaves "want to read" when it is read to the end after it was marked</item>
/// <item>a series on this device leaves it when all its comics are read, and is back with a new one. Of a server's series this device may
/// have only some books, there the server tells.</item>
/// <item>a series is no longer set aside once one of its comics is read again</item>
/// </list>
/// </summary>
public sealed class ReadingMarkState
{
    private readonly HashSet<int> _stripWolfServers;
    private readonly Dictionary<string, ReadingMark> _marks;
    private readonly ILookup<string, Comic> _byBook;
    private readonly ILookup<string, Comic> _bySeries;

    internal ReadingMarkState(IEnumerable<ReadingMark> marks, IReadOnlyCollection<Comic> comics, HashSet<int> stripWolfServers)
    {
        _stripWolfServers = stripWolfServers;
        _byBook = comics.ToLookup(comic => BookOf(comic).Key, StringComparer.Ordinal);
        _bySeries = comics.ToLookup(comic => SeriesOf(comic).Key, StringComparer.Ordinal);
        _marks = marks.Where(mark => !mark.Removed && !IsEnded(mark, _byBook[mark.TargetKey], _bySeries[mark.TargetKey])).ToDictionary(mark => mark.Key, StringComparer.Ordinal);
    }

    private static bool IsEnded(ReadingMark mark, IEnumerable<Comic> books, IEnumerable<Comic> series)
    {
        if (mark.Kind == ReadingMarkKind.SetAside)
        {
            return series.Any(comic => comic.LastReadDate?.Ticks > mark.ChangedUtcTicks);
        }

        var comics = books.Concat(mark.ServerId is null ? series : []).ToList();
        return comics.Count > 0 && comics.All(comic => comic.IsCompleted) && comics.Any(comic => FinishedTicks(comic) > mark.ChangedUtcTicks);
    }

    /// <summary>When a comic was read last, or marked as read by hand</summary>
    private static long FinishedTicks(Comic comic) => Math.Max(comic.LastReadDate?.Ticks ?? 0, comic.ReadProgressLastModified?.Ticks ?? 0);

    /// <summary>What a mark on this comic is for</summary>
    public ReadingTarget BookOf(Comic comic) => ServerOf(comic) is { } serverId && !string.IsNullOrEmpty(comic.RemoteBookId)
        ? ReadingTarget.ServerBook(serverId, comic.RemoteBookId)
        : ReadingTarget.LocalComic(comic.Id);

    /// <summary>What a mark on the series of this comic is for; a comic without a series is one of its own</summary>
    public ReadingTarget SeriesOf(Comic comic) => ServerOf(comic) is { } serverId && !string.IsNullOrEmpty(comic.RemoteSeriesId)
        ? ReadingTarget.ServerSeries(serverId, comic.RemoteSeriesId)
        : string.IsNullOrWhiteSpace(comic.SeriesName) ? BookOf(comic) : ReadingTarget.LocalSeries(comic.SeriesName);

    private int? ServerOf(Comic comic) => comic.Source == ComicSource.Server && comic.ServerId is { } serverId && _stripWolfServers.Contains(serverId) ? serverId : null;

    public bool IsWanted(ReadingTarget target) => _marks.ContainsKey(ReadingMark.CreateKey(ReadingMarkKind.WantToRead, target));

    public bool IsSetAside(ReadingTarget target) => _marks.ContainsKey(ReadingMark.CreateKey(ReadingMarkKind.SetAside, target));

    /// <summary>
    /// The comics to show as "want to read", the one marked last first: the marked ones, and of a marked series the next one to read
    /// </summary>
    public IReadOnlyList<Comic> WantToRead() =>
    [
        .. _marks.Values.Where(mark => mark.Kind == ReadingMarkKind.WantToRead).OrderByDescending(mark => mark.ChangedUtcTicks)
            .Select(mark => _byBook[mark.TargetKey].FirstOrDefault() ?? ComicSeriesOrder.Order(_bySeries[mark.TargetKey]).FirstOrDefault(comic => !comic.IsCompleted))
            .OfType<Comic>()
            .DistinctBy(comic => comic.Id)
    ];

    /// <summary>The ids of the wanted series or books of a server, the one marked last first</summary>
    public IReadOnlyList<string> WantedOnServer(int serverId, bool series) =>
    [
        .. _marks.Values.Where(mark => mark.Kind == ReadingMarkKind.WantToRead && mark.ServerId == serverId).OrderByDescending(mark => mark.ChangedUtcTicks)
            .Select(mark => series ? mark.SeriesId : mark.BookId).OfType<string>()
    ];
}
