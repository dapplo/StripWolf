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

using System.Net;
using StripWolf.Archives;
using StripWolf.Core.Data;
using StripWolf.Core.Models;
using StripWolf.Formats.Panels;

namespace StripWolf.Core.Services;

/// <summary>What the panel fixes of a comic are and where they can go</summary>
/// <param name="FixedPages">Pages with a fix</param>
/// <param name="NotInFile">Fixed pages whose fix is not in the comic file yet</param>
/// <param name="NotOnServer">Fixed pages whose fix the StripWolf Server the comic came from does not have yet (0 without such a server)</param>
/// <param name="CanSaveIntoFile">The comic is a CBZ, so the fixes can be written into it as ACBF</param>
/// <param name="CanSendToServer">The comic was downloaded from a StripWolf Server that is still configured</param>
public sealed record PanelFixSummary(int FixedPages, int NotInFile, int NotOnServer, bool CanSaveIntoFile, bool CanSendToServer)
{
    public static readonly PanelFixSummary None = new(0, 0, 0, false, false);
}

/// <summary>How sending the panel fixes to the server ended</summary>
public enum PanelSendOutcome
{
    /// <summary>Every fix is on the server now (also when there was nothing to send)</summary>
    Sent,
    /// <summary>The comic did not come from a configured StripWolf Server</summary>
    NoServer,
    /// <summary>The server's file is not the one on the device (replaced on the server, or other pages): fixes would land on wrong pages</summary>
    OtherFile,
    /// <summary>The user lacks the "Edit panels" role on the server</summary>
    NotAllowed,
    /// <summary>The server does not know the book (any more)</summary>
    NotFound,
    /// <summary>The server could not be reached or refused a page</summary>
    Failed
}

/// <summary>The result of sending fixes: how it ended and how many pages were sent</summary>
public sealed record PanelSendResult(PanelSendOutcome Outcome, int Pages);

/// <summary>
/// The panels a person fixed in the app, per comic page (<see cref="PanelFix"/>): stored in the app's database, used by the reader before
/// the comic's ACBF frames and the detection, written into the CBZ as ACBF on request (the same writer as StripWolf Server's "Save panels
/// into the file", Dapplo.StripWolf.Archives) and sent to the StripWolf Server the comic was downloaded from.
/// </summary>
public class PanelFixService
{
    /// <summary>The fixes of the last few comics are kept in memory, a comic is read page after page</summary>
    private const int MaximumCachedComics = 4;

    private readonly DatabaseService _databaseService;
    private readonly ComicReaderService _comicReaderService;
    private readonly ComicPanelDataService _comicPanelDataService;
    private readonly KomgaApiServiceFactory _komgaApiServiceFactory;
    private readonly SettingsService _settingsService;
    private readonly Dictionary<int, Task<Dictionary<int, PanelFix>>> _cache = new();
    private readonly LinkedList<int> _cacheOrder = new();
    private readonly object _cacheLock = new();

    public PanelFixService(DatabaseService databaseService, ComicReaderService comicReaderService, ComicPanelDataService comicPanelDataService,
        KomgaApiServiceFactory komgaApiServiceFactory, SettingsService settingsService)
    {
        _databaseService = databaseService;
        _comicReaderService = comicReaderService;
        _comicPanelDataService = comicPanelDataService;
        _komgaApiServiceFactory = komgaApiServiceFactory;
        _settingsService = settingsService;
    }

    /// <summary>Raised after the fixes of a comic changed (its id)</summary>
    public event EventHandler<int>? FixesChanged;

    /// <summary>True when the comic has a fix for at least one page</summary>
    public async Task<bool> HasFixesAsync(int comicId) => (await GetFixesAsync(comicId)).Count > 0;

    /// <summary>The fixes of a comic by page index (a copy)</summary>
    public async Task<IReadOnlyDictionary<int, PanelFix>> GetFixesAsync(int comicId) =>
        comicId <= 0 ? new Dictionary<int, PanelFix>() : new Dictionary<int, PanelFix>(await LoadAsync(comicId));

    /// <summary>The fixed panels of a page for the reader, null when the page has no fix</summary>
    public async Task<PagePanelInfo?> GetPanelsAsync(int comicId, int pageIndex)
    {
        if (comicId <= 0 || !(await LoadAsync(comicId)).TryGetValue(pageIndex, out var fix))
        {
            return null;
        }

        return ToPagePanelInfo(pageIndex, PanelCodec.Decode(fix.Panels));
    }

    /// <summary>
    /// Stores the panels a person set for a page (in reading order, normalized). An empty list means the page has no panels and is shown
    /// whole (a text page or a splash).
    /// </summary>
    public async Task SaveFixAsync(int comicId, int pageIndex, string? pageName, IReadOnlyList<Panel> panels)
    {
        ArgumentNullException.ThrowIfNull(panels);
        var fix = new PanelFix
        {
            ComicId = comicId,
            PageIndex = pageIndex,
            PageName = pageName,
            Panels = PanelCodec.Encode(Clean(panels)),
            ModifiedUtcTicks = DateTime.UtcNow.Ticks
        };
        await _databaseService.SavePanelFixAsync(fix);
        (await LoadAsync(comicId))[pageIndex] = fix;
        FixesChanged?.Invoke(this, comicId);
    }

    /// <summary>Forgets the fix of a page: the reader uses the comic's own panels or the detection again</summary>
    public async Task RemoveFixAsync(int comicId, int pageIndex)
    {
        await _databaseService.DeletePanelFixAsync(comicId, pageIndex);
        (await LoadAsync(comicId)).Remove(pageIndex);
        FixesChanged?.Invoke(this, comicId);
    }

    /// <summary>What the fixes of a comic are and where they can go</summary>
    public async Task<PanelFixSummary> GetSummaryAsync(Comic comic)
    {
        var fixes = await LoadAsync(comic.Id);
        if (fixes.Count == 0)
        {
            return PanelFixSummary.None;
        }

        bool canSend = FindServer(comic) is not null;
        return new PanelFixSummary(
            fixes.Count,
            fixes.Values.Count(fix => !fix.SavedInFile),
            canSend ? fixes.Values.Count(fix => !fix.SentToServer) : 0,
            ComicReaderService.GetComicFormat(comic.FilePath) == ComicFormat.Cbz && File.Exists(comic.FilePath),
            canSend);
    }

    /// <summary>
    /// Writes the fixes into the comic's CBZ as ACBF (an ACBF document it already has keeps everything but the frames of the fixed
    /// pages, else <c>book.acbf</c> is added); the file is replaced only once the copy is complete.
    /// </summary>
    /// <returns>Pages written</returns>
    public async Task<int> SaveIntoFileAsync(Comic comic, CancellationToken cancellationToken = default)
    {
        var fixes = await LoadAsync(comic.Id);
        if (fixes.Count == 0)
        {
            return 0;
        }

        var path = comic.FilePath;
        if (ComicReaderService.GetComicFormat(path) != ComicFormat.Cbz || !File.Exists(path))
        {
            throw new InvalidOperationException("Panels can only be saved into a CBZ");
        }

        var pageNames = await _comicReaderService.GetPageNamesAsync(path);
        var pages = pageNames
            .Select((name, index) => new PanelFilePage(name, fixes.TryGetValue(index, out var fix) ? PanelCodec.Decode(fix.Panels) : null))
            .ToList();
        var temporaryPath = path + ".panels.partial";
        PanelFileResult result;
        try
        {
            result = await Task.Run(() =>
            {
                using var output = new FileStream(temporaryPath, FileMode.Create, FileAccess.Write, FileShare.None);
                return CbzPanelWriter.Write(path, pages, output, cancellationToken: cancellationToken);
            }, cancellationToken);
            File.Move(temporaryPath, path, overwrite: true);
        }
        catch
        {
            TryDelete(temporaryPath);
            throw;
        }

        _comicPanelDataService.ClearCache(path);
        comic.FileSize = new FileInfo(path).Length;
        await _databaseService.SaveComicAsync(comic);

        var written = fixes.Values.Where(fix => fix.PageIndex < pages.Count).ToList();
        foreach (var fix in written)
        {
            fix.SavedInFile = true;
        }
        await _databaseService.SavePanelFixesAsync(written);
        Logger.Info($"PanelFixService: wrote the panels of {result.Pages} pages into {Path.GetFileName(path)} ({result.DocumentName})");
        FixesChanged?.Invoke(this, comic.Id);
        return result.Pages;
    }

    /// <summary>
    /// Sends the fixes the server does not have yet to the StripWolf Server the comic was downloaded from, page by page
    /// (<c>PUT books/{id}/panels/{number}</c>). Only when the device has the server's file: same page count and not replaced on the
    /// server since the download, else the panels would land on other pages.
    /// </summary>
    public async Task<PanelSendResult> SendToServerAsync(Comic comic, CancellationToken cancellationToken = default)
    {
        var server = FindServer(comic);
        if (server is null || string.IsNullOrEmpty(comic.RemoteBookId))
        {
            return new PanelSendResult(PanelSendOutcome.NoServer, 0);
        }

        return await SendAsync(_komgaApiServiceFactory.GetForServer(server), comic, cancellationToken);
    }

    /// <summary>Sends the fixes not on the server yet through <paramref name="api"/> (the comic's server)</summary>
    internal async Task<PanelSendResult> SendAsync(KomgaApiService api, Comic comic, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(comic.RemoteBookId))
        {
            return new PanelSendResult(PanelSendOutcome.NoServer, 0);
        }

        var pending = (await LoadAsync(comic.Id)).Values.Where(fix => !fix.SentToServer).OrderBy(fix => fix.PageIndex).ToList();
        if (pending.Count == 0)
        {
            return new PanelSendResult(PanelSendOutcome.Sent, 0);
        }

        if (comic.RemoteFileReplaced)
        {
            return new PanelSendResult(PanelSendOutcome.OtherFile, 0);
        }

        int sent = 0;
        try
        {
            var book = await api.GetBookAsync(comic.RemoteBookId);
            if (book is null)
            {
                return new PanelSendResult(PanelSendOutcome.NotFound, 0);
            }

            if (book.Media?.PagesCount is { } serverPages && comic.PageCount > 0 && serverPages != comic.PageCount)
            {
                Logger.Warning($"PanelFixService: the server's book has {serverPages} pages, the device's file {comic.PageCount}: panels not sent");
                return new PanelSendResult(PanelSendOutcome.OtherFile, 0);
            }

            foreach (var fix in pending)
            {
                var panels = PanelCodec.Decode(fix.Panels)
                    .Select(panel => new PanelDto(panel.X, panel.Y, panel.Width, panel.Height,
                        panel.Polygon?.Select(point => new PanelPointDto(point.X, point.Y)).ToList()))
                    .ToList();
                var status = await api.PutPagePanelsAsync(comic.RemoteBookId, fix.PageIndex + 1, new PagePanelsUpdateDto(true, panels), cancellationToken);
                switch (status)
                {
                    case HttpStatusCode.OK or HttpStatusCode.NoContent:
                        fix.SentToServer = true;
                        await _databaseService.SavePanelFixAsync(fix);
                        sent++;
                        break;
                    case HttpStatusCode.Forbidden:
                        return new PanelSendResult(PanelSendOutcome.NotAllowed, sent);
                    case HttpStatusCode.NotFound:
                        return new PanelSendResult(PanelSendOutcome.NotFound, sent);
                    default:
                        return new PanelSendResult(PanelSendOutcome.Failed, sent);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException or System.Text.Json.JsonException)
        {
            Logger.Warning($"PanelFixService: sending the panels of {comic.Title} failed: {ex.Message}");
            return new PanelSendResult(PanelSendOutcome.Failed, sent);
        }
        finally
        {
            if (sent > 0)
            {
                FixesChanged?.Invoke(this, comic.Id);
            }
        }

        return new PanelSendResult(PanelSendOutcome.Sent, sent);
    }

    /// <summary>The page as the reader shows it: the fixed panels, or the whole page when the fix has none</summary>
    internal static PagePanelInfo ToPagePanelInfo(int pageIndex, IReadOnlyList<Panel> panels)
    {
        var info = new PagePanelInfo
        {
            PageIndex = pageIndex,
            DetectionSuccessful = true,
            // A person's fix is no guess: no reliability check, like ACBF frames
            IsFromComicPanelData = true
        };
        if (panels.Count == 0)
        {
            info.IsSplashPage = true;
            info.Panels = [new ComicPanel { PageIndex = pageIndex, PanelIndex = 0, X = 0, Y = 0, Width = 1, Height = 1, Confidence = 1.0 }];
            return info;
        }

        info.Panels = panels
            .Select((panel, index) => new ComicPanel
            {
                PageIndex = pageIndex,
                PanelIndex = index,
                X = panel.X,
                Y = panel.Y,
                Width = panel.Width,
                Height = panel.Height,
                Confidence = 1.0
            })
            .ToList();
        return info;
    }

    /// <summary>Panels clamped to the page; tiny ones (a stray tap) dropped, at most as many as a page may have on the server</summary>
    internal static IReadOnlyList<Panel> Clean(IReadOnlyList<Panel> panels) => panels
        .Select(panel =>
        {
            double x = Math.Clamp(panel.X, 0, 1), y = Math.Clamp(panel.Y, 0, 1);
            return panel with { X = x, Y = y, Width = Math.Clamp(panel.Width, 0, 1 - x), Height = Math.Clamp(panel.Height, 0, 1 - y) };
        })
        .Where(panel => panel.Width >= AcbfPanels.MinimumSize && panel.Height >= AcbfPanels.MinimumSize)
        .Take(AcbfPanels.MaxPanelsPerPage)
        .ToList();

    private KomgaServer? FindServer(Comic comic)
    {
        if (comic.Source != ComicSource.Server || comic.ServerId is not { } serverId || string.IsNullOrEmpty(comic.RemoteBookId))
        {
            return null;
        }

        return _settingsService.LoadSettings().Servers.FirstOrDefault(server => server.Id == serverId && server.Type == ServerType.StripWolf);
    }

    private Task<Dictionary<int, PanelFix>> LoadAsync(int comicId)
    {
        lock (_cacheLock)
        {
            if (_cache.TryGetValue(comicId, out var cached))
            {
                _cacheOrder.Remove(comicId);
                _cacheOrder.AddFirst(comicId);
                return cached;
            }

            var load = LoadFromDatabaseAsync(comicId);
            _cache[comicId] = load;
            _cacheOrder.AddFirst(comicId);
            while (_cacheOrder.Count > MaximumCachedComics)
            {
                _cache.Remove(_cacheOrder.Last!.Value);
                _cacheOrder.RemoveLast();
            }

            return load;
        }
    }

    private async Task<Dictionary<int, PanelFix>> LoadFromDatabaseAsync(int comicId)
    {
        try
        {
            return (await _databaseService.GetPanelFixesAsync(comicId)).ToDictionary(fix => fix.PageIndex);
        }
        catch (Exception ex)
        {
            Logger.Warning($"PanelFixService: could not read the panel fixes of comic {comicId}: {ex.Message}");
            lock (_cacheLock)
            {
                _cache.Remove(comicId);
                _cacheOrder.Remove(comicId);
            }

            return [];
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
            // A left over partial file is harmless
        }
    }
}
