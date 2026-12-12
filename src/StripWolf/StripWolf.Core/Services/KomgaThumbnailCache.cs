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


namespace StripWolf.Core.Services;

/// <summary>
/// The disk cache of Komga series and book thumbnails: thumbnails/{serverId}/{type}/{id}.jpg in the app data directory,
/// with the ETag of the thumbnail in {id}.jpg.etag.
/// Entries with an ETag are revalidated after <see cref="RevalidateAfter"/> (If-None-Match: a 304 costs no download and
/// a changed cover shows up within the hour), entries without one are fetched again after <see cref="MaxAge"/>.
/// Entries are written atomically (a write cut off by a kill left a truncated file which never decoded again),
/// and the cache is kept below <see cref="MaxCacheBytes"/>.
/// <para>
/// StripWolf Server names the current cover of every series and book (<c>thumbnailId</c>, which is also the cover's ETag):
/// with that id (<c>currentETag</c>) an entry with the same ETag is used without asking the server at all, however old it is,
/// and an entry with another ETag is fetched again at once (the cover changed). Komga sends no such id, its entries are
/// revalidated as before.
/// </para>
/// </summary>
public static class KomgaThumbnailCache
{
    /// <summary>
    /// After this a thumbnail without ETag is requested from the server again (the cached one is used when that fails)
    /// </summary>
    public static readonly TimeSpan MaxAge = TimeSpan.FromDays(14);

    /// <summary>
    /// After this a thumbnail with an ETag is revalidated with the server (If-None-Match)
    /// </summary>
    public static readonly TimeSpan RevalidateAfter = TimeSpan.FromHours(1);

    private const string ETagExtension = ".etag";
    private const long MaxCacheBytes = 200L * 1024 * 1024;
    private const long PruneTargetBytes = 150L * 1024 * 1024;

    private static int _pruneStarted;

    /// <summary>
    /// The root directory of the cache, the same location as before (LocalApplicationData/StripWolf/thumbnails)
    /// </summary>
    public static string RootDirectory => Path.Combine(AppPaths.DefaultAppDataDirectory, "thumbnails");

    /// <summary>
    /// Returns the path for a cached thumbnail. The path includes the server ID so that
    /// thumbnails from different servers do not overlap.
    /// The item id comes from the server, it is sanitized so a malicious server can't write outside the cache.
    /// </summary>
    public static string GetPath(int serverId, string type, string itemId)
    {
        var cacheDir = Path.Combine(RootDirectory, serverId.ToString(System.Globalization.CultureInfo.InvariantCulture), type);
        Directory.CreateDirectory(cacheDir);
        return Path.Combine(cacheDir, $"{LibraryService.SanitizeFileName(itemId)}.jpg");
    }

    /// <summary>
    /// Returns the thumbnail bytes from the disk cache, or fetches (and caches) them from the server when they are
    /// missing or due for revalidation.
    /// </summary>
    /// <param name="fetch">Requests the thumbnail, with the cached ETag (null when there is none) for If-None-Match</param>
    /// <returns>The bytes, and the cache file they are stored in (null when they couldn't be cached)</returns>
    /// <param name="currentETag">StripWolf Server: the id of the current cover (<c>thumbnailId</c>), null for Komga</param>
    public static Task<(byte[]? Bytes, string? CachePath)> GetOrFetchAsync(int serverId, string type, string itemId,
        Func<string?, CancellationToken, Task<KomgaThumbnailResponse>> fetch, CancellationToken ct, string? currentETag = null)
    {
        return GetOrFetchAsync(GetPath(serverId, type, itemId), fetch, ct, currentETag);
    }

    /// <summary>
    /// Compares ETags without the quotes and the weak marker: the cache stores the header value (<c>"id"</c>), StripWolf
    /// Server's <c>thumbnailId</c> is the bare id.
    /// </summary>
    internal static bool SameETag(string? first, string? second)
    {
        if (first is null || second is null)
        {
            return false;
        }

        return NormalizeETag(first).SequenceEqual(NormalizeETag(second));
    }

    private static ReadOnlySpan<char> NormalizeETag(string eTag)
    {
        var span = eTag.AsSpan().Trim();
        if (span.StartsWith("W/", StringComparison.Ordinal))
        {
            span = span[2..];
        }
        return span.Trim('"');
    }

    internal static async Task<(byte[]? Bytes, string? CachePath)> GetOrFetchAsync(string cachePath,
        Func<string?, CancellationToken, Task<KomgaThumbnailResponse>> fetch, CancellationToken ct, string? currentETag = null)
    {
        byte[]? cachedBytes = null;
        string? cachedETag = null;
        var cacheFile = new FileInfo(cachePath);
        if (cacheFile.Exists)
        {
            try
            {
                cachedBytes = await File.ReadAllBytesAsync(cachePath, ct);
            }
            catch (IOException)
            {
                // Being replaced by another load of the same thumbnail, fetch it
            }
            TouchLastAccess(cachePath);

            if (cachedBytes is { Length: > 0 })
            {
                cachedETag = ReadETag(cachePath);
                if (currentETag is not null)
                {
                    // StripWolf Server: the cover id says whether the cached cover is still the current one
                    if (SameETag(cachedETag, currentETag))
                    {
                        return (cachedBytes, cachePath);
                    }
                }
                else
                {
                    var age = DateTime.UtcNow - cacheFile.LastWriteTimeUtc;
                    if (age < (cachedETag is null ? MaxAge : RevalidateAfter))
                    {
                        return (cachedBytes, cachePath);
                    }
                }
            }
        }

        KomgaThumbnailResponse response;
        try
        {
            response = await fetch(cachedETag, ct);
        }
        catch (Exception) when (cachedBytes is { Length: > 0 } && !ct.IsCancellationRequested)
        {
            // Offline or a server error: an old thumbnail is better than none
            return (cachedBytes, cachePath);
        }

        if (response.NotModified && cachedBytes is { Length: > 0 })
        {
            // Unchanged: keep the file, the next revalidation is due after RevalidateAfter again
            TouchLastWrite(cachePath);
            return (cachedBytes, cachePath);
        }

        if (response.Bytes is not { Length: > 0 } bytes)
        {
            return (cachedBytes, cachedBytes is null ? null : cachePath);
        }

        if (!ct.IsCancellationRequested && await WriteAtomicallyAsync(cachePath, bytes))
        {
            WriteETag(cachePath, response.ETag);
        }
        return (bytes, cachePath);
    }

    private static string GetETagPath(string cachePath) => cachePath + ETagExtension;

    private static string? ReadETag(string cachePath)
    {
        try
        {
            var eTagPath = GetETagPath(cachePath);
            if (!File.Exists(eTagPath))
            {
                return null;
            }

            var eTag = File.ReadAllText(eTagPath).Trim();
            return eTag.Length == 0 ? null : eTag;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static void WriteETag(string cachePath, string? eTag)
    {
        var eTagPath = GetETagPath(cachePath);
        try
        {
            if (string.IsNullOrEmpty(eTag))
            {
                // A stale ETag of the previous thumbnail would let the server confirm the wrong file
                File.Delete(eTagPath);
            }
            else
            {
                File.WriteAllText(eTagPath, eTag);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Debug.WriteLine($"KomgaThumbnailCache: Failed to store the ETag of '{cachePath}': {ex.Message}");
        }
    }

    private static void TouchLastWrite(string path)
    {
        try
        {
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Revalidated again next time, harmless
        }
    }

    /// <summary>
    /// Used by Prune to find the entries which weren't needed for the longest time (many file systems don't update the
    /// access time themselves). Best effort.
    /// </summary>
    private static void TouchLastAccess(string path)
    {
        try
        {
            File.SetLastAccessTimeUtc(path, DateTime.UtcNow);
        }
        catch
        {
            // Not supported or not allowed, pruning then falls back to the write time
        }
    }

    /// <summary>
    /// Removes a cache file which turned out to be unreadable, so it is fetched again next time
    /// </summary>
    public static void Invalidate(string? cachePath)
    {
        if (cachePath is null)
        {
            return;
        }

        try
        {
            File.Delete(cachePath);
            File.Delete(GetETagPath(cachePath));
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"KomgaThumbnailCache: Failed to delete '{cachePath}': {ex.Message}");
        }
    }

    /// <summary>
    /// Removes the thumbnails of a server which was deleted
    /// </summary>
    public static void DeleteServer(int serverId)
    {
        try
        {
            var directory = Path.Combine(RootDirectory, serverId.ToString(System.Globalization.CultureInfo.InvariantCulture));
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"KomgaThumbnailCache: Failed to delete the thumbnails of server {serverId}: {ex.Message}");
        }
    }

    /// <summary>
    /// Keeps the cache below its maximum size, the thumbnails which weren't used for the longest time are removed first.
    /// Runs once per app session, in the background.
    /// </summary>
    public static void PruneInBackground()
    {
        if (Interlocked.Exchange(ref _pruneStarted, 1) == 1)
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                // Not while the app is starting
                await Task.Delay(TimeSpan.FromSeconds(30));
                Prune(RootDirectory, MaxCacheBytes, PruneTargetBytes);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"KomgaThumbnailCache: Pruning failed: {ex.Message}");
            }
        });
    }

    internal static void Prune(string rootDirectory, long maxBytes, long targetBytes)
    {
        if (!Directory.Exists(rootDirectory))
        {
            return;
        }

        var allFiles = new DirectoryInfo(rootDirectory).EnumerateFiles("*", SearchOption.AllDirectories).ToList();
        var totalBytes = allFiles.Sum(file => file.Length);
        // The ETag files are removed together with their thumbnail
        var files = allFiles.Where(file => !file.Name.EndsWith(ETagExtension, StringComparison.OrdinalIgnoreCase)).ToList();
        if (totalBytes <= maxBytes)
        {
            return;
        }

        foreach (var file in files.OrderBy(file => file.LastAccessTimeUtc > file.LastWriteTimeUtc ? file.LastAccessTimeUtc : file.LastWriteTimeUtc))
        {
            if (totalBytes <= targetBytes)
            {
                break;
            }

            try
            {
                var length = file.Length;
                file.Delete();
                totalBytes -= length;
                var eTagFile = new FileInfo(GetETagPath(file.FullName));
                if (eTagFile.Exists)
                {
                    totalBytes -= eTagFile.Length;
                    eTagFile.Delete();
                }
            }
            catch (IOException)
            {
                // In use, skip it
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    private static async Task<bool> WriteAtomicallyAsync(string path, byte[] bytes)
    {
        // A unique temporary name: the same thumbnail can be loaded twice at the same time (two home sections)
        var tempPath = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            await File.WriteAllBytesAsync(tempPath, bytes);
            File.Move(tempPath, path, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Another load of the same thumbnail replaced it at the same moment, or the file is being read
            System.Diagnostics.Debug.WriteLine($"KomgaThumbnailCache: Failed to store '{path}': {ex.Message}");
            try
            {
                File.Delete(tempPath);
            }
            catch
            {
                // Best effort
            }
            return false;
        }
    }
}
