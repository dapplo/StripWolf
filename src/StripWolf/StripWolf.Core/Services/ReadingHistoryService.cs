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
/// An entry of the reading history: from this device, a StripWolf Server, or both (the same reading, told by each)
/// </summary>
public sealed record ReadingHistoryEntry(string Title, string? SeriesName, DateTime StartedUtc, DateTime EndedUtc, int FromPage, int ToPage, bool Completed)
{
    /// <summary>The comic in the library, null when it is not on this device (any more)</summary>
    public Comic? Comic { get; init; }

    public int? ServerId { get; init; }

    public string? BookId { get; init; }

    /// <summary>The book's series on the server, only when the server told about it</summary>
    public string? SeriesId { get; init; }

    /// <summary>The id of the server's entry, null when only this device knows it</summary>
    public string? ServerEntryId { get; init; }

    /// <summary>The entries of this device that are this reading</summary>
    public IReadOnlyList<int> SessionIds { get; init; } = [];
}

/// <summary>
/// What was read and when. This device keeps its own history (<see cref="ReadingSession"/>), which needs no server; a StripWolf Server adds
/// what the same user read in the browser and on other devices. Marking a comic as read by hand is no reading.
/// </summary>
public sealed class ReadingHistoryService(DatabaseService databaseService, KomgaApiServiceFactory komgaApiServiceFactory, SettingsService settingsService)
{
    /// <summary>The newest <paramref name="limit"/> entries of this device and the servers that answer</summary>
    /// <returns>The entries, newest first, and whether there are more</returns>
    public async Task<(IReadOnlyList<ReadingHistoryEntry> Entries, bool HasMore)> GetAsync(int limit)
    {
        var sessions = await databaseService.GetReadingSessionsAsync(limit + 1);
        var comics = await databaseService.GetComicsAsync();
        var byId = comics.ToDictionary(comic => comic.Id);
        var byBook = comics.Where(comic => comic.ServerId is not null && !string.IsNullOrEmpty(comic.RemoteBookId))
            .DistinctBy(comic => (comic.ServerId, comic.RemoteBookId)).ToDictionary(comic => (comic.ServerId, comic.RemoteBookId));
        var hasMore = sessions.Count > limit;
        var entries = new List<ReadingHistoryEntry>();
        var told = new HashSet<int>();
        foreach (var (server, list, total) in await Task.WhenAll(HistoryServers().Select(server => ReadServerAsync(server, limit))))
        {
            hasMore |= total > list.Count;
            foreach (var entry in list)
            {
                // The same reading as this device recorded it: within the pause that begins a new entry
                var same = sessions.Where(session => session.ServerId == server.Id && session.BookId == entry.Book.Id
                    && session.EndedUtcTicks >= entry.Started.UtcTicks - DatabaseService.ReadingPause.Ticks
                    && session.StartedUtcTicks <= entry.Ended.UtcTicks + DatabaseService.ReadingPause.Ticks).Select(session => session.Id).Where(told.Add).ToList();
                entries.Add(new ReadingHistoryEntry(entry.Book.Metadata.Title, entry.Book.SeriesTitle, entry.Started.UtcDateTime, entry.Ended.UtcDateTime, entry.FromPage, entry.ToPage, entry.Completed)
                {
                    Comic = byBook.GetValueOrDefault((server.Id, entry.Book.Id)),
                    ServerId = server.Id,
                    BookId = entry.Book.Id,
                    SeriesId = entry.Book.SeriesId,
                    ServerEntryId = entry.Id,
                    SessionIds = same
                });
            }
        }

        entries.AddRange(sessions.Where(session => !told.Contains(session.Id)).Select(session => new ReadingHistoryEntry(session.Title, session.SeriesName,
            new DateTime(session.StartedUtcTicks, DateTimeKind.Utc), new DateTime(session.EndedUtcTicks, DateTimeKind.Utc), session.FromPage, session.ToPage, session.Completed)
        {
            Comic = byId.GetValueOrDefault(session.ComicId),
            ServerId = session.ServerId,
            BookId = session.BookId,
            SessionIds = [session.Id]
        }));
        return ([.. entries.OrderByDescending(entry => entry.EndedUtc).Take(limit)], hasMore || entries.Count > limit);
    }

    /// <summary>Removes an entry here and on its server. Connection errors are thrown, then nothing is removed.</summary>
    public async Task RemoveAsync(ReadingHistoryEntry entry)
    {
        if (entry.ServerEntryId is { } id && settingsService.LoadSettings().Servers.FirstOrDefault(server => server.Id == entry.ServerId) is { } server)
        {
            await komgaApiServiceFactory.GetForServer(server).DeleteReadingHistoryAsync(id);
        }
        await databaseService.DeleteReadingSessionsAsync(entry.SessionIds);
    }

    /// <summary>Removes the whole history here and on the servers. Connection errors are thrown, then this device keeps its own.</summary>
    public async Task ClearAsync()
    {
        foreach (var server in HistoryServers())
        {
            var api = komgaApiServiceFactory.GetForServer(server);
            if (await api.SupportsReadingHistoryAsync())
            {
                await api.DeleteReadingHistoryAsync(null);
            }
        }
        await databaseService.DeleteReadingSessionsAsync(null);
    }

    /// <summary>The servers whose history is shown: with "Sync reading progress" off this device keeps to itself</summary>
    private IEnumerable<KomgaServer> HistoryServers()
    {
        var settings = settingsService.LoadSettings();
        return settings.SyncReadProgress ? settings.Servers.Where(server => server.Type == ServerType.StripWolf).ToList() : [];
    }

    private async Task<(KomgaServer Server, IReadOnlyList<ReadingHistoryDto> Entries, long Total)> ReadServerAsync(KomgaServer server, int limit)
    {
        try
        {
            var api = komgaApiServiceFactory.GetForServer(server);
            if (await api.SupportsReadingHistoryAsync())
            {
                var (entries, total) = await api.GetReadingHistoryAsync(limit);
                return (server, entries, total);
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or JsonException)
        {
            Logger.Warning($"StripWolf Server '{server.Name}': the reading history could not be read: {ex.Message}");
        }
        return (server, [], 0);
    }
}
