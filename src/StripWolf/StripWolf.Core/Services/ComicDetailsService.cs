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

using System.Globalization;
using StripWolf.Core.Data;
using StripWolf.Core.Models;

namespace StripWolf.Core.Services;

/// <summary>
/// The one source of a comic's details. Everything that shows them (the library, the reader) or starts editing with them (the metadata
/// editor, "Edit as CBZ…") asks here, so all of them agree. It joins, in this order:
/// <list type="number">
/// <item>the library's entry (title, series, number, summary, publisher, date), which the cards and lists show too;</item>
/// <item>the comic's ComicInfo: the one saved in the app when the file cannot take it, else the file's own;</item>
/// <item>the barcode or printed ISBN found on its pages;</item>
/// <item>what the online catalogues know about that number.</item>
/// </list>
/// </summary>
public sealed class ComicDetailsService
{
    private readonly DatabaseService _databaseService;
    private readonly LibraryService _libraryService;
    private readonly ComicBarcodeService _barcodeService;
    private readonly ComicLookupService _lookupService;

    public ComicDetailsService(DatabaseService databaseService, LibraryService libraryService, ComicBarcodeService barcodeService, ComicLookupService lookupService)
    {
        _databaseService = databaseService;
        _libraryService = libraryService;
        _barcodeService = barcodeService;
        _lookupService = lookupService;
        _barcodeService.Searched += (_, comicId) => Changed?.Invoke(this, comicId);
        _lookupService.LookedUp += (_, comicId) => Changed?.Invoke(this, comicId);
    }

    /// <summary>The details of the comic with this id changed (on any thread)</summary>
    public event EventHandler<int>? Changed;

    /// <summary>The details to show</summary>
    public async Task<ComicDetails> GetAsync(Comic comic)
    {
        var (info, lookup) = await ReadAsync(comic);
        return ComicDetails.From(info, lookup?.Catalogues ?? []);
    }

    /// <summary>The details to start editing with: exactly what is shown, with everything else the ComicInfo holds</summary>
    public async Task<ComicInfo> GetInfoAsync(Comic comic) => (await ReadAsync(comic)).Info;

    /// <summary>The details of a comic file that is in the library, null for any other file</summary>
    public async Task<ComicInfo?> GetInfoAsync(string filePath) =>
        await _databaseService.GetComicByFilePathAsync(filePath) is { } comic ? await GetInfoAsync(comic) : null;

    /// <summary>
    /// Saves edited details. True when they are in the comic file; false when the file cannot be changed (every format but CBZ) and the
    /// app keeps them.
    /// </summary>
    public async Task<bool> SaveAsync(Comic comic, ComicInfo info)
    {
        await _libraryService.UpdateComicMetadataAsync(comic, info);
        Changed?.Invoke(this, comic.Id);
        return comic.Format == ComicFormat.Cbz;
    }

    private async Task<(ComicInfo Info, CatalogueLookup? Lookup)> ReadAsync(Comic comic)
    {
        // the caller's object can be older than what the background work stored
        var entry = await _databaseService.GetComicAsync(comic.Id) ?? comic;
        ComicInfo? info = null;
        try
        {
            info = await _libraryService.GetComicInfoAsync(entry);
        }
        catch (Exception ex)
        {
            Logger.Info($"No ComicInfo.xml read from {entry.FilePath}: {ex.Message}");
        }
        info ??= new ComicInfo();
        if (string.IsNullOrWhiteSpace(info.GTIN))
        {
            info.GTIN = (await _barcodeService.GetAsync(entry.Id))?.Code;
        }
        var lookup = await _lookupService.GetAsync(entry.Id);
        if (lookup?.Record is not { } record || CatalogueDetails.LookupCode(info.GTIN) != lookup.Code)
        {
            // another number than the comic has now
            lookup = null;
        }
        else
        {
            // names only when the library has some: the catalogues' names are filled in there first
            CatalogueDetails.FillUnlisted(info, record, lookup.Catalogues.Select(link => link.Url).OfType<string>(), names: !string.IsNullOrWhiteSpace(entry.Authors));
        }
        TakeEntry(info, entry);
        return (info, lookup);
    }

    /// <summary>The library's entry counts for what it has: it is kept up to date by every edit, import and lookup</summary>
    private static void TakeEntry(ComicInfo info, Comic entry)
    {
        info.Title = Or(entry.Title, info.Title);
        info.Series = Or(entry.SeriesName, info.Series);
        info.Summary = Or(entry.Summary, info.Summary);
        info.Publisher = Or(entry.Publisher, info.Publisher);
        // a number like "1.50" or "1a" stays as it is written when it means the same or has no value of its own
        if (entry.Number is { } number && !(float.TryParse(info.Number, NumberStyles.Float, CultureInfo.InvariantCulture, out var written) && written == number))
        {
            info.Number = number.ToString(CultureInfo.InvariantCulture);
        }
        if (string.IsNullOrEmpty(info.GetAuthors()))
        {
            // the library has the names without their roles
            info.Writer = entry.Authors;
        }
        if (entry.ReleaseDate is { } date && date != info.GetReleaseDate())
        {
            // January 1st stands for a year of which nothing more is known
            var yearOnly = date is { Month: 1, Day: 1 };
            (info.Year, info.Month, info.Day) = (date.Year, yearOnly ? null : date.Month, yearOnly ? null : date.Day);
        }
    }

    private static string? Or(string? first, string? second) => string.IsNullOrWhiteSpace(first) ? second : first;
}
