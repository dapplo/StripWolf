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

using StripWolf.Core.Models;
using StripWolf.Core.Services;
using SQLite;
using System.Diagnostics.CodeAnalysis;

namespace StripWolf.Core.Data;

/// <summary>
/// SQLite database service for local storage
/// </summary>
public class DatabaseService : IAsyncDisposable
{
    private SQLiteAsyncConnection? _database;
    private readonly string _databasePath;
    private readonly SemaphoreSlim _initializationSemaphore = new(1, 1);
    private bool _isInitialized;
    private bool _isDisposed;

    public DatabaseService() : this(Path.Combine(AppPaths.DefaultAppDataDirectory, "StripWolf.db"))
    {
    }

    /// <summary>
    /// Use a specific database file (used by the tests)
    /// </summary>
    internal DatabaseService(string databasePath)
    {
        var directory = Path.GetDirectoryName(databasePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }
        _databasePath = databasePath;
    }

    [DynamicDependency(
        DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.PublicProperties,
        typeof(Comic))]
    [DynamicDependency(
        DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.PublicProperties,
        typeof(EpubConversionState))]
    [DynamicDependency(
        DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.PublicProperties,
        typeof(PendingDownload))]
    [DynamicDependency(
        DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.PublicProperties,
        typeof(DismissedDownload))]
    [DynamicDependency(
        DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.PublicProperties,
        typeof(PendingReadProgress))]
    [DynamicDependency(
        DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.PublicProperties,
        typeof(StripWolfSyncState))]
    [DynamicDependency(
        DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.PublicProperties,
        typeof(StripWolfCatalogueState))]
    [DynamicDependency(
        DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.PublicProperties,
        typeof(StripWolfCatalogueRow))]
    [DynamicDependency(
        DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.PublicProperties,
        typeof(UsageCounter))]
    [DynamicDependency(
        DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.PublicProperties,
        typeof(BookmarkedFileImport))]
    [DynamicDependency(
        DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.PublicProperties,
        typeof(ImportJob))]
    [DynamicDependency(
        DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.PublicProperties,
        typeof(PanelFix))]
    [DynamicDependency(
        DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.PublicProperties,
        typeof(PageTypeFix))]
    [DynamicDependency(
        DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.PublicProperties,
        typeof(PageBookmark))]
    [DynamicDependency(
        DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.PublicProperties,
        typeof(ReadingMark))]
    [DynamicDependency(
        DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.PublicProperties,
        typeof(ReadingSession))]
    [DynamicDependency(
        DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.PublicProperties,
        typeof(ComicBarcode))]
    [DynamicDependency(
        DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.PublicProperties,
        typeof(ComicLookup))]
    [DynamicDependency(
        DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.PublicProperties,
        typeof(StoredComicInfo))]
    private async Task<SQLiteAsyncConnection> GetDatabaseAsync()
    {
        ObjectDisposedException.ThrowIf(_isDisposed, this);
        if (_isInitialized && _database is not null)
        {
            return _database;
        }

        await _initializationSemaphore.WaitAsync();
        try
        {
            // Not reopened after DisposeAsync: a late write (e.g. a usage counter) would open the file again
            ObjectDisposedException.ThrowIf(_isDisposed, this);
            if (_isInitialized && _database is not null)
            {
                return _database;
            }

            // Without FullMutex (the default of sqlite-net): sqlite-net then serializes every operation on the
            // connection with its own lock, which DisposeAsync takes to close the connection. With FullMutex that
            // lock is skipped and the close could free the native connection while another thread was still using
            // it, which crashed the process (SIGSEGV in sqlite3_prepare_v2, seen in the CI test runs).
            _database = new SQLiteAsyncConnection(_databasePath, SQLiteOpenFlags.ReadWrite | SQLiteOpenFlags.Create);

            // Enable WAL mode for better concurrency and faster writes
            // Also helps with "database is locked" and recovery after kills
            await _database.ExecuteScalarAsync<string>("PRAGMA journal_mode=WAL");
            await _database.ExecuteScalarAsync<string>("PRAGMA synchronous=NORMAL");

            var schemaVersion = await _database.ExecuteScalarAsync<int>("PRAGMA user_version");
            if (schemaVersion < NeutralSchemaVersion)
            {
                // Before the tables are created: sqlite-net would otherwise add the new columns empty beside the old ones
                await RenameKomgaSchemaAsync(_database);
            }

            await _database.CreateTableAsync<Comic>();
            await MigrateKomgaSyncStatusAsync(_database);
            await _database.CreateTableAsync<EpubConversionState>();
            // Komga servers are stored in settings.json (credentials encrypted separately). The old, unused table
            // still contained the passwords and API keys in plain text, remove it.
            await _database.ExecuteAsync("DROP TABLE IF EXISTS KomgaServer");
            await _database.CreateTableAsync<PendingDownload>();
            await _database.CreateTableAsync<DismissedDownload>();
            await _database.CreateTableAsync<PendingReadProgress>();
            await _database.CreateTableAsync<StripWolfSyncState>();
            await CreateCatalogueTablesAsync(_database);
            await _database.CreateTableAsync<UsageCounter>();
            await MigrateUsageStatsAsync(_database);
            await _database.CreateTableAsync<BookmarkedFileImport>();
            await _database.CreateTableAsync<ImportJob>();
            await _database.CreateTableAsync<PanelFix>();
            await _database.CreateTableAsync<PageTypeFix>();
            await _database.CreateTableAsync<PageBookmark>();
            await _database.CreateTableAsync<ReadingMark>();
            await _database.CreateTableAsync<ReadingSession>();
            await _database.CreateTableAsync<ComicBarcode>();
            await _database.CreateTableAsync<ComicLookup>();
            await _database.CreateTableAsync<StoredComicInfo>();
            await _database.ExecuteAsync("CREATE INDEX IF NOT EXISTS IX_Comic_FilePath ON Comic(FilePath)");
            await _database.ExecuteAsync("CREATE INDEX IF NOT EXISTS IX_Comic_SourcePath ON Comic(SourcePath)");
            await _database.ExecuteAsync("CREATE INDEX IF NOT EXISTS IX_EpubConversionState_Status ON EpubConversionState(Status)");

            if (schemaVersion < NeutralSchemaVersion)
            {
                await DropStripWolfCatalogueContentAsync(_database);
                await _database.ExecuteAsync($"PRAGMA user_version = {NeutralSchemaVersion}");
            }

            _isInitialized = true;
            return _database;
        }
        finally
        {
            _initializationSemaphore.Release();
        }
    }

    #region Comics

    public async Task<List<Comic>> GetComicsAsync()
    {
        var db = await GetDatabaseAsync();
        return await db.Table<Comic>().ToListAsync();
    }

    /// <summary>
    /// The series names of the comics in the library, each spelling once
    /// </summary>
    public async Task<List<string>> GetSeriesNamesAsync()
    {
        var db = await GetDatabaseAsync();
        return await db.QueryScalarsAsync<string>("SELECT DISTINCT SeriesName FROM Comic WHERE SeriesName IS NOT NULL AND SeriesName <> ''");
    }

    public async Task<List<Comic>> GetRecentComicsAsync(int count = 10)
    {
        var db = await GetDatabaseAsync();
        // Fetch all comics and sort in memory since SQLite-net doesn't support
        // null-coalescing operator in OrderBy expressions
        var allComics = await db.Table<Comic>().ToListAsync();
        return allComics
            .OrderByDescending(c => c.LastReadDate ?? c.AddedDate)
            .Take(count)
            .ToList();
    }

    public async Task<List<Comic>> GetInProgressComicsAsync()
    {
        var db = await GetDatabaseAsync();
        // Include comics that have been read (LastReadDate is set) and are not completed
        // For Komga comics, also include those with CurrentPage > 0 OR that have been opened
        // Sort in memory since SQLite-net doesn't support null-coalescing operator in OrderBy expressions
        var comics = await db.Table<Comic>()
            .Where(c => !c.IsCompleted && (c.CurrentPage > 0 || c.LastReadDate != null))
            .ToListAsync();
        return comics.OrderByDescending(c => c.LastReadDate).ToList();
    }

    public async Task<List<Comic>> GetCompletedComicsAsync()
    {
        var db = await GetDatabaseAsync();
        return await db.Table<Comic>()
            .Where(c => c.IsCompleted)
            .ToListAsync();
    }

    public async Task<List<Comic>> GetNewComicsAsync()
    {
        var db = await GetDatabaseAsync();
        // New comics are those that haven't been started (no reading progress and not completed)
        return await db.Table<Comic>()
            .Where(c => !c.IsCompleted && c.CurrentPage == 0 && c.LastReadDate == null)
            .OrderByDescending(c => c.AddedDate)
            .ToListAsync();
    }

    public async Task<Comic?> GetComicAsync(int id)
    {
        var db = await GetDatabaseAsync();
        return await db.Table<Comic>().FirstOrDefaultAsync(c => c.Id == id);
    }

    public async Task<Comic?> GetComicByRemoteBookIdAsync(string komgaId)
    {
        var db = await GetDatabaseAsync();
        return await db.Table<Comic>().FirstOrDefaultAsync(c => c.RemoteBookId == komgaId);
    }

    public async Task<Comic?> GetComicByRemoteFileHashAsync(string fileHash)
    {
        if (string.IsNullOrEmpty(fileHash)) return null;
        var db = await GetDatabaseAsync();
        return await db.Table<Comic>().FirstOrDefaultAsync(c => c.RemoteFileHash == fileHash);
    }

    public async Task<Comic?> GetComicByRemoteBookIdOrHashAsync(string komgaId, string? fileHash)
    {
        var db = await GetDatabaseAsync();
        var comic = await db.Table<Comic>().FirstOrDefaultAsync(c => c.RemoteBookId == komgaId);

        if (comic is null && !string.IsNullOrEmpty(fileHash))
        {
            comic = await db.Table<Comic>().FirstOrDefaultAsync(c => c.RemoteFileHash == fileHash);
        }

        return comic;
    }

    public async Task<List<Comic>> GetComicsByServerIdAsync(int serverId)
    {
        var db = await GetDatabaseAsync();
        return await db.Table<Comic>().Where(c => c.ServerId == serverId).ToListAsync();
    }

    public async Task<Comic?> GetComicByFilePathAsync(string filePath)
    {
        var db = await GetDatabaseAsync();
        return await db.Table<Comic>().FirstOrDefaultAsync(c => c.FilePath == filePath);
    }

    /// <summary>
    /// The comic which was converted from this file
    /// </summary>
    public async Task<Comic?> GetComicBySourcePathAsync(string filePath)
    {
        var db = await GetDatabaseAsync();
        return await db.Table<Comic>().FirstOrDefaultAsync(c => c.SourcePath == filePath);
    }

    /// <summary>
    /// Stores the converted file of a comic with the details which were read from it. Only these columns: the comic is being
    /// read, its progress is saved at the same time.
    /// </summary>
    /// <param name="converted">The converted comic</param>
    /// <param name="unconverted">The details it was added with, those which were changed since (by the user, or a lookup) stay</param>
    /// <returns>False when the comic is not in the library anymore</returns>
    public async Task<bool> ReplaceComicFileAsync(Comic converted, Comic unconverted)
    {
        var db = await GetDatabaseAsync();
        return await db.ExecuteAsync(
            "UPDATE Comic SET FilePath = ?, SourcePath = ?, Format = ?, PageCount = ?, FileSize = ?, CoverPath = ?, " +
            "Title = CASE WHEN Title IS ? THEN ? ELSE Title END, SeriesName = CASE WHEN SeriesName IS ? THEN ? ELSE SeriesName END, " +
            "Number = CASE WHEN Number IS ? THEN ? ELSE Number END, Summary = CASE WHEN Summary IS ? THEN ? ELSE Summary END, " +
            "Publisher = CASE WHEN Publisher IS ? THEN ? ELSE Publisher END, Authors = CASE WHEN Authors IS ? THEN ? ELSE Authors END, " +
            "ReleaseDate = CASE WHEN ReleaseDate IS ? THEN ? ELSE ReleaseDate END WHERE Id = ?",
            converted.FilePath, converted.SourcePath, (int)converted.Format, converted.PageCount, converted.FileSize, converted.CoverPath,
            unconverted.Title, converted.Title, unconverted.SeriesName, converted.SeriesName,
            unconverted.Number, converted.Number, unconverted.Summary, converted.Summary,
            unconverted.Publisher, converted.Publisher, unconverted.Authors, converted.Authors,
            unconverted.ReleaseDate, converted.ReleaseDate, converted.Id) > 0;
    }

    public async Task<List<Comic>> SearchComicsAsync(string searchText)
    {
        if (string.IsNullOrWhiteSpace(searchText))
        {
            return [];
        }

        var db = await GetDatabaseAsync();
        var allComics = await db.Table<Comic>().ToListAsync();
        var lowerSearch = searchText.ToLowerInvariant();

        return allComics
            .Where(c => (c.Title?.Contains(searchText, StringComparison.OrdinalIgnoreCase) ?? false) ||
                        (c.SeriesName?.Contains(searchText, StringComparison.OrdinalIgnoreCase) ?? false) ||
                        (c.Authors?.Contains(searchText, StringComparison.OrdinalIgnoreCase) ?? false))
            .ToList();
    }

    public async Task<int> SaveComicAsync(Comic comic)
    {
        var db = await GetDatabaseAsync();
        if (comic.Id != 0)
        {
            return await db.UpdateAsync(comic);
        }
        else
        {
            return await db.InsertAsync(comic);
        }
    }

    public async Task<int> DeleteComicAsync(Comic comic)
    {
        var db = await GetDatabaseAsync();
        await db.ExecuteAsync("DELETE FROM PanelFix WHERE ComicId = ?", comic.Id);
        await db.ExecuteAsync("DELETE FROM PageTypeFix WHERE ComicId = ?", comic.Id);
        // A change the server doesn't know yet is still sent, it needs the book for that
        await db.ExecuteAsync(
            "UPDATE PageBookmark SET (ServerId, BookId) = (SELECT ServerId, RemoteBookId FROM Comic WHERE Id = ComicId AND Source = ?) WHERE ComicId = ? AND State = ?",
            (int)ComicSource.Server, comic.Id, (int)PageBookmarkState.Pending);
        await db.ExecuteAsync("DELETE FROM PageBookmark WHERE ComicId = ? AND (ServerId IS NULL OR BookId IS NULL)", comic.Id);
        // The reading history keeps what was read of it
        await db.ExecuteAsync("DELETE FROM ReadingMark WHERE TargetKey = ?", ReadingTarget.LocalComic(comic.Id).Key);
        await db.ExecuteAsync("DELETE FROM ComicBarcode WHERE ComicId = ?", comic.Id);
        await db.ExecuteAsync("DELETE FROM ComicLookup WHERE ComicId = ?", comic.Id);
        await db.ExecuteAsync("DELETE FROM StoredComicInfo WHERE ComicId = ?", comic.Id);
        return await db.DeleteAsync(comic);
    }

    public async Task<EpubConversionState?> GetEpubConversionStateAsync(int comicId)
    {
        var db = await GetDatabaseAsync();
        return await db.Table<EpubConversionState>().FirstOrDefaultAsync(state => state.ComicId == comicId);
    }

    public async Task<int> SaveEpubConversionStateAsync(EpubConversionState state)
    {
        var db = await GetDatabaseAsync();
        return await db.InsertOrReplaceAsync(state);
    }

    public async Task<int> DeleteEpubConversionStateAsync(int comicId)
    {
        var db = await GetDatabaseAsync();
        return await db.DeleteAsync<EpubConversionState>(comicId);
    }

    public async Task<List<EpubConversionState>> GetIncompleteEpubConversionStatesAsync()
    {
        var db = await GetDatabaseAsync();
        return await db.Table<EpubConversionState>()
            .Where(state => state.Status != EpubConversionStatus.Completed)
            .ToListAsync();
    }

    /// <param name="readHere">The comic was read on this device (not synced, not marked by hand): it goes into the reading history</param>
    public async Task UpdateReadingProgressAsync(int comicId, int currentPage, bool isCompleted, DateTime? lastModified = null, bool readHere = false)
    {
        var comic = await GetComicAsync(comicId);
        if (comic is not null)
        {
            if (readHere && (comic.CurrentPage != currentPage || comic.IsCompleted != isCompleted))
            {
                await RecordReadingAsync(comic, currentPage, isCompleted, lastModified ?? DateTime.UtcNow);
            }

            if (comic.CurrentPage != currentPage || comic.IsCompleted != isCompleted)
            {
                comic.CurrentPage = currentPage;
                comic.IsCompleted = isCompleted;
                comic.ReadProgressLastModified = lastModified ?? DateTime.UtcNow;
            }

            // Only update LastReadDate if this is a real read action (not a sync from an older state)
            if (lastModified == null || (comic.LastReadDate ?? DateTime.MinValue) < lastModified)
            {
                comic.LastReadDate = lastModified ?? DateTime.UtcNow;
            }

            // Only the progress: saving the whole comic would undo what was stored since it was read above, e.g. by
            // ReplaceComicFileAsync
            var db = await GetDatabaseAsync();
            await db.ExecuteAsync(
                "UPDATE Comic SET CurrentPage = ?, IsCompleted = ?, ReadProgressLastModified = ?, LastReadDate = ? WHERE Id = ?",
                comic.CurrentPage, comic.IsCompleted, comic.ReadProgressLastModified, comic.LastReadDate, comic.Id);
        }
    }

    public async Task ToggleReadStatusAsync(int comicId)
    {
        var comic = await GetComicAsync(comicId);
        if (comic is not null)
        {
            comic.IsCompleted = !comic.IsCompleted;
            // If marking as not read, also reset progress
            if (!comic.IsCompleted)
            {
                comic.CurrentPage = 0;
                comic.LastReadDate = null;
            }
            comic.ReadProgressLastModified = DateTime.UtcNow;
            await SaveComicAsync(comic);
        }
    }

    public async Task<List<Comic>> GetFavoriteComicsAsync()
    {
        var db = await GetDatabaseAsync();
        return await db.Table<Comic>()
            .Where(c => c.IsFavorite)
            .ToListAsync();
    }

    public async Task ToggleFavoriteAsync(int comicId)
    {
        var comic = await GetComicAsync(comicId);
        if (comic is not null)
        {
            comic.IsFavorite = !comic.IsFavorite;
            await SaveComicAsync(comic);
        }
    }

    /// <summary>
    /// Stores what is known about the file of a downloaded Komga book on the server, without touching the rest of the
    /// comic (the reader may be saving the reading progress at the same time)
    /// </summary>
    public async Task UpdateRemoteFileStateAsync(Comic comic)
    {
        var db = await GetDatabaseAsync();
        await db.ExecuteAsync(
            "UPDATE Comic SET RemoteFileHash = ?, RemoteFileSize = ?, RemoteFileLastModified = ?, RemoteFileReplaced = ? WHERE Id = ?",
            comic.RemoteFileHash, comic.RemoteFileSize, comic.RemoteFileLastModified, comic.RemoteFileReplaced, comic.Id);
    }

    /// <summary>
    /// The local comics whose pages still need a barcode search: never searched, or nothing found by an older reader
    /// (<paramref name="readerVersion"/>). Newest first, so a comic just imported comes before an old library.
    /// </summary>
    public async Task<List<Comic>> GetComicsWithoutBarcodeSearchAsync(int readerVersion, int limit)
    {
        var db = await GetDatabaseAsync();
        return await db.QueryAsync<Comic>(
            "SELECT c.* FROM Comic c LEFT JOIN ComicBarcode b ON b.ComicId = c.Id " +
            "WHERE c.Source = ? AND (b.ComicId IS NULL OR (b.Code IS NULL AND NOT b.FromComicInfo AND b.Version < ?)) " +
            "ORDER BY c.Id DESC LIMIT ?",
            (int)ComicSource.Local, readerVersion, limit);
    }

    /// <summary>
    /// The local comics whose barcode search found nothing and whose text was not searched, or by an older version. Newest first.
    /// </summary>
    public async Task<List<Comic>> GetComicsWithoutTextSearchAsync(int version, int limit)
    {
        var db = await GetDatabaseAsync();
        return await db.QueryAsync<Comic>(
            "SELECT c.* FROM Comic c JOIN ComicBarcode b ON b.ComicId = c.Id " +
            "WHERE c.Source = ? AND b.Code IS NULL AND NOT b.FromComicInfo AND b.TextVersion < ? AND c.Format <> ? " +
            "ORDER BY c.Id DESC LIMIT ?",
            (int)ComicSource.Local, version, (int)ComicFormat.Epub, limit);
    }

    public async Task<ComicBarcode?> GetComicBarcodeAsync(int comicId)
    {
        var db = await GetDatabaseAsync();
        return await db.FindAsync<ComicBarcode>(comicId);
    }

    public async Task SaveComicBarcodeAsync(ComicBarcode barcode)
    {
        var db = await GetDatabaseAsync();
        await db.InsertOrReplaceAsync(barcode);
    }

    /// <summary>The barcodes found in local comics, the newest comic first</summary>
    public async Task<List<ComicBarcode>> GetLocalComicBarcodesAsync()
    {
        var db = await GetDatabaseAsync();
        return await db.QueryAsync<ComicBarcode>(
            "SELECT b.* FROM ComicBarcode b JOIN Comic c ON c.Id = b.ComicId WHERE c.Source = ? AND b.Code IS NOT NULL ORDER BY b.ComicId DESC",
            (int)ComicSource.Local);
    }

    /// <summary>The ComicInfo.xml kept for a comic whose file cannot take it, null when there is none</summary>
    public async Task<string?> GetStoredComicInfoAsync(int comicId)
    {
        var db = await GetDatabaseAsync();
        return (await db.FindAsync<StoredComicInfo>(comicId))?.Xml;
    }

    /// <summary>Keeps the ComicInfo.xml of a comic whose file cannot take it; null removes it</summary>
    public async Task SaveStoredComicInfoAsync(int comicId, string? xml)
    {
        var db = await GetDatabaseAsync();
        if (xml is null)
        {
            await db.ExecuteAsync("DELETE FROM StoredComicInfo WHERE ComicId = ?", comicId);
        }
        else
        {
            await db.InsertOrReplaceAsync(new StoredComicInfo { ComicId = comicId, Xml = xml });
        }
    }

    public async Task<ComicLookup?> GetComicLookupAsync(int comicId)
    {
        var db = await GetDatabaseAsync();
        return await db.FindAsync<ComicLookup>(comicId);
    }

    /// <summary>Every catalogue lookup, without the details found (<see cref="ComicLookup.Record"/>)</summary>
    public async Task<List<ComicLookup>> GetComicLookupsAsync()
    {
        var db = await GetDatabaseAsync();
        return await db.QueryAsync<ComicLookup>("SELECT ComicId, Code, Result, Attempts, LookedUpUtcTicks FROM ComicLookup");
    }

    public async Task SaveComicLookupAsync(ComicLookup lookup)
    {
        var db = await GetDatabaseAsync();
        await db.InsertOrReplaceAsync(lookup);
    }

    /// <summary>
    /// Fills details of a comic, without touching the rest of it (the reader may be saving the progress at the same time) and only
    /// where they are still as in <paramref name="comic"/>: a value the user entered meanwhile stays
    /// </summary>
    public async Task FillComicDetailsAsync(Comic comic, ComicDetailsFill fill)
    {
        var db = await GetDatabaseAsync();
        await db.ExecuteAsync(
            "UPDATE Comic SET Title = CASE WHEN Title = ? THEN COALESCE(?, Title) ELSE Title END, " +
            "SeriesName = COALESCE(NULLIF(SeriesName, ''), ?), Number = COALESCE(Number, ?), Summary = COALESCE(NULLIF(Summary, ''), ?), " +
            "Publisher = COALESCE(NULLIF(Publisher, ''), ?), Authors = COALESCE(NULLIF(Authors, ''), ?), ReleaseDate = COALESCE(ReleaseDate, ?) WHERE Id = ?",
            comic.Title, fill.Title, fill.SeriesName, fill.Number, fill.Summary, fill.Publisher, fill.Authors, fill.ReleaseDate, comic.Id);
    }

    public async Task ClearCoverPathAsync(int comicId)
    {
        var db = await GetDatabaseAsync();
        await db.ExecuteAsync("UPDATE Comic SET CoverPath = NULL WHERE Id = ?", comicId);
    }

    public async Task UpdateServerSkippedPagesAsync(Comic comic)
    {
        var db = await GetDatabaseAsync();
        await db.ExecuteAsync("UPDATE Comic SET ServerSkippedPages = ? WHERE Id = ?", comic.ServerSkippedPages, comic.Id);
    }

    public async Task SetGuidedReadingHintAnsweredAsync(int comicId)
    {
        var comic = await GetComicAsync(comicId);
        if (comic is not null && !comic.GuidedReadingHintAnswered)
        {
            comic.GuidedReadingHintAnswered = true;
            await SaveComicAsync(comic);
        }
    }

    #endregion

    #region Read progress queue (sent to the server when it can be reached)

    public async Task<PendingReadProgress?> GetPendingReadProgressAsync(int comicId)
    {
        var db = await GetDatabaseAsync();
        return await db.Table<PendingReadProgress>()
            .FirstOrDefaultAsync(pendingReadProgress => pendingReadProgress.ComicId == comicId);
    }

    /// <summary>
    /// All reading progress which still has to be sent to Komga, oldest first
    /// </summary>
    public async Task<List<PendingReadProgress>> GetAllPendingReadProgressAsync()
    {
        var db = await GetDatabaseAsync();
        return await db.Table<PendingReadProgress>()
            .OrderBy(pendingReadProgress => pendingReadProgress.UpdatedAtUtc)
            .ToListAsync();
    }

    public async Task<int> SavePendingReadProgressAsync(int comicId, string bookId, int? serverId, int page, bool isCompleted, DateTime readProgressLastModifiedUtc)
    {
        if (comicId <= 0 || string.IsNullOrWhiteSpace(bookId))
        {
            return 0;
        }

        var db = await GetDatabaseAsync();
        return await db.InsertOrReplaceAsync(new PendingReadProgress
        {
            ComicId = comicId,
            BookId = bookId,
            ServerId = serverId,
            Page = page,
            IsCompleted = isCompleted,
            ReadProgressLastModifiedUtc = readProgressLastModifiedUtc.ToUniversalTime(),
            UpdatedAtUtc = DateTime.UtcNow
        });
    }

    public async Task<int> DeletePendingReadProgressAsync(int comicId)
    {
        if (comicId <= 0)
        {
            return 0;
        }

        var db = await GetDatabaseAsync();
        return await db.DeleteAsync<PendingReadProgress>(comicId);
    }

    /// <summary>
    /// A Komga server was deleted: its downloaded comics stay in the library as local comics of no server (they are
    /// no longer synced), the progress and downloads still queued for it are dropped.
    /// </summary>
    /// <returns>The number of comics which belonged to the server</returns>
    public async Task<int> DetachServerAsync(int serverId)
    {
        var db = await GetDatabaseAsync();
        var comics = await db.ExecuteAsync("UPDATE Comic SET ServerId = NULL WHERE ServerId = ?", serverId);
        await db.ExecuteAsync("DELETE FROM PendingReadProgress WHERE ServerId = ?", serverId);
        await db.ExecuteAsync("DELETE FROM PendingDownload WHERE ServerId = ?", serverId);
        await db.ExecuteAsync("DELETE FROM DismissedDownload WHERE ServerId = ?", serverId);
        await db.ExecuteAsync("DELETE FROM StripWolfSyncState WHERE ServerId = ?", serverId);
        await db.ExecuteAsync("DELETE FROM PageBookmark WHERE ServerId = ?", serverId);
        await db.ExecuteAsync("DELETE FROM ReadingMark WHERE ServerId = ?", serverId);
        await db.ExecuteAsync("UPDATE ReadingSession SET ServerId = NULL, BookId = NULL WHERE ServerId = ?", serverId);
        await db.ExecuteAsync("DELETE FROM StripWolfCatalogueState WHERE ServerId = ?", serverId);
        await db.ExecuteAsync($"DELETE FROM {CatalogueSeriesTable} WHERE ServerId = ?", serverId);
        await db.ExecuteAsync($"DELETE FROM {CatalogueBookTable} WHERE ServerId = ?", serverId);
        return comics;
    }

    #endregion

    #region StripWolf Server sync cursor

    public async Task<StripWolfSyncState?> GetStripWolfSyncStateAsync(int serverId)
    {
        var db = await GetDatabaseAsync();
        return await db.Table<StripWolfSyncState>().FirstOrDefaultAsync(state => state.ServerId == serverId);
    }

    public async Task SaveStripWolfSyncStateAsync(int serverId, string serverKey, long cursor)
    {
        var db = await GetDatabaseAsync();
        await db.InsertOrReplaceAsync(new StripWolfSyncState
        {
            ServerId = serverId,
            ServerKey = serverKey,
            Cursor = cursor,
            UpdatedAtUtc = DateTime.UtcNow
        });
    }

    public async Task DeleteStripWolfSyncStateAsync(int serverId)
    {
        var db = await GetDatabaseAsync();
        await db.DeleteAsync<StripWolfSyncState>(serverId);
    }

    #endregion

    #region StripWolf Server catalogue

    private const string CatalogueSeriesTable = "StripWolfCatalogueSeries";
    private const string CatalogueBookTable = "StripWolfCatalogueBook";

    private static async Task CreateCatalogueTablesAsync(SQLiteAsyncConnection db)
    {
        await db.CreateTableAsync<StripWolfCatalogueState>();
        await db.ExecuteAsync($"""
            CREATE TABLE IF NOT EXISTS {CatalogueSeriesTable} (
                ServerId INTEGER NOT NULL, Id TEXT NOT NULL, LibraryId TEXT NOT NULL, TitleFold TEXT NOT NULL, SortKey TEXT NOT NULL,
                SearchText TEXT NOT NULL, Deleted INTEGER NOT NULL, CreatedTicks INTEGER NOT NULL, ModifiedTicks INTEGER NOT NULL,
                Pass INTEGER NOT NULL, Json TEXT NOT NULL, PRIMARY KEY (ServerId, Id))
            """);
        await db.ExecuteAsync($"""
            CREATE TABLE IF NOT EXISTS {CatalogueBookTable} (
                ServerId INTEGER NOT NULL, Id TEXT NOT NULL, SeriesId TEXT NOT NULL, LibraryId TEXT NOT NULL, TitleFold TEXT NOT NULL,
                SortKey TEXT NOT NULL, NumberSort REAL NOT NULL, SearchText TEXT NOT NULL, Deleted INTEGER NOT NULL, InProgress INTEGER NOT NULL,
                ReadTicks INTEGER NOT NULL, CreatedTicks INTEGER NOT NULL, ModifiedTicks INTEGER NOT NULL, Pass INTEGER NOT NULL,
                Json TEXT NOT NULL, PRIMARY KEY (ServerId, Id))
            """);
        await db.ExecuteAsync($"CREATE INDEX IF NOT EXISTS IX_{CatalogueSeriesTable}_Library ON {CatalogueSeriesTable}(ServerId, LibraryId, SortKey)");
        await db.ExecuteAsync($"CREATE INDEX IF NOT EXISTS IX_{CatalogueBookTable}_Series ON {CatalogueBookTable}(ServerId, SeriesId, NumberSort)");
        await db.ExecuteAsync($"CREATE INDEX IF NOT EXISTS IX_{CatalogueBookTable}_Reading ON {CatalogueBookTable}(ServerId, InProgress, ReadTicks)");
    }

    public async Task<StripWolfCatalogueState?> GetStripWolfCatalogueStateAsync(int serverId)
    {
        var db = await GetDatabaseAsync();
        return await db.Table<StripWolfCatalogueState>().FirstOrDefaultAsync(state => state.ServerId == serverId);
    }

    public async Task SaveStripWolfCatalogueStateAsync(StripWolfCatalogueState state)
    {
        var db = await GetDatabaseAsync();
        state.UpdatedAtUtc = DateTime.UtcNow;
        await db.InsertOrReplaceAsync(state);
    }

    /// <summary>
    /// Removes the local catalogue of a server (its rows and its state)
    /// </summary>
    public async Task DeleteStripWolfCatalogueAsync(int serverId)
    {
        var db = await GetDatabaseAsync();
        await db.RunInTransactionAsync(connection =>
        {
            connection.Execute($"DELETE FROM {CatalogueSeriesTable} WHERE ServerId = ?", serverId);
            connection.Execute($"DELETE FROM {CatalogueBookTable} WHERE ServerId = ?", serverId);
            connection.Execute("DELETE FROM StripWolfCatalogueState WHERE ServerId = ?", serverId);
        });
    }

    /// <summary>
    /// Applies one page of the sync to the local catalogue in one transaction, together with the state it leads to: upserts
    /// first, then the deletions; with <paramref name="removeOlderPasses"/> (the last page of a full pass) the rows an
    /// older pass wrote and this one didn't are removed too.
    /// </summary>
    public async Task ApplyStripWolfCatalogueAsync(
        StripWolfCatalogueState state,
        IReadOnlyCollection<StripWolfCatalogueItem> series,
        IReadOnlyCollection<StripWolfCatalogueItem> books,
        IReadOnlyCollection<string> deletedSeries,
        IReadOnlyCollection<string> deletedBooks,
        bool removeOlderPasses = false)
    {
        var db = await GetDatabaseAsync();
        state.UpdatedAtUtc = DateTime.UtcNow;
        await db.RunInTransactionAsync(connection =>
        {
            var serverId = state.ServerId;
            var pass = state.Generation;
            foreach (var item in series)
            {
                connection.Execute(
                    $"INSERT OR REPLACE INTO {CatalogueSeriesTable} (ServerId, Id, LibraryId, TitleFold, SortKey, SearchText, Deleted, CreatedTicks, ModifiedTicks, Pass, Json) VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)",
                    serverId, item.Id, item.LibraryId, item.TitleFold, item.SortKey, item.SearchText, item.Deleted, item.CreatedTicks, item.ModifiedTicks, pass, item.Json);
            }

            foreach (var item in books)
            {
                connection.Execute(
                    $"INSERT OR REPLACE INTO {CatalogueBookTable} (ServerId, Id, SeriesId, LibraryId, TitleFold, SortKey, NumberSort, SearchText, Deleted, InProgress, ReadTicks, CreatedTicks, ModifiedTicks, Pass, Json) VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)",
                    serverId, item.Id, item.ParentId, item.LibraryId, item.TitleFold, item.SortKey, item.NumberSort, item.SearchText, item.Deleted, item.InProgress, item.ReadTicks, item.CreatedTicks, item.ModifiedTicks, pass, item.Json);
            }

            foreach (var id in deletedSeries)
            {
                connection.Execute($"DELETE FROM {CatalogueSeriesTable} WHERE ServerId = ? AND Id = ?", serverId, id);
                connection.Execute($"DELETE FROM {CatalogueBookTable} WHERE ServerId = ? AND SeriesId = ?", serverId, id);
            }

            foreach (var id in deletedBooks)
            {
                connection.Execute($"DELETE FROM {CatalogueBookTable} WHERE ServerId = ? AND Id = ?", serverId, id);
            }

            if (removeOlderPasses)
            {
                connection.Execute($"DELETE FROM {CatalogueSeriesTable} WHERE ServerId = ? AND Pass < ?", serverId, pass);
                connection.Execute($"DELETE FROM {CatalogueBookTable} WHERE ServerId = ? AND Pass < ?", serverId, pass);
            }

            connection.InsertOrReplace(state);
        });
    }

    public async Task<int> CountStripWolfCatalogueBooksAsync(int serverId)
    {
        var db = await GetDatabaseAsync();
        return await db.ExecuteScalarAsync<int>($"SELECT COUNT(*) FROM {CatalogueBookTable} WHERE ServerId = ? AND Deleted = 0", serverId);
    }

    public async Task<int> CountStripWolfCatalogueSeriesAsync(int serverId)
    {
        var db = await GetDatabaseAsync();
        return await db.ExecuteScalarAsync<int>($"SELECT COUNT(*) FROM {CatalogueSeriesTable} WHERE ServerId = ? AND Deleted = 0", serverId);
    }

    /// <summary>
    /// The stored JSON of one series, null when the catalogue doesn't have it
    /// </summary>
    public async Task<string?> GetStripWolfCatalogueSeriesAsync(int serverId, string seriesId)
    {
        var db = await GetDatabaseAsync();
        var rows = await db.QueryAsync<StripWolfCatalogueRow>($"SELECT Json FROM {CatalogueSeriesTable} WHERE ServerId = ? AND Id = ?", serverId, seriesId);
        return rows.Count > 0 ? rows[0].Json : null;
    }

    public async Task<string?> GetStripWolfCatalogueBookAsync(int serverId, string bookId)
    {
        var db = await GetDatabaseAsync();
        var rows = await db.QueryAsync<StripWolfCatalogueRow>($"SELECT Json FROM {CatalogueBookTable} WHERE ServerId = ? AND Id = ?", serverId, bookId);
        return rows.Count > 0 ? rows[0].Json : null;
    }

    /// <summary>
    /// Series of the catalogue sorted by their sort title, optionally of one library and starting with a letter
    /// (<paramref name="titlePrefix"/> folded, e.g. "a"; "0-9" for any digit)
    /// </summary>
    public async Task<List<string>> GetStripWolfCatalogueSeriesPageAsync(int serverId, string? libraryId, string? titlePrefix, int offset, int limit)
    {
        var db = await GetDatabaseAsync();
        var sql = new System.Text.StringBuilder($"SELECT Json FROM {CatalogueSeriesTable} WHERE ServerId = ? AND Deleted = 0");
        var parameters = new List<object> { serverId };
        if (!string.IsNullOrEmpty(libraryId))
        {
            sql.Append(" AND LibraryId = ?");
            parameters.Add(libraryId);
        }

        if (titlePrefix == "0-9")
        {
            sql.Append(" AND substr(TitleFold, 1, 1) BETWEEN '0' AND '9'");
        }
        else if (!string.IsNullOrEmpty(titlePrefix))
        {
            sql.Append(@" AND TitleFold LIKE ? ESCAPE '\'");
            parameters.Add(EscapeLike(titlePrefix) + "%");
        }

        sql.Append(" ORDER BY SortKey, Id LIMIT ? OFFSET ?");
        parameters.Add(limit);
        parameters.Add(offset);
        var rows = await db.QueryAsync<StripWolfCatalogueRow>(sql.ToString(), parameters.ToArray());
        return rows.Select(row => row.Json).ToList();
    }

    /// <summary>
    /// The (not deleted) books of a series, by number
    /// </summary>
    public async Task<List<string>> GetStripWolfCatalogueBooksOfSeriesAsync(int serverId, string seriesId)
    {
        var db = await GetDatabaseAsync();
        var rows = await db.QueryAsync<StripWolfCatalogueRow>(
            $"SELECT Json FROM {CatalogueBookTable} WHERE ServerId = ? AND SeriesId = ? AND Deleted = 0 ORDER BY NumberSort, Id", serverId, seriesId);
        return rows.Select(row => row.Json).ToList();
    }

    /// <summary>
    /// Series or books whose search text holds every one of the (folded) words
    /// </summary>
    public async Task<List<string>> SearchStripWolfCatalogueAsync(int serverId, bool books, IReadOnlyList<string> words, int limit)
    {
        var db = await GetDatabaseAsync();
        var table = books ? CatalogueBookTable : CatalogueSeriesTable;
        var sql = new System.Text.StringBuilder($"SELECT Json FROM {table} WHERE ServerId = ? AND Deleted = 0");
        var parameters = new List<object> { serverId };
        foreach (var word in words)
        {
            sql.Append(@" AND SearchText LIKE ? ESCAPE '\'");
            parameters.Add("%" + EscapeLike(word) + "%");
        }

        sql.Append(books ? " ORDER BY SortKey, NumberSort, Id" : " ORDER BY SortKey, Id");
        sql.Append(" LIMIT ?");
        parameters.Add(limit);
        var rows = await db.QueryAsync<StripWolfCatalogueRow>(sql.ToString(), parameters.ToArray());
        return rows.Select(row => row.Json).ToList();
    }

    /// <summary>
    /// The books being read (started, not finished), the last read first
    /// </summary>
    public async Task<List<string>> GetStripWolfCatalogueBooksInProgressAsync(int serverId, int limit)
    {
        var db = await GetDatabaseAsync();
        var rows = await db.QueryAsync<StripWolfCatalogueRow>(
            $"SELECT Json FROM {CatalogueBookTable} WHERE ServerId = ? AND InProgress = 1 AND Deleted = 0 ORDER BY ReadTicks DESC, Id LIMIT ?", serverId, limit);
        return rows.Select(row => row.Json).ToList();
    }

    /// <summary>
    /// The newest books (by <c>created</c>) or the last changed series (by <c>lastModified</c>), as the server's
    /// <c>books/latest</c> and <c>series/latest</c> sort them
    /// </summary>
    public async Task<List<string>> GetStripWolfCatalogueLatestAsync(int serverId, bool books, int limit)
    {
        var db = await GetDatabaseAsync();
        var sql = books
            ? $"SELECT Json FROM {CatalogueBookTable} WHERE ServerId = ? AND Deleted = 0 ORDER BY CreatedTicks DESC, Id LIMIT ?"
            : $"SELECT Json FROM {CatalogueSeriesTable} WHERE ServerId = ? AND Deleted = 0 ORDER BY ModifiedTicks DESC, Id LIMIT ?";
        var rows = await db.QueryAsync<StripWolfCatalogueRow>(sql, serverId, limit);
        return rows.Select(row => row.Json).ToList();
    }

    private static string EscapeLike(string value)
    {
        return value.Replace(@"\", @"\\", StringComparison.Ordinal)
            .Replace("%", @"\%", StringComparison.Ordinal)
            .Replace("_", @"\_", StringComparison.Ordinal);
    }

    #endregion

    #region Download queue

    public async Task<List<PendingDownload>> GetPendingDownloadsAsync()
    {
        var db = await GetDatabaseAsync();
        var pendingDownloads = await db.Table<PendingDownload>()
            .Where(pendingDownload => pendingDownload.BookId != null && pendingDownload.BookId != string.Empty)
            .ToListAsync();

        return pendingDownloads
            .Where(pendingDownload => !string.IsNullOrWhiteSpace(pendingDownload.BookId))
            .ToList();
    }

    public async Task<List<string>> GetPendingDownloadBookIdsAsync()
    {
        var pendingDownloads = await GetPendingDownloadsAsync();
        return pendingDownloads
            .Select(pendingDownload => pendingDownload.BookId)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public async Task<int> SavePendingDownloadAsync(string bookId, int? serverId = null)
    {
        if (string.IsNullOrWhiteSpace(bookId))
        {
            return 0;
        }

        var db = await GetDatabaseAsync();
        return await db.InsertOrReplaceAsync(new PendingDownload
        {
            BookId = bookId,
            ServerId = serverId,
            UpdatedAtUtc = DateTime.UtcNow
        });
    }

    public async Task<int> DeletePendingDownloadAsync(string bookId)
    {
        if (string.IsNullOrWhiteSpace(bookId))
        {
            return 0;
        }

        var db = await GetDatabaseAsync();
        return await db.DeleteAsync<PendingDownload>(bookId);
    }

    /// <summary>
    /// The ids of the books of a server which are not downloaded automatically (see <see cref="DismissedDownload"/>)
    /// </summary>
    public async Task<HashSet<string>> GetDismissedDownloadsAsync(int serverId)
    {
        var db = await GetDatabaseAsync();
        var dismissed = await db.Table<DismissedDownload>().Where(download => download.ServerId == serverId).ToListAsync();
        return dismissed.Select(download => download.BookId).ToHashSet(StringComparer.Ordinal);
    }

    public async Task SaveDismissedDownloadAsync(int serverId, string bookId)
    {
        var db = await GetDatabaseAsync();
        await db.InsertOrReplaceAsync(new DismissedDownload { Key = DismissedDownload.GetKey(serverId, bookId), ServerId = serverId, BookId = bookId });
    }

    public async Task DeleteDismissedDownloadAsync(int serverId, string bookId)
    {
        var db = await GetDatabaseAsync();
        await db.DeleteAsync<DismissedDownload>(DismissedDownload.GetKey(serverId, bookId));
    }

    public async Task ReplacePendingDownloadsAsync(IEnumerable<PendingDownload> pendingDownloads)
    {
        var normalizedPendingDownloads = pendingDownloads
            .Where(pendingDownload => !string.IsNullOrWhiteSpace(pendingDownload.BookId))
            .GroupBy(pendingDownload => pendingDownload.BookId, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.Last())
            .ToList();

        var db = await GetDatabaseAsync();
        await db.RunInTransactionAsync(connection =>
        {
            connection.DeleteAll<PendingDownload>();
            var now = DateTime.UtcNow;
            foreach (var pendingDownload in normalizedPendingDownloads)
            {
                connection.Insert(new PendingDownload
                {
                    BookId = pendingDownload.BookId,
                    ServerId = pendingDownload.ServerId,
                    UpdatedAtUtc = now
                });
            }
        });
    }

    #endregion

    #region Server-neutral schema

    /// <summary>
    /// <c>PRAGMA user_version</c> from which on the schema has server-neutral names (no Komga in table or column names) and
    /// the local catalogue of a StripWolf Server stores the server's own types
    /// </summary>
    internal const int NeutralSchemaVersion = 1;

    /// <summary>
    /// Old column of <see cref="Comic"/> and its new, server-neutral name: a comic can come from Komga or from a StripWolf Server
    /// </summary>
    private static readonly (string Old, string New)[] RenamedComicColumns =
    [
        ("KomgaId", nameof(Comic.RemoteBookId)),
        ("KomgaHash", nameof(Comic.RemoteFileHash)),
        ("KomgaSeriesId", nameof(Comic.RemoteSeriesId)),
        ("KomgaServerId", nameof(Comic.ServerId)),
        ("KomgaFileSize", nameof(Comic.RemoteFileSize)),
        ("KomgaFileLastModified", nameof(Comic.RemoteFileLastModified)),
        ("KomgaFileReplaced", nameof(Comic.RemoteFileReplaced)),
        ("KomgaSyncState", nameof(Comic.SyncState)),
        // Only in very old databases, emptied by MigrateKomgaSyncStatusAsync
        ("KomgaSyncStatus", LegacySyncStatusColumn)
    ];

    /// <summary>
    /// The sync status as English text of very old versions (was KomgaSyncStatus): not mapped, read once by MigrateKomgaSyncStatusAsync
    /// </summary>
    internal const string LegacySyncStatusColumn = "LegacySyncStatus";

    private static readonly (string Old, string New)[] RenamedTables =
    [
        ("KomgaPendingReadProgress", nameof(PendingReadProgress)),
        ("KomgaPendingDownload", nameof(PendingDownload))
    ];

    /// <summary>
    /// Indexes of the old names. SQLite moves an index along with a renamed column or table but keeps its name, and sqlite-net
    /// creates its own under the new name, so the old ones would be kept twice.
    /// </summary>
    private static readonly string[] ObsoleteIndexes =
    [
        "IX_Comic_KomgaId", "IX_Comic_KomgaHash", "Comic_KomgaId", "Comic_KomgaHash", "Comic_KomgaSeriesId", "Comic_KomgaServerId",
        "KomgaPendingReadProgress_BookId", "KomgaPendingReadProgress_ServerId", "KomgaPendingDownload_ServerId"
    ];

    /// <summary>
    /// Renames the Komga tables and columns of an existing database in place, so every comic keeps its server, ids, file state and
    /// sync state, and the queued read progress and downloads are kept. Does nothing on a new or already renamed database. All in one
    /// transaction: a failure leaves the database as it was.
    /// </summary>
    internal static async Task RenameKomgaSchemaAsync(SQLiteAsyncConnection database)
    {
        await database.RunInTransactionAsync(connection =>
        {
            var comicColumns = connection.GetTableInfo(nameof(Comic)).Select(column => column.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var (oldName, newName) in RenamedComicColumns)
            {
                if (comicColumns.Contains(oldName) && !comicColumns.Contains(newName))
                {
                    connection.Execute($"ALTER TABLE Comic RENAME COLUMN {oldName} TO {newName}");
                }
            }

            foreach (var (oldName, newName) in RenamedTables)
            {
                if (TableExists(connection, oldName) && !TableExists(connection, newName))
                {
                    connection.Execute($"ALTER TABLE {oldName} RENAME TO {newName}");
                }
            }

            foreach (var index in ObsoleteIndexes)
            {
                connection.Execute($"DROP INDEX IF EXISTS {index}");
            }
        });
    }

    private static bool TableExists(SQLiteConnection connection, string table)
    {
        return connection.ExecuteScalar<int>("SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = ?", table) > 0;
    }

    /// <summary>
    /// The local catalogues held the series and books as the app's Komga models, now they hold the StripWolf Server's own types.
    /// A catalogue is only a copy of the server: it is dropped and filled again by the next sync (a full pass).
    /// </summary>
    private static async Task DropStripWolfCatalogueContentAsync(SQLiteAsyncConnection database)
    {
        await database.RunInTransactionAsync(connection =>
        {
            connection.Execute($"DELETE FROM {CatalogueSeriesTable}");
            connection.Execute($"DELETE FROM {CatalogueBookTable}");
            connection.Execute("DELETE FROM StripWolfCatalogueState");
        });
    }

    #endregion

    #region Usage Stats

    /// <summary>
    /// The Komga sync status used to be stored as English text (KomgaSyncStatus, renamed to LegacySyncStatus), it is now a SyncState code
    /// which the UI shows localized. Map the old texts once (they were a fixed set, nothing is lost) and clear them,
    /// so this does nothing on the next start. The old column stays, SQLite can't drop columns on all platforms.
    /// </summary>
    internal static async Task MigrateKomgaSyncStatusAsync(SQLiteAsyncConnection database)
    {
        try
        {
            var columns = await database.GetTableInfoAsync(nameof(Comic));
            if (!columns.Any(c => string.Equals(c.Name, LegacySyncStatusColumn, StringComparison.OrdinalIgnoreCase)))
            {
                return;
            }

            await database.ExecuteAsync(
                $"UPDATE Comic SET SyncState = CASE {LegacySyncStatusColumn} " +
                $"WHEN 'Pending sync' THEN {(int)RemoteSyncState.Pending} " +
                $"WHEN 'Synced to Komga' THEN {(int)RemoteSyncState.Synced} " +
                $"WHEN 'Updated from Komga' THEN {(int)RemoteSyncState.UpdatedFromServer} " +
                $"WHEN 'In sync' THEN {(int)RemoteSyncState.InSync} " +
                $"WHEN 'Server not found' THEN {(int)RemoteSyncState.ServerNotFound} " +
                $"WHEN 'Network error' THEN {(int)RemoteSyncState.NetworkError} " +
                $"WHEN 'Sync failed' THEN {(int)RemoteSyncState.Failed} " +
                $"ELSE SyncState END, {LegacySyncStatusColumn} = NULL " +
                $"WHERE {LegacySyncStatusColumn} IS NOT NULL");
        }
        catch (Exception ex)
        {
            // Only a status text, not important enough to block the database initialization
            System.Diagnostics.Debug.WriteLine($"DatabaseService: Failed to migrate the Komga sync status: {ex.Message}");
        }
    }

    /// <summary>
    /// The old UsageStats table had a row per event (including every page turn) and grew forever,
    /// only the number of rows per metric was used. Fold it into the UsageCounter table once and drop it.
    /// </summary>
    private static async Task MigrateUsageStatsAsync(SQLiteAsyncConnection database)
    {
        try
        {
            var oldTableCount = await database.ExecuteScalarAsync<int>(
                "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'UsageStats'");
            if (oldTableCount == 0)
            {
                return;
            }

            // INSERT OR IGNORE: if the app is killed between these statements, a rerun can't count twice
            await database.ExecuteAsync(
                $"INSERT OR IGNORE INTO {UsageCounter.TableName} (Metric, Amount) " +
                "SELECT Metric, COUNT(*) FROM UsageStats WHERE Metric IS NOT NULL GROUP BY Metric");
            await database.ExecuteAsync("DROP TABLE UsageStats");
        }
        catch (Exception ex)
        {
            // Statistics are not important enough to block the database initialization
            System.Diagnostics.Debug.WriteLine($"DatabaseService: Failed to migrate usage stats: {ex.Message}");
        }
    }

    /// <summary>
    /// Add amount to the counter of the specified metric
    /// </summary>
    public async Task IncrementUsageAsync(string metric, long amount = 1)
    {
        if (amount <= 0)
        {
            return;
        }

        try
        {
            var db = await GetDatabaseAsync();
            await db.ExecuteAsync($"INSERT OR IGNORE INTO {UsageCounter.TableName} (Metric, Amount) VALUES (?, 0)", metric);
            await db.ExecuteAsync($"UPDATE {UsageCounter.TableName} SET Amount = Amount + ? WHERE Metric = ?", amount, metric);
        }
        catch
        {
            // Ignore stats errors so they don't crash the app
        }
    }

    public async Task<int> GetUsageCountAsync(string metric)
    {
        try
        {
            var db = await GetDatabaseAsync();
            var amount = await db.ExecuteScalarAsync<long>($"SELECT Amount FROM {UsageCounter.TableName} WHERE Metric = ?", metric);
            return (int)Math.Min(amount, int.MaxValue);
        }
        catch
        {
            return 0;
        }
    }

    #endregion

    #region Bookmarked folder imports

    /// <summary>
    /// Relative paths of all source files of the bookmarked folder which were imported before
    /// </summary>
    public async Task<HashSet<string>> GetImportedBookmarkedFilesAsync(string bookmarkKey)
    {
        var db = await GetDatabaseAsync();
        var imports = await db.Table<BookmarkedFileImport>().Where(i => i.BookmarkKey == bookmarkKey).ToListAsync();
        return imports.Select(i => i.RelativePath).ToHashSet(StringComparer.Ordinal);
    }

    public async Task MarkBookmarkedFileImportedAsync(string bookmarkKey, string relativePath, long? size, DateTimeOffset? modified)
    {
        var db = await GetDatabaseAsync();
        await db.InsertOrReplaceAsync(new BookmarkedFileImport
        {
            Key = BookmarkedFileImport.CreateKey(bookmarkKey, relativePath),
            BookmarkKey = bookmarkKey,
            RelativePath = relativePath,
            Size = size,
            ModifiedUtcTicks = modified?.UtcTicks,
            ImportedUtcTicks = DateTime.UtcNow.Ticks
        });
    }

    #endregion

    #region Panel fixes

    /// <summary>
    /// The panel fixes of a comic, by page index
    /// </summary>
    public async Task<List<PanelFix>> GetPanelFixesAsync(int comicId)
    {
        var db = await GetDatabaseAsync();
        return await db.Table<PanelFix>().Where(fix => fix.ComicId == comicId).ToListAsync();
    }

    public async Task SavePanelFixAsync(PanelFix fix)
    {
        fix.Key = PanelFix.CreateKey(fix.ComicId, fix.PageIndex);
        var db = await GetDatabaseAsync();
        await db.InsertOrReplaceAsync(fix);
    }

    /// <summary>
    /// Stores several fixes in one transaction (marking them saved or sent)
    /// </summary>
    public async Task SavePanelFixesAsync(IReadOnlyCollection<PanelFix> fixes)
    {
        if (fixes.Count == 0)
        {
            return;
        }

        var db = await GetDatabaseAsync();
        await db.RunInTransactionAsync(connection =>
        {
            foreach (var fix in fixes)
            {
                fix.Key = PanelFix.CreateKey(fix.ComicId, fix.PageIndex);
                connection.InsertOrReplace(fix);
            }
        });
    }

    public async Task DeletePanelFixAsync(int comicId, int pageIndex)
    {
        var db = await GetDatabaseAsync();
        await db.DeleteAsync<PanelFix>(PanelFix.CreateKey(comicId, pageIndex));
    }

    /// <summary>
    /// The page types a person set for a comic
    /// </summary>
    public async Task<List<PageTypeFix>> GetPageTypeFixesAsync(int comicId)
    {
        var db = await GetDatabaseAsync();
        return await db.Table<PageTypeFix>().Where(fix => fix.ComicId == comicId).ToListAsync();
    }

    public Task SavePageTypeFixAsync(PageTypeFix fix) => SavePageTypeFixesAsync([fix]);

    /// <summary>
    /// Stores several page types in one transaction (marking them saved or sent)
    /// </summary>
    public async Task SavePageTypeFixesAsync(IReadOnlyCollection<PageTypeFix> fixes)
    {
        if (fixes.Count == 0)
        {
            return;
        }

        var db = await GetDatabaseAsync();
        await db.RunInTransactionAsync(connection =>
        {
            foreach (var fix in fixes)
            {
                fix.Key = PanelFix.CreateKey(fix.ComicId, fix.PageIndex);
                connection.InsertOrReplace(fix);
            }
        });
    }

    public async Task DeletePageTypeFixAsync(int comicId, int pageIndex)
    {
        var db = await GetDatabaseAsync();
        await db.DeleteAsync<PageTypeFix>(PanelFix.CreateKey(comicId, pageIndex));
    }

    #endregion

    #region Reading marks and history

    /// <summary>
    /// All marks, with those that are taken away but not yet on their server (<see cref="ReadingMark.Removed"/>)
    /// </summary>
    public async Task<List<ReadingMark>> GetReadingMarksAsync()
    {
        var db = await GetDatabaseAsync();
        return await db.Table<ReadingMark>().ToListAsync();
    }

    /// <summary>
    /// Stores a change. One that is taken away and no server has to know about is deleted.
    /// </summary>
    public async Task SaveReadingMarkAsync(ReadingMark mark)
    {
        var db = await GetDatabaseAsync();
        if (mark is { Removed: true, Pending: false })
        {
            await db.DeleteAsync<ReadingMark>(mark.Key);
        }
        else
        {
            await db.InsertOrReplaceAsync(mark);
        }
    }

    /// <summary>
    /// The changes which still have to be sent to a server, the oldest first
    /// </summary>
    public async Task<List<ReadingMark>> GetPendingReadingMarksAsync(int serverId)
    {
        var db = await GetDatabaseAsync();
        return await db.Table<ReadingMark>().Where(mark => mark.ServerId == serverId && mark.Pending).OrderBy(mark => mark.ChangedUtcTicks).ToListAsync();
    }

    /// <summary>
    /// The server knows these changes. A mark that was changed again meanwhile stays to be sent.
    /// </summary>
    public async Task MarkReadingMarksSentAsync(IReadOnlyCollection<ReadingMark> sent)
    {
        var db = await GetDatabaseAsync();
        await db.RunInTransactionAsync(connection =>
        {
            foreach (var mark in sent)
            {
                connection.Execute(mark.Removed
                    ? "DELETE FROM ReadingMark WHERE Key = ? AND ChangedUtcTicks = ?"
                    : "UPDATE ReadingMark SET Pending = 0 WHERE Key = ? AND ChangedUtcTicks = ?", mark.Key, mark.ChangedUtcTicks);
            }
        });
    }

    /// <summary>
    /// Replaces the synced marks of a server by those it has now. What was changed here and not sent, or changed since the server was asked,
    /// stays.
    /// </summary>
    /// <returns>True when there are other marks now</returns>
    public async Task<bool> ReplaceSyncedReadingMarksAsync(int serverId, IReadOnlyCollection<ReadingMark> marks, DateTime askedAtUtc)
    {
        var db = await GetDatabaseAsync();
        var changed = false;
        await db.RunInTransactionAsync(connection =>
        {
            var local = connection.Table<ReadingMark>().Where(mark => mark.ServerId == serverId).ToDictionary(mark => mark.Key);
            var keys = marks.Select(mark => mark.Key).ToHashSet(StringComparer.Ordinal);
            foreach (var known in local.Values.Where(known => !known.Pending && known.ChangedUtcTicks <= askedAtUtc.Ticks && !keys.Contains(known.Key)))
            {
                connection.Delete(known);
                changed = true;
            }

            foreach (var mark in marks)
            {
                if (local.TryGetValue(mark.Key, out var known) && (known.Pending || known.ChangedUtcTicks == mark.ChangedUtcTicks || known.ChangedUtcTicks > askedAtUtc.Ticks))
                {
                    continue;
                }
                connection.InsertOrReplace(mark);
                changed = true;
            }
        });
        return changed;
    }

    /// <summary>
    /// Reading on after a longer pause than this is a new entry in the history, as on a StripWolf Server
    /// </summary>
    public static readonly TimeSpan ReadingPause = TimeSpan.FromHours(3);

    /// <summary>
    /// The reader went to another page: goes on with the entry of a moment ago, else begins one
    /// </summary>
    private async Task RecordReadingAsync(Comic comic, int pageIndex, bool completed, DateTime timestampUtc)
    {
        var db = await GetDatabaseAsync();
        var last = await db.Table<ReadingSession>().Where(session => session.ComicId == comic.Id).OrderByDescending(session => session.EndedUtcTicks).FirstOrDefaultAsync();
        if (last is not null && timestampUtc.Ticks >= last.EndedUtcTicks && timestampUtc.Ticks - last.EndedUtcTicks <= ReadingPause.Ticks)
        {
            last.EndedUtcTicks = timestampUtc.Ticks;
            last.ToPage = pageIndex + 1;
            last.Completed |= completed;
            await db.UpdateAsync(last);
            return;
        }

        await db.InsertAsync(new ReadingSession
        {
            ComicId = comic.Id,
            ServerId = comic.Source == ComicSource.Server ? comic.ServerId : null,
            BookId = comic.Source == ComicSource.Server ? comic.RemoteBookId : null,
            Title = comic.Title,
            SeriesName = comic.SeriesName,
            StartedUtcTicks = timestampUtc.Ticks,
            EndedUtcTicks = timestampUtc.Ticks,
            FromPage = comic.CurrentPage + 1,
            ToPage = pageIndex + 1,
            Completed = completed
        });
    }

    /// <summary>
    /// What was read on this device, the newest first
    /// </summary>
    public async Task<List<ReadingSession>> GetReadingSessionsAsync(int limit)
    {
        var db = await GetDatabaseAsync();
        return await db.Table<ReadingSession>().OrderByDescending(session => session.EndedUtcTicks).Take(limit).ToListAsync();
    }

    /// <summary>
    /// Removes entries of the history, null: all of them
    /// </summary>
    public async Task DeleteReadingSessionsAsync(IReadOnlyCollection<int>? ids)
    {
        var db = await GetDatabaseAsync();
        if (ids is null)
        {
            await db.DeleteAllAsync<ReadingSession>();
            return;
        }

        foreach (var id in ids)
        {
            await db.DeleteAsync<ReadingSession>(id);
        }
    }

    #endregion

    #region Page bookmarks

    /// <summary>
    /// The bookmarks of a comic, with those that are removed but not yet on the server (<see cref="PageBookmark.Deleted"/>)
    /// </summary>
    public async Task<List<PageBookmark>> GetPageBookmarksAsync(int comicId)
    {
        var db = await GetDatabaseAsync();
        return await db.Table<PageBookmark>().Where(bookmark => bookmark.ComicId == comicId).ToListAsync();
    }

    public async Task SavePageBookmarkAsync(PageBookmark bookmark)
    {
        bookmark.Key = PageBookmark.CreateKey(bookmark.ComicId, bookmark.PageIndex);
        var db = await GetDatabaseAsync();
        await db.InsertOrReplaceAsync(bookmark);
    }

    /// <summary>
    /// The bookmarks which still have to be sent to a server, with <see cref="PageBookmark.BookId"/>. A replaced file is left out: the page
    /// numbers belong to the old one.
    /// </summary>
    public async Task<List<PageBookmark>> GetPendingPageBookmarksAsync(int serverId)
    {
        var db = await GetDatabaseAsync();
        return await db.QueryAsync<PageBookmark>(
            "SELECT b.Key, b.ComicId, b.PageIndex, b.Note, b.ModifiedUtcTicks, b.Deleted, b.State, ? AS ServerId, IFNULL(c.RemoteBookId, b.BookId) AS BookId " +
            "FROM PageBookmark b LEFT JOIN Comic c ON c.Id = b.ComicId " +
            "WHERE b.State = ? AND ((c.Id IS NULL AND b.ServerId = ?) OR (c.ServerId = ? AND c.Source = ? AND IFNULL(c.RemoteFileReplaced, 0) = 0)) " +
            "AND IFNULL(c.RemoteBookId, b.BookId) <> '' ORDER BY b.ModifiedUtcTicks",
            serverId, (int)PageBookmarkState.Pending, serverId, serverId, (int)ComicSource.Server);
    }

    /// <summary>
    /// The server answered: a removed bookmark, and one of a comic that is gone, is not needed anymore. A bookmark that was changed again
    /// meanwhile stays to be sent.
    /// </summary>
    public async Task MarkPageBookmarkSentAsync(PageBookmark sent, PageBookmarkState state)
    {
        var db = await GetDatabaseAsync();
        await db.RunInTransactionAsync(connection =>
        {
            connection.Execute(
                "DELETE FROM PageBookmark WHERE Key = ? AND ModifiedUtcTicks = ? AND (Deleted = 1 OR NOT EXISTS (SELECT 1 FROM Comic WHERE Id = ComicId))",
                sent.Key, sent.ModifiedUtcTicks);
            connection.Execute("UPDATE PageBookmark SET State = ? WHERE Key = ? AND ModifiedUtcTicks = ?", (int)state, sent.Key, sent.ModifiedUtcTicks);
        });
    }

    /// <summary>
    /// The server has a newer change of a page than the one that was sent
    /// </summary>
    /// <param name="current">The server's bookmark, null when it was removed there</param>
    /// <returns>False when the bookmark was changed again meanwhile (it stays to be sent), or its comic is gone</returns>
    public async Task<bool> ReplaceStalePageBookmarkAsync(PageBookmark sent, PageBookmark? current)
    {
        var db = await GetDatabaseAsync();
        var replaced = false;
        await db.RunInTransactionAsync(connection =>
        {
            replaced = connection.Execute("DELETE FROM PageBookmark WHERE Key = ? AND ModifiedUtcTicks = ?", sent.Key, sent.ModifiedUtcTicks) > 0
                && connection.ExecuteScalar<int>("SELECT COUNT(*) FROM Comic WHERE Id = ?", sent.ComicId) > 0;
            if (replaced && current is not null)
            {
                current.Key = sent.Key;
                connection.InsertOrReplace(current);
            }
        });
        return replaced;
    }

    /// <summary>
    /// Replaces the synced bookmarks of a comic by the server's. What was changed here and not sent, or changed since the server was
    /// asked, stays.
    /// </summary>
    /// <returns>True when the comic has other bookmarks now</returns>
    public async Task<bool> ReplaceSyncedPageBookmarksAsync(int comicId, IReadOnlyCollection<PageBookmark> bookmarks, DateTime askedAtUtc)
    {
        var db = await GetDatabaseAsync();
        var changed = false;
        await db.RunInTransactionAsync(connection =>
        {
            var local = connection.Table<PageBookmark>().Where(bookmark => bookmark.ComicId == comicId).ToDictionary(bookmark => bookmark.PageIndex);
            var pages = bookmarks.Select(bookmark => bookmark.PageIndex).ToHashSet();
            foreach (var known in local.Values.Where(known => known.State == PageBookmarkState.Synced && known.ModifiedUtcTicks <= askedAtUtc.Ticks && !pages.Contains(known.PageIndex)))
            {
                connection.Delete(known);
                changed = true;
            }

            foreach (var bookmark in bookmarks)
            {
                if (local.TryGetValue(bookmark.PageIndex, out var known))
                {
                    if (known.State == PageBookmarkState.Pending || known.ModifiedUtcTicks > askedAtUtc.Ticks
                        || (known.State == PageBookmarkState.Synced && known.Note == bookmark.Note))
                    {
                        continue;
                    }
                }

                bookmark.Key = PageBookmark.CreateKey(comicId, bookmark.PageIndex);
                connection.InsertOrReplace(bookmark);
                changed = true;
            }

            connection.Execute("UPDATE Comic SET ServerBookmarksLoaded = 1 WHERE Id = ?", comicId);
        });
        return changed;
    }

    #endregion

    #region Import jobs

    /// <summary>
    /// All import jobs (queued, completed and failed) in the order they were added
    /// </summary>
    public async Task<List<ImportJob>> GetImportJobsAsync()
    {
        var db = await GetDatabaseAsync();
        return await db.Table<ImportJob>().OrderBy(job => job.Id).ToListAsync();
    }

    /// <summary>
    /// Stores new jobs in one transaction, their Id is set afterwards
    /// </summary>
    public async Task AddImportJobsAsync(IReadOnlyCollection<ImportJob> jobs)
    {
        if (jobs.Count == 0)
        {
            return;
        }

        var db = await GetDatabaseAsync();
        await db.RunInTransactionAsync(connection =>
        {
            foreach (var job in jobs)
            {
                connection.Insert(job);
            }
        });
    }

    public async Task UpdateImportJobAsync(ImportJob job)
    {
        var db = await GetDatabaseAsync();
        await db.UpdateAsync(job);
    }

    public async Task DeleteImportJobsAsync(IReadOnlyCollection<int> ids)
    {
        if (ids.Count == 0)
        {
            return;
        }

        var db = await GetDatabaseAsync();
        await db.RunInTransactionAsync(connection =>
        {
            foreach (var id in ids)
            {
                connection.Delete<ImportJob>(id);
            }
        });
    }

    #endregion

    public async ValueTask DisposeAsync()
    {
        // Waits for a running initialization, so a connection which is being opened is closed too
        await _initializationSemaphore.WaitAsync();
        try
        {
            _isDisposed = true;
            var database = _database;
            _database = null;
            _isInitialized = false;
            if (database is null)
            {
                return;
            }

            // Work which is not awaited (the usage counters of the event handlers) can still be running: close the
            // connection under its lock, so it waits for that operation instead of freeing the native connection
            // under it. An operation after this fails with an exception instead of crashing.
            await Task.Run(() =>
            {
                var connection = database.GetConnection();
                using (connection.Lock())
                {
                    connection.Close();
                }
            });
            // Removes the (now closed) connection from the pool of sqlite-net
            await database.CloseAsync();
        }
        finally
        {
            _initializationSemaphore.Release();
        }
    }
}
