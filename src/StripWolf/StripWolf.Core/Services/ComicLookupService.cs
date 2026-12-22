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

using System.Diagnostics;
using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using StripWolf.Catalogues;
using StripWolf.Core.Data;
using StripWolf.Core.Models;
using StripWolf.Formats.Catalogues;
using StripWolf.Formats.Identifiers;

namespace StripWolf.Core.Services;

/// <summary>The catalogue details as stored in <see cref="ComicLookup.Record"/></summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(BookRecord))]
internal sealed partial class BookRecordJsonContext : JsonSerializerContext;

/// <summary>A catalogue that knows a comic, with the comic's page there (null without one)</summary>
public sealed record CatalogueLink(string Source, string? Url)
{
    public string Name => LookupSources.Name(Source);
}

/// <summary>What the catalogues know about a code</summary>
/// <param name="Record">The merged details, null when nothing was found</param>
/// <param name="Catalogues">The catalogues that knew the code</param>
/// <param name="Unavailable">The catalogues that could not be asked</param>
/// <param name="NeedsMetron">The code is the UPC of a single issue, which only Metron knows, and no Metron token is entered</param>
public sealed record CatalogueLookup(string Code, BookRecord? Record, IReadOnlyList<CatalogueLink> Catalogues, IReadOnlyList<string> Unavailable, bool NeedsMetron = false)
{
    public ComicLookupResult Result => (Record is not null, Unavailable.Count > 0) switch
    {
        (true, false) => ComicLookupResult.Found,
        (true, true) => ComicLookupResult.Partial,
        (false, true) => ComicLookupResult.Failed,
        _ => ComicLookupResult.Unknown
    };
}

/// <summary>
/// Turns the ISBN or UPC of a comic into its title, series, number, authors, publisher, date and summary, without a server: asks the
/// online catalogues with the client StripWolf Server uses (the package Dapplo.StripWolf.Catalogues), by the ISBN's country: the
/// Deutsche Nationalbibliothek, the Bibliothèque nationale de France, the KB (Netherlands) or the Library of Congress, then Open
/// Library and, with the user's own key, Google Books; Metron, with the user's own token, for the UPCs of US comics.
/// <para>
/// With the setting <see cref="AppSettings.LookUpComicDetails"/> (off by default, it sends the codes to these catalogues) local comics
/// whose barcode was read are looked up in the background and their empty details filled in the library; the comic files are not
/// changed. The metadata editor looks a code up on request, whatever the setting.
/// </para>
/// </summary>
public sealed class ComicLookupService : IDisposable
{
    /// <summary>A code no catalogue knew is asked again after this time</summary>
    private static readonly TimeSpan UnknownRetry = TimeSpan.FromDays(30);

    /// <summary>A lookup that not every catalogue answered is tried again after this time, at most <see cref="MaxAttempts"/> times</summary>
    private static readonly TimeSpan FailedRetry = TimeSpan.FromHours(6);

    private const int MaxAttempts = 5;

    private readonly DatabaseService _databaseService;
    private readonly LibraryService _libraryService;
    private readonly SettingsService _settingsService;
    private readonly TimeProvider _clock;
    private readonly CatalogueTransport _transport;
    private readonly CatalogueClient _catalogues;
    private readonly Lock _lock = new();
    private bool _running;
    private bool _again;

    /// <summary>The running background lookup, or the last one: the tests wait for it</summary>
    internal Task BackgroundLookup { get; private set; } = Task.CompletedTask;

    /// <summary>The lookup of a comic finished (its id) and is stored</summary>
    public event EventHandler<int>? LookedUp;

    public ComicLookupService(DatabaseService databaseService, LibraryService libraryService, SettingsService settingsService, ComicBarcodeService barcodeService)
        : this(databaseService, libraryService, settingsService, barcodeService, new HttpClientHandler
        {
            // the client follows redirects itself, only within the catalogue's own host
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
        }, TimeProvider.System)
    {
    }

    /// <summary>With another connection and clock (the tests)</summary>
    internal ComicLookupService(DatabaseService databaseService, LibraryService libraryService, SettingsService settingsService, ComicBarcodeService barcodeService,
        HttpMessageHandler handler, TimeProvider clock, int requestIntervalMilliseconds = CatalogueSettings.DefaultInterval)
    {
        _databaseService = databaseService;
        _libraryService = libraryService;
        _settingsService = settingsService;
        _clock = clock;
        _transport = new CatalogueTransport(handler);
        _catalogues = new CatalogueClient(_transport, new CatalogueSettings(settingsService, requestIntervalMilliseconds),
            new CatalogueProduct("StripWolf", UpdateService.GetRawCurrentVersion(), "https://github.com/dapplo/StripWolf"), clock, Log);
        barcodeService.Searched += (_, _) => StartBackgroundLookup();
    }

    /// <summary>The user's keys, read from the settings for every request, so a key entered later counts at once</summary>
    private sealed class CatalogueSettings(SettingsService settings, int interval) : ICatalogueSettings
    {
        /// <summary>Open Library allows one request a second</summary>
        public const int DefaultInterval = 1100;

        public List<string> Sources { get; } = [];
        public Dictionary<string, List<string>> SourcesByGroup { get; } = [];
        public string? GoogleBooksApiKey => settings.LoadSettings().CatalogueKeys.GoogleBooksApiKey;
        public string? ContactEmail => null;
        public string? MetronApiToken => settings.LoadSettings().CatalogueKeys.MetronApiToken;
        public string? MetronUsername => null;
        public string? MetronPassword => null;
        public int RequestIntervalMilliseconds => interval;
        public int TimeoutSeconds => 15;
    }

    private static void Log(TraceLevel level, string message)
    {
        if (level <= TraceLevel.Warning)
        {
            Logger.Warning(message);
        }
        else
        {
            Logger.Info(message);
        }
    }

    /// <summary>The stored lookup of a comic, null when it was not looked up yet or nothing was found</summary>
    public async Task<CatalogueLookup?> GetAsync(int comicId) => FromStored(await _databaseService.GetComicLookupAsync(comicId));

    internal static CatalogueLookup? FromStored(ComicLookup? stored) =>
        stored is not null && Read(stored.Record) is { } record ? new CatalogueLookup(stored.Code, record, Links(stored), []) : null;

    /// <summary>The catalogues to ask about a code. Google Books only with the user's key: without one its daily quota is used up at once</summary>
    private IReadOnlyList<string> SourcesFor(string code)
    {
        var sources = _catalogues.SourcesFor(code);
        return string.IsNullOrWhiteSpace(_settingsService.LoadSettings().CatalogueKeys.GoogleBooksApiKey)
            ? [.. sources.Where(source => source != LookupSources.GoogleBooks)]
            : sources;
    }

    /// <summary>Asks the catalogues about a code (<see cref="CatalogueDetails.LookupCode"/>), one after the other until every detail is known</summary>
    public async Task<CatalogueLookup> LookupAsync(string code, CancellationToken cancellationToken = default)
    {
        var sources = SourcesFor(code);
        if (sources.Count == 0)
        {
            return new CatalogueLookup(code, null, [], [], NeedsMetron: IssueCodes.IsUpc(code));
        }
        var records = new List<BookRecord>();
        var unavailable = new List<string>();
        foreach (var source in sources)
        {
            var answer = await _catalogues.LookupAsync(source, code, cancellationToken);
            if (answer is { Outcome: CatalogueOutcome.Found, Record: { } record })
            {
                records.Add(record);
                if (BookRecordMerge.IsComplete(records))
                {
                    break;
                }
            }
            else if (answer.Outcome is CatalogueOutcome.Failed or CatalogueOutcome.RateLimited)
            {
                unavailable.Add(source);
            }
        }
        return new CatalogueLookup(code, BookRecordMerge.Merge(records), [.. records.Select(record => new CatalogueLink(record.Source, record.Url))], unavailable);
    }

    /// <summary>Looks up a comic's code now (the metadata editor) and stores the answer; the library is not changed</summary>
    public async Task<CatalogueLookup> LookupNowAsync(int comicId, string code, CancellationToken cancellationToken = default)
    {
        var lookup = await LookupAsync(code, cancellationToken);
        if (!lookup.NeedsMetron)
        {
            await StoreAsync(comicId, lookup, attempts: 1);
        }
        return lookup;
    }

    /// <summary>
    /// Starts looking up the local comics with a barcode that still need it (no-op when it runs, or when the setting is off)
    /// </summary>
    public void StartBackgroundLookup()
    {
        if (!_settingsService.LoadSettings().LookUpComicDetails)
        {
            return;
        }
        lock (_lock)
        {
            if (_running)
            {
                // another barcode was read meanwhile: the running lookup asks the database once more before it stops
                _again = true;
                return;
            }
            _running = true;
            _again = false;
            BackgroundLookup = Task.Run(RunBackgroundLookupAsync);
        }
    }

    private async Task RunBackgroundLookupAsync()
    {
        try
        {
            while (true)
            {
                var found = 0;
                var asked = 0;
                foreach (var (comicId, code, attempts) in await PendingAsync())
                {
                    if (!_settingsService.LoadSettings().LookUpComicDetails)
                    {
                        break;
                    }
                    var sources = SourcesFor(code);
                    if (sources.Count == 0 || sources.All(source => _catalogues.BlockedUntil(source) is not null))
                    {
                        // a UPC without a Metron token, or every catalogue asked to be left alone for now: a later run asks
                        continue;
                    }
                    var lookup = await LookupAsync(code);
                    asked++;
                    await StoreAsync(comicId, lookup, attempts + 1);
                    if (lookup.Record is { } record)
                    {
                        found++;
                        await _libraryService.FillComicDetailsAsync(comicId, record);
                    }
                    LookedUp?.Invoke(this, comicId);
                }
                if (asked > 0)
                {
                    Logger.Info($"Catalogue lookup: {found} of {asked} comics found");
                }
                lock (_lock)
                {
                    if (!_again)
                    {
                        _running = false;
                        return;
                    }
                    _again = false;
                }
            }
        }
        catch (Exception ex)
        {
            Logger.Error("The catalogue lookup stopped", ex);
            lock (_lock)
            {
                _running = false;
            }
        }
    }

    /// <summary>The local comics whose code was never looked up, changed, or is due for another try; newest first</summary>
    private async Task<List<(int ComicId, string Code, int Attempts)>> PendingAsync()
    {
        var now = _clock.GetUtcNow().UtcTicks;
        var lookups = (await _databaseService.GetComicLookupsAsync()).ToDictionary(lookup => lookup.ComicId);
        var pending = new List<(int, string, int)>();
        foreach (var barcode in await _databaseService.GetLocalComicBarcodesAsync())
        {
            if (CatalogueDetails.LookupCode(barcode.Isbn ?? barcode.Code) is not { } code)
            {
                continue;
            }
            var known = lookups.GetValueOrDefault(barcode.ComicId);
            if (known is not null && known.Code != code)
            {
                if (known.LookedUpUtcTicks > barcode.SearchedUtcTicks && known.Result == ComicLookupResult.Found)
                {
                    // the user looked up another code in the metadata editor after the barcode was read: that one counts
                    continue;
                }
                known = null;
            }
            var due = known?.Result switch
            {
                null => true,
                ComicLookupResult.Found => false,
                ComicLookupResult.Unknown => now - known.LookedUpUtcTicks > UnknownRetry.Ticks,
                _ => known.Attempts < MaxAttempts && now - known.LookedUpUtcTicks > FailedRetry.Ticks
            };
            if (due)
            {
                pending.Add((barcode.ComicId, code, known?.Attempts ?? 0));
            }
        }
        return pending;
    }

    private Task StoreAsync(int comicId, CatalogueLookup lookup, int attempts) => _databaseService.SaveComicLookupAsync(new ComicLookup
    {
        ComicId = comicId,
        Code = lookup.Code,
        Result = lookup.Result,
        Record = lookup.Record is null ? null : JsonSerializer.Serialize(lookup.Record, BookRecordJsonContext.Default.BookRecord),
        Sources = lookup.Catalogues.Count == 0 ? null : string.Join(',', lookup.Catalogues.Select(link => link.Source)),
        Links = lookup.Catalogues.Count == 0 ? null : string.Join(' ', lookup.Catalogues.Select(link => link.Url ?? "-")),
        Attempts = attempts,
        LookedUpUtcTicks = _clock.GetUtcNow().UtcTicks
    });

    private static List<CatalogueLink> Links(ComicLookup stored)
    {
        var urls = stored.Links?.Split(' ') ?? [];
        return [.. (stored.Sources?.Split(',') ?? []).Select((source, index) => new CatalogueLink(source, index < urls.Length && urls[index] != "-" ? urls[index] : null))];
    }

    private static BookRecord? Read(string? json)
    {
        try
        {
            return json is null ? null : JsonSerializer.Deserialize(json, BookRecordJsonContext.Default.BookRecord);
        }
        catch (JsonException ex)
        {
            Logger.Info($"A stored catalogue lookup could not be read: {ex.Message}");
            return null;
        }
    }

    public void Dispose() => _transport.Dispose();
}
