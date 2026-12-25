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
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.IO.Pipelines;
using StripWolf.Core.Data;
using StripWolf.Core.Models;
using StripWolf.Core.Models.Komga;

namespace StripWolf.Core.Services;

public sealed record KomgaDownloadResult(bool Success, string? ErrorMessage = null);
public sealed record KomgaDownloadProgress(long DownloadedBytes, long? TotalBytes);

/// <summary>
/// The answer to a (conditional) thumbnail request
/// </summary>
/// <param name="NotModified">304: the thumbnail with the ETag that was sent is still current</param>
/// <param name="Bytes">The thumbnail (200), null for 304 or an error</param>
/// <param name="ETag">The validator of the returned thumbnail, null when the server sent none</param>
public sealed record KomgaThumbnailResponse(bool NotModified, byte[]? Bytes, string? ETag);

/// <summary>
/// What StripWolf found out about a Komga server.
/// </summary>
/// <param name="SupportsSearchListApi">true when the server has POST api/v1/series/list and api/v1/books/list (Komga 1.19.0 and newer)</param>
/// <param name="ServerVersion">The Komga version, only available when the user is an administrator (actuator/info), otherwise null</param>
public sealed record KomgaServerCompatibility(bool SupportsSearchListApi, string? ServerVersion)
{
    /// <summary>
    /// The first Komga version with the POST .../list endpoints, the GET endpoints StripWolf used before were deprecated then
    /// and will be removed in Komga 2.0.0 (https://github.com/gotson/komga/issues/2534).
    /// </summary>
    public const string MinimumRecommendedVersion = "1.19.0";

    /// <summary>
    /// The server works, but only through the deprecated API: the user should update Komga.
    /// </summary>
    public bool NeedsUpdate => !SupportsSearchListApi;

    /// <summary>
    /// The localized "please update Komga" text, or null when the server is recent enough.
    /// </summary>
    public string? GetUpdateHint()
    {
        if (!NeedsUpdate)
        {
            return null;
        }

        return string.IsNullOrWhiteSpace(ServerVersion)
            ? string.Format(Resources.Loc.Instance.KomgaServerNeedsUpdate, MinimumRecommendedVersion)
            : string.Format(Resources.Loc.Instance.KomgaServerNeedsUpdateWithVersion, ServerVersion, MinimumRecommendedVersion);
    }
}

/// <summary>
/// Service for interacting with Komga API
/// </summary>
public partial class KomgaApiService : IDisposable
{
    private HttpClient? _httpClient;
    private KomgaServer? _currentServer;
    private static readonly TimeSpan ConnectionTestTimeout = TimeSpan.FromSeconds(8);

    private readonly Func<HttpMessageHandler>? _handlerFactory;

    // Whether the server has the POST .../list search endpoints (Komga >= 1.19.0).
    // Unknown until the first list call or CheckServerCompatibilityAsync, reset by Configure.
    private const int ListApiUnknown = 0;
    private const int ListApiSupported = 1;
    private const int ListApiUnsupported = 2;
    private int _listApiState = ListApiUnknown;

    // The features and limits of a StripWolf Server (GET api/stripwolf/v1/capabilities), see GetStripWolfCapabilitiesAsync.
    // Null until asked, reset by Configure. Only a clear answer is kept, a failed request is asked again next time.
    private CapabilitiesDto? _stripWolfCapabilities;

    /// <summary>
    /// Largest capabilities answer that is read (the real one has a few hundred bytes)
    /// </summary>
    private const int MaxCapabilitiesBytes = 64 * 1024;

    // Sends the requests to the server's home address while that is reached, null without one
    private HomeAddressHandler? _homeAddress;

    public KomgaApiService()
    {
    }

    /// <summary>
    /// Told when a new <see cref="KomgaServer.HomeKeyHash"/> was read from the server
    /// </summary>
    internal Action<string>? HomeKeyHashChanged { get; init; }

    /// <summary>
    /// The device joined another network: the home address of the server may be reached now, or no longer
    /// </summary>
    internal void OnNetworkChanged() => _homeAddress?.OnNetworkChanged();

    /// <summary>
    /// Tries the home address of the server now; null when it has none
    /// </summary>
    public async Task<HomeAddressStatus?> CheckHomeAddressAsync(CancellationToken cancellationToken = default) =>
        _homeAddress is { } homeAddress ? await homeAddress.CheckAsync(cancellationToken).ConfigureAwait(false) : null;

    /// <summary>
    /// Use a custom HTTP handler instead of the network (used by the tests to mock a Komga server).
    /// The factory is called on every <see cref="Configure"/>, because the previous client (and handler) is disposed.
    /// </summary>
    internal KomgaApiService(Func<HttpMessageHandler> handlerFactory)
    {
        _handlerFactory = handlerFactory;
    }

    /// <summary>
    /// Gets the base URL of the configured server
    /// </summary>
    public string? BaseUrl => _currentServer?.BaseUrl;

    /// <summary>
    /// Gets the ID of the currently configured server, or null if not configured
    /// </summary>
    public int? CurrentServerId => _currentServer?.Id;

    /// <summary>
    /// Gets the thumbnail URL for a series
    /// </summary>
    public string GetSeriesThumbnailUrl(string seriesId)
    {
        return GetAbsoluteApiUrl($"{KnownApiPath}series/{seriesId}/thumbnail");
    }

    /// <summary>
    /// Gets the thumbnail URL for a book
    /// </summary>
    public string GetBookThumbnailUrl(string bookId)
    {
        return GetAbsoluteApiUrl($"{KnownApiPath}books/{bookId}/thumbnail");
    }

    /// <summary>
    /// Gets whether the service is configured with a server
    /// </summary>
    public bool IsConfigured => _currentServer is not null && _httpClient is not null;

    /// <summary>
    /// Configures the service with a Komga server
    /// </summary>
    public void Configure(KomgaServer server)
    {
        _currentServer = server;
        Volatile.Write(ref _listApiState, ListApiUnknown);
        _stripWolfCapabilities = null;
        
        HttpMessageHandler messageHandler;
        if (_handlerFactory is not null)
        {
            messageHandler = _handlerFactory();
        }
        else
        {
            var handler = new HttpClientHandler
            {
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
                UseCookies = true,
                CookieContainer = new CookieContainer()
            };

            if (server.BypassSslValidation)
            {
                handler.ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator;
            }

            // The extra thread hop is only needed for Android's native handler (NetworkOnMainThreadException),
            // on the other platforms it just costs a thread pool hop per request.
            messageHandler = OperatingSystem.IsAndroid() ? new BackgroundHttpHandler(handler) : handler;
        }
        
        var baseAddress = new Uri(NormalizeServerBaseUrl(server.BaseUrl).TrimEnd('/') + "/");

        // A StripWolf Server gets every Komga request on its own API; Komga (and a server whose type isn't stored yet) stays on the Komga API
        _homeAddress = null;
        if (server.Type == ServerType.StripWolf)
        {
            if (!string.IsNullOrEmpty(server.HomeUrl))
            {
                messageHandler = _homeAddress = new HomeAddressHandler(baseAddress, server.HomeUrl, server.HomeKeyHash,
                    headers => AddCredentials(headers, server), HomeKeyHashChanged, messageHandler);
            }

            messageHandler = new StripWolfApiRouter(baseAddress.IsAbsoluteUri ? baseAddress.AbsolutePath : "/", messageHandler);
        }

        _httpClient?.Dispose();
        _httpClient = new HttpClient(messageHandler)
        {
            BaseAddress = baseAddress,
            // Was 20 minutes, which made every call against an unreachable server hang for that long.
            // Book downloads use HttpCompletionOption.ResponseHeadersRead, the timeout then only covers the time
            // until the response headers arrive, not the download of the body.
            Timeout = TimeSpan.FromMinutes(2)
        };
        
        _httpClient.DefaultRequestHeaders.Accept.Clear();
        _httpClient.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        AddCredentials(_httpClient.DefaultRequestHeaders, server);
    }

    /// <summary>
    /// Adds what the server asks of every request: the custom headers and the API key, or the user name and password
    /// </summary>
    private static void AddCredentials(HttpRequestHeaders headers, KomgaServer server)
    {
        // Add custom headers
        foreach (var header in server.CustomHeaders)
        {
            if (!string.IsNullOrWhiteSpace(header.Name) && !string.IsNullOrWhiteSpace(header.Value))
            {
                headers.TryAddWithoutValidation(header.Name, header.Value);
            }
        }

        // Set up authentication
        if (!string.IsNullOrEmpty(server.ApiKey))
        {
            // API Key authentication (preferred)
            headers.Remove("X-API-Key");
            headers.Add("X-API-Key", server.ApiKey);
            headers.Authorization = null;
        }
        else if (!string.IsNullOrEmpty(server.Username))
        {
            // Fallback to Basic authentication
            var credentials = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{server.Username}:{server.Password}"));
            headers.Authorization = new AuthenticationHeaderValue("Basic", credentials);
            headers.Remove("X-API-Key");
        }
    }

    /// <summary>
    /// Tests the connection to the Komga server
    /// </summary>
    public async Task<bool> TestConnectionAsync(CancellationToken cancellationToken = default)
    {
        var result = await TestConnectionWithDetailsAsync(cancellationToken);
        return result.Success;
    }

    /// <summary>
    /// Tests the connection to the Komga server and returns diagnostics for failures.
    /// </summary>
    public async Task<(bool Success, string? ErrorMessage)> TestConnectionWithDetailsAsync(CancellationToken cancellationToken = default)
    {
        if (!IsConfigured)
        {
            return (false, Resources.Loc.Instance.ConnectionTestNotConfigured);
        }

        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(ConnectionTestTimeout);

            using var response = await _httpClient!.GetAsync("api/v1/libraries", HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token);
            if (response.IsSuccessStatusCode)
            {
                return (true, null);
            }

            var statusCodeText = $"{(int)response.StatusCode} {response.ReasonPhrase}".Trim();
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                statusCodeText += " (check server URL; use the Komga base URL without /api or /api/v1)";
            }

            return (false, statusCodeText);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return (false, Resources.Loc.Instance.ConnectionTestCancelled);
        }
        catch (OperationCanceledException)
        {
            return (false, string.Format(Resources.Loc.Instance.ConnectionTestTimedOut, ConnectionTestTimeout.TotalSeconds.ToString("0")));
        }
        catch (Exception ex)
        {
            Logger.Error("Komga server connection check failed", ex);
            return (false, ex.Message);
        }
    }

    #region Libraries

    /// <summary>
    /// Gets all libraries from Komga
    /// </summary>
    public async Task<List<KomgaLibrary>> GetLibrariesAsync()
    {
        EnsureConfigured();
        
        using var response = await _httpClient!.GetAsync("api/v1/libraries", HttpCompletionOption.ResponseHeadersRead);
        response.EnsureSuccessStatusCode();
        
        using var stream = await response.Content.ReadAsStreamAsync();
        return await JsonSerializer.DeserializeAsync(stream, StripWolfJsonContext.Default.ListKomgaLibrary) ?? [];
    }

    #endregion

    #region Series

    /// <summary>
    /// Gets all series with pagination
    /// </summary>
    public async Task<KomgaPage<KomgaSeries>> GetSeriesAsync(int page = 0, int size = 20, string? libraryId = null, string? searchPrefix = null)
    {
        EnsureConfigured();
        
        var paging = $"page={page}&size={size}&sort=metadata.titleSort,asc";
        var body = BuildSearchBody(writer =>
        {
            var conditions = new List<Action<Utf8JsonWriter>>();
            if (!string.IsNullOrEmpty(libraryId))
            {
                string library = libraryId;
                conditions.Add(w => WriteCondition(w, "libraryId", "is", library));
            }
            if (!string.IsNullOrEmpty(searchPrefix))
            {
                string prefix = searchPrefix;
                if (prefix == "0-9")
                {
                    conditions.Add(w => WriteAnyOf(w, Enumerable.Range(0, 10)
                        .Select(digit => (Action<Utf8JsonWriter>)(d => WriteCondition(d, "title", "beginsWith", digit.ToString(System.Globalization.CultureInfo.InvariantCulture))))));
                }
                else
                {
                    conditions.Add(w => WriteCondition(w, "title", "beginsWith", prefix));
                }
            }
            WriteConditions(writer, conditions);
        });

        var url = $"api/v1/series?{paging}";
        if (!string.IsNullOrEmpty(libraryId))
        {
            url += $"&library_id={libraryId}";
        }
        if (!string.IsNullOrEmpty(searchPrefix))
        {
            // Use regex for precise "starts with" filtering
            string regex;
            if (searchPrefix == "0-9")
            {
                regex = "^[0-9].*";
            }
            else
            {
                // Escape the prefix: characters like "(", "[", "+" or "." are regex syntax (Komga evaluates a Java regex)
                regex = "^" + System.Text.RegularExpressions.Regex.Escape(searchPrefix) + ".*";
            }
            // Komga expects search_regex format: regex,field
            url += $"&search_regex={Uri.EscapeDataString(regex + ",TITLE")}";
        }
        
        using var response = await SendListRequestAsync($"api/v1/series/list?{paging}", body, url);
        response.EnsureSuccessStatusCode();
        
        using var stream = await response.Content.ReadAsStreamAsync();
        return await JsonSerializer.DeserializeAsync(stream, StripWolfJsonContext.Default.KomgaPageKomgaSeries) ?? new KomgaPage<KomgaSeries>();
    }

    /// <summary>
    /// Searches for series by name
    /// </summary>
    public async Task<KomgaPage<KomgaSeries>> SearchSeriesAsync(string searchQuery, int page = 0, int size = 20)
    {
        EnsureConfigured();
        
        var encodedQuery = Uri.EscapeDataString(searchQuery);
        var url = $"api/v1/series?page={page}&size={size}&search={encodedQuery}";
        var body = BuildSearchBody(writer => writer.WriteString("fullTextSearch", searchQuery));
        
        using var response = await SendListRequestAsync($"api/v1/series/list?page={page}&size={size}", body, url);
        response.EnsureSuccessStatusCode();
        
        using var stream = await response.Content.ReadAsStreamAsync();
        return await JsonSerializer.DeserializeAsync(stream, StripWolfJsonContext.Default.KomgaPageKomgaSeries) ?? new KomgaPage<KomgaSeries>();
    }

    /// <summary>
    /// Searches for books by name
    /// </summary>
    public async Task<KomgaPage<KomgaBook>> SearchBooksAsync(string searchQuery, int page = 0, int size = 20)
    {
        EnsureConfigured();
        
        var encodedQuery = Uri.EscapeDataString(searchQuery);
        var url = $"api/v1/books?page={page}&size={size}&search={encodedQuery}";
        var body = BuildSearchBody(writer => writer.WriteString("fullTextSearch", searchQuery));
        
        using var response = await SendListRequestAsync($"api/v1/books/list?page={page}&size={size}", body, url);
        response.EnsureSuccessStatusCode();
        
        using var stream = await response.Content.ReadAsStreamAsync();
        return await JsonSerializer.DeserializeAsync(stream, StripWolfJsonContext.Default.KomgaPageKomgaBook) ?? new KomgaPage<KomgaBook>();
    }

    /// <summary>
    /// Gets a specific series by ID
    /// </summary>
    public async Task<KomgaSeries?> GetSeriesAsync(string seriesId)
    {
        EnsureConfigured();
        
        using var response = await _httpClient!.GetAsync($"api/v1/series/{seriesId}", HttpCompletionOption.ResponseHeadersRead);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
        
        response.EnsureSuccessStatusCode();
        
        using var stream = await response.Content.ReadAsStreamAsync();
        return await JsonSerializer.DeserializeAsync(stream, StripWolfJsonContext.Default.KomgaSeries);
    }

    /// <summary>
    /// Gets the series thumbnail, conditionally: with an ETag the server answers 304 when the thumbnail didn't change
    /// </summary>
    /// <param name="thumbnailId">StripWolf Server: the series' <see cref="KomgaSeries.ThumbnailId"/>, sent as <c>?v=</c> so the
    /// server answers with a cover that may be cached for good (null for Komga)</param>
    public Task<KomgaThumbnailResponse> GetSeriesThumbnailAsync(string seriesId, string? eTag, CancellationToken cancellationToken = default, string? thumbnailId = null)
    {
        return GetThumbnailAsync(WithVersion($"api/v1/series/{seriesId}/thumbnail", thumbnailId), eTag, cancellationToken);
    }

    /// <summary>
    /// Gets series thumbnail
    /// </summary>
    public async Task<byte[]?> GetSeriesThumbnailAsync(string seriesId, CancellationToken cancellationToken = default)
    {
        EnsureConfigured();

        using var request = new HttpRequestMessage(HttpMethod.Get, $"api/v1/series/{seriesId}/thumbnail");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("*/*"));
        using var response = await _httpClient!.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return null;
        }
        
        return await response.Content.ReadAsByteArrayAsync(cancellationToken);
    }

    #endregion

    #region Books

    /// <summary>
    /// Gets books for a series with pagination
    /// </summary>
    public async Task<KomgaPage<KomgaBook>> GetBooksForSeriesAsync(string seriesId, int page = 0, int size = 20)
    {
        EnsureConfigured();
        
        // The deprecated endpoint sorted by number by default, the list endpoint needs it explicitly
        var body = BuildSearchBody(writer => WriteConditions(writer, [w => WriteCondition(w, "seriesId", "is", seriesId)]));
        using var response = await SendListRequestAsync(
            $"api/v1/books/list?page={page}&size={size}&sort=metadata.numberSort,asc",
            body,
            $"api/v1/series/{seriesId}/books?page={page}&size={size}");
        response.EnsureSuccessStatusCode();
        
        using var stream = await response.Content.ReadAsStreamAsync();
        return await JsonSerializer.DeserializeAsync(stream, StripWolfJsonContext.Default.KomgaPageKomgaBook) ?? new KomgaPage<KomgaBook>();
    }

    /// <summary>
    /// Gets all books for a series across all pages.
    /// </summary>
    public async Task<List<KomgaBook>> GetAllBooksForSeriesAsync(string seriesId, int pageSize = 100)
    {
        EnsureConfigured();

        var books = new List<KomgaBook>();
        var page = 0;

        while (true)
        {
            var result = await GetBooksForSeriesAsync(seriesId, page, pageSize);
            books.AddRange(result.Content);

            if (result.Last)
            {
                break;
            }

            page++;
        }

        return books;
    }

    /// <summary>
    /// Gets all books with pagination
    /// </summary>
    public async Task<KomgaPage<KomgaBook>> GetBooksAsync(int page = 0, int size = 20, string? libraryId = null)
    {
        EnsureConfigured();
        
        var url = $"api/v1/books?page={page}&size={size}";
        if (!string.IsNullOrEmpty(libraryId))
        {
            url += $"&library_id={libraryId}";
        }
        var body = BuildSearchBody(writer =>
        {
            if (!string.IsNullOrEmpty(libraryId))
            {
                string library = libraryId;
                WriteConditions(writer, [w => WriteCondition(w, "libraryId", "is", library)]);
            }
        });
        
        using var response = await SendListRequestAsync($"api/v1/books/list?page={page}&size={size}", body, url);
        response.EnsureSuccessStatusCode();
        
        using var stream = await response.Content.ReadAsStreamAsync();
        return await JsonSerializer.DeserializeAsync(stream, StripWolfJsonContext.Default.KomgaPageKomgaBook) ?? new KomgaPage<KomgaBook>();
    }

    /// <summary>
    /// Gets a specific book by ID
    /// </summary>
    public async Task<KomgaBook?> GetBookAsync(string bookId)
    {
        EnsureConfigured();
        
        using var response = await _httpClient!.GetAsync($"api/v1/books/{bookId}", HttpCompletionOption.ResponseHeadersRead);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
        
        response.EnsureSuccessStatusCode();
        
        using var stream = await response.Content.ReadAsStreamAsync();
        return await JsonSerializer.DeserializeAsync(stream, StripWolfJsonContext.Default.KomgaBook);
    }

    /// <summary>
    /// How many series one POST api/v1/books/list of <see cref="GetBooksOfSeriesAsync"/> asks for
    /// </summary>
    internal const int SeriesPerBooksListRequest = 20;

    /// <summary>
    /// Gets the books of several series with POST api/v1/books/list (anyOf seriesId), a few requests instead of one
    /// GET api/v1/books/{id} per book. Komga has no condition for book ids, so the series of the wanted books are used.
    /// </summary>
    /// <returns>The books by id, null when the server is older than Komga 1.19.0 and has no list API</returns>
    public async Task<Dictionary<string, KomgaBook>?> GetBooksOfSeriesAsync(IReadOnlyCollection<string> seriesIds, int pageSize = 200, CancellationToken cancellationToken = default)
    {
        EnsureConfigured();

        var books = new Dictionary<string, KomgaBook>(StringComparer.Ordinal);
        foreach (var chunk in seriesIds.Where(id => !string.IsNullOrEmpty(id)).Distinct(StringComparer.Ordinal).Chunk(SeriesPerBooksListRequest))
        {
            var body = BuildSearchBody(writer => WriteConditions(writer,
                [w => WriteAnyOf(w, chunk.Select(seriesId => (Action<Utf8JsonWriter>)(c => WriteCondition(c, "seriesId", "is", seriesId))))]));
            for (var page = 0; ; page++)
            {
                using var response = await TrySendListRequestAsync(
                    $"api/v1/books/list?page={page}&size={pageSize}&sort=metadata.numberSort,asc", body, cancellationToken);
                if (response is null)
                {
                    return null;
                }
                response.EnsureSuccessStatusCode();

                await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
                var result = await JsonSerializer.DeserializeAsync(stream, StripWolfJsonContext.Default.KomgaPageKomgaBook, cancellationToken);
                if (result is null)
                {
                    break;
                }

                foreach (var book in result.Content)
                {
                    books[book.Id] = book;
                }

                if (result.Last || result.Content.Count == 0)
                {
                    break;
                }
            }
        }

        return books;
    }

    /// <summary>
    /// Gets the book thumbnail, conditionally: with an ETag the server answers 304 when the thumbnail didn't change
    /// </summary>
    /// <param name="thumbnailId">StripWolf Server: the book's <see cref="KomgaBook.ThumbnailId"/>, sent as <c>?v=</c> so the
    /// server answers with a cover that may be cached for good (null for Komga)</param>
    public Task<KomgaThumbnailResponse> GetBookThumbnailAsync(string bookId, string? eTag, CancellationToken cancellationToken = default, string? thumbnailId = null)
    {
        return GetThumbnailAsync(WithVersion($"api/v1/books/{bookId}/thumbnail", thumbnailId), eTag, cancellationToken);
    }

    private static string WithVersion(string url, string? thumbnailId)
    {
        return string.IsNullOrEmpty(thumbnailId) ? url : $"{url}?v={Uri.EscapeDataString(thumbnailId)}";
    }

    private async Task<KomgaThumbnailResponse> GetThumbnailAsync(string url, string? eTag, CancellationToken cancellationToken)
    {
        EnsureConfigured();

        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("*/*"));
        if (!string.IsNullOrEmpty(eTag) && EntityTagHeaderValue.TryParse(eTag, out var entityTag))
        {
            request.Headers.IfNoneMatch.Add(entityTag);
        }

        using var response = await _httpClient!.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotModified)
        {
            return new KomgaThumbnailResponse(true, null, response.Headers.ETag?.ToString() ?? eTag);
        }

        if (!response.IsSuccessStatusCode)
        {
            return new KomgaThumbnailResponse(false, null, null);
        }

        var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken);
        return new KomgaThumbnailResponse(false, bytes, response.Headers.ETag?.ToString());
    }

    /// <summary>
    /// Gets book thumbnail
    /// </summary>
    public async Task<byte[]?> GetBookThumbnailAsync(string bookId, CancellationToken cancellationToken = default)
    {
        EnsureConfigured();

        using var request = new HttpRequestMessage(HttpMethod.Get, $"api/v1/books/{bookId}/thumbnail");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("*/*"));
        using var response = await _httpClient!.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return null;
        }
        
        return await response.Content.ReadAsByteArrayAsync(cancellationToken);
    }

    /// <summary>
    /// Gets page information for a book
    /// </summary>
    public async Task<List<KomgaPageInfo>> GetBookPagesAsync(string bookId)
    {
        EnsureConfigured();
        
        using var response = await _httpClient!.GetAsync($"api/v1/books/{bookId}/pages", HttpCompletionOption.ResponseHeadersRead);
        response.EnsureSuccessStatusCode();
        
        using var stream = await response.Content.ReadAsStreamAsync();
        return await JsonSerializer.DeserializeAsync(stream, StripWolfJsonContext.Default.ListKomgaPageInfo) ?? [];
    }

    /// <summary>
    /// The pages of a book that a StripWolf Server marks with <c>skip</c> (repeated pages such as a scanner's credit page, which
    /// its admin chose to leave out): <c>GET api/stripwolf/v1/books/{id}/pages</c>. Komga and servers without the
    /// <see cref="StripWolfFeatures.RepeatedPages"/> feature are not asked.
    /// </summary>
    /// <param name="bookId">The server's book id</param>
    /// <param name="localPageCount">The page count of the local copy: the marks are page numbers, so they are only used when the
    /// server counts the same pages</param>
    /// <returns>The 0-based indexes of the pages to skip in order, empty when none; null when the server wasn't asked, didn't
    /// answer or counts a different number of pages</returns>
    public async Task<IReadOnlyList<int>?> GetStripWolfSkippedPagesAsync(string bookId, int localPageCount, CancellationToken cancellationToken = default)
    {
        if (localPageCount <= 0 || await GetStripWolfCapabilitiesAsync(cancellationToken).ConfigureAwait(false) is not { } capabilities
            || !capabilities.HasFeature(StripWolfFeatures.RepeatedPages) || _httpClient is not { } httpClient)
        {
            return null;
        }

        using var response = await httpClient.GetAsync($"{StripWolfApiRouter.StripWolfApiPath}books/{Uri.EscapeDataString(bookId)}/pages",
            HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            return null;
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        var pages = await JsonSerializer.DeserializeAsync(stream, StripWolf.Server.Contracts.Json.KomgaJsonContext.Default.ListPageDto, cancellationToken).ConfigureAwait(false);
        if (pages is null || pages.Count != localPageCount)
        {
            return null;
        }

        return pages.Where(page => page.Skip && page.Number >= 1 && page.Number <= localPageCount)
            .Select(page => page.Number - 1)
            .Distinct()
            .Order()
            .ToList();
    }

    /// <summary>
    /// Gets a specific page image from a book
    /// </summary>
    public async Task<byte[]?> GetBookPageAsync(string bookId, int pageNumber)
    {
        EnsureConfigured();
        
        using var response = await _httpClient!.GetAsync($"api/v1/books/{bookId}/pages/{pageNumber}", HttpCompletionOption.ResponseHeadersRead);
        if (!response.IsSuccessStatusCode)
        {
            return null;
        }
        
        return await response.Content.ReadAsByteArrayAsync();
    }

    /// <summary>
    /// Downloads a book file
    /// </summary>
    public async Task<Stream?> DownloadBookAsync(string bookId)
    {
        EnsureConfigured();
        
        using var request = new HttpRequestMessage(HttpMethod.Get, $"api/v1/books/{bookId}/file");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("*/*"));
        
        // The response is not disposed on success: the caller owns the returned content stream
        var response = await _httpClient!.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
        if (!response.IsSuccessStatusCode)
        {
            response.Dispose();
            return null;
        }
        
        return await response.Content.ReadAsStreamAsync();
    }

    private static string GetDownloadValidatorPath(string partialPath) => partialPath + ".validator";

    /// <summary>
    /// Reads the If-Range validator stored next to a .partial download, or null when there is none.
    /// </summary>
    private static RangeConditionHeaderValue? ReadDownloadValidator(string partialPath)
    {
        try
        {
            var validatorPath = GetDownloadValidatorPath(partialPath);
            if (!File.Exists(validatorPath))
            {
                return null;
            }

            var value = File.ReadAllText(validatorPath).Trim();
            if (value.StartsWith("etag:", StringComparison.Ordinal) &&
                EntityTagHeaderValue.TryParse(value["etag:".Length..], out var entityTag) &&
                !entityTag.IsWeak)
            {
                return new RangeConditionHeaderValue(entityTag);
            }

            if (value.StartsWith("date:", StringComparison.Ordinal) &&
                DateTimeOffset.TryParse(value["date:".Length..], System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AssumeUniversal, out var lastModified))
            {
                return new RangeConditionHeaderValue(lastModified);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }

        return null;
    }

    /// <summary>
    /// Stores the strong ETag (or Last-Modified) of the first response, so a later resume can use If-Range.
    /// </summary>
    private static RangeConditionHeaderValue? WriteDownloadValidator(string partialPath, HttpResponseMessage response)
    {
        var validatorPath = GetDownloadValidatorPath(partialPath);
        try
        {
            // If-Range only allows strong entity tags
            if (response.Headers.ETag is { IsWeak: false } entityTag)
            {
                File.WriteAllText(validatorPath, "etag:" + entityTag.Tag);
                return new RangeConditionHeaderValue(entityTag);
            }

            if (response.Content.Headers.LastModified is { } lastModified)
            {
                File.WriteAllText(validatorPath, "date:" + lastModified.ToString("R", System.Globalization.CultureInfo.InvariantCulture));
                return new RangeConditionHeaderValue(lastModified);
            }

            // No validator: the download can still continue in this session, but a .partial is not resumed later
            DeleteDownloadValidator(partialPath);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }

        return null;
    }

    private static void DeleteDownloadValidator(string partialPath)
    {
        try
        {
            File.Delete(GetDownloadValidatorPath(partialPath));
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    /// <summary>
    /// Downloads a book file to a local path using System.IO.Pipelines for maximum performance.
    /// </summary>
    /// <remarks>
    /// The download runs on the thread pool: it is started from the UI, and without this every read of the response
    /// stream continued on the UI thread. Those continuations are dispatched with a low priority, roughly one per
    /// rendered frame, which limited the download to a network packet per frame (around 100 KB/s).
    /// </remarks>
    public Task<KomgaDownloadResult> DownloadBookToFileAsync(
        string bookId,
        string outputPath,
        IProgress<double>? progress = null,
        IProgress<KomgaDownloadProgress>? detailedProgress = null,
        CancellationToken cancellationToken = default)
    {
        EnsureConfigured();
        return Task.Run(() => DownloadBookToFileCoreAsync(bookId, outputPath, progress, detailedProgress, cancellationToken), cancellationToken);
    }

    private async Task<KomgaDownloadResult> DownloadBookToFileCoreAsync(
        string bookId,
        string outputPath,
        IProgress<double>? progress,
        IProgress<KomgaDownloadProgress>? detailedProgress,
        CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
        var partialPath = outputPath + ".partial";
        const int maxAttempts = 4;
        const long chunkSize = 4L * 1024L * 1024L;
        string? lastErrorMessage = null;
        var downloadedBytes = File.Exists(partialPath)
            ? new FileInfo(partialPath).Length
            : 0L;

        // Resuming a .partial file is only safe when we can ask the server to confirm the file didn't change in the
        // meantime (If-Range with the ETag/Last-Modified of the first response). Before, any existing .partial was
        // resumed blindly, which produces a corrupt archive when the book was replaced on the server.
        var downloadValidator = ReadDownloadValidator(partialPath);
        if (downloadedBytes > 0 && downloadValidator is null)
        {
            File.Delete(partialPath);
            downloadedBytes = 0;
        }

        long? totalBytes = null;
        double lastReportedProgress = -1;

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (totalBytes.HasValue && downloadedBytes >= totalBytes.Value)
            {
                File.Move(partialPath, outputPath, true);
                DeleteDownloadValidator(partialPath);
                progress?.Report(1.0);
                detailedProgress?.Report(new KomgaDownloadProgress(downloadedBytes, totalBytes));
                return new KomgaDownloadResult(true);
            }

            var currentChunkStart = downloadedBytes;
            for (var attempt = 1; attempt <= maxAttempts; attempt++)
            {
                if (attempt > 1)
                {
                    // A failed attempt can have written part of the chunk: continue after the bytes on disk,
                    // requesting the old range again appended those bytes a second time
                    downloadedBytes = File.Exists(partialPath) ? new FileInfo(partialPath).Length : 0;
                    currentChunkStart = downloadedBytes;
                }

                try
                {
                    using var request = new HttpRequestMessage(HttpMethod.Get, $"api/v1/books/{bookId}/file");
                    request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("*/*"));
                    request.Headers.Range = new RangeHeaderValue(currentChunkStart, currentChunkStart + chunkSize - 1);
                    if (currentChunkStart > 0 && downloadValidator is not null)
                    {
                        // The server answers with the complete file (200) instead of the range when it changed,
                        // which is handled below by restarting the download
                        request.Headers.IfRange = downloadValidator;
                    }

                    using var response = await _httpClient!.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
                    if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
                    {
                        var completeLength = response.Content.Headers.ContentRange?.Length;
                        if (completeLength.HasValue && downloadedBytes >= completeLength.Value)
                        {
                            File.Move(partialPath, outputPath, true);
                            DeleteDownloadValidator(partialPath);
                            progress?.Report(1.0);
                            detailedProgress?.Report(new KomgaDownloadProgress(downloadedBytes, completeLength));
                            return new KomgaDownloadResult(true);
                        }

                        downloadedBytes = 0;
                        totalBytes = null;
                        lastReportedProgress = -1;
                        File.Delete(partialPath);
                        DeleteDownloadValidator(partialPath);
                        break;
                    }

                    if (!response.IsSuccessStatusCode)
                    {
                        lastErrorMessage = string.Format(Resources.Loc.Instance.KomgaDownloadHttpError, (int)response.StatusCode, response.ReasonPhrase ?? response.StatusCode.ToString());
                        if (attempt < maxAttempts && IsTransientStatusCode(response.StatusCode))
                        {
                            await Task.Delay(TimeSpan.FromSeconds(Math.Pow(2, attempt)), cancellationToken);
                            continue;
                        }

                        return new KomgaDownloadResult(false, lastErrorMessage);
                    }

                    var responseIsPartial = response.StatusCode == HttpStatusCode.PartialContent;
                    if (!responseIsPartial)
                    {
                        // A 200 is always the complete file: the server doesn't support ranges (Komga streams the
                        // file and ignores Range), or the file changed (If-Range). Write it from the start; before,
                        // a retry after a broken connection appended the complete file to the bytes already written,
                        // and a changed file threw away this response only to request it again.
                        downloadedBytes = 0;
                        currentChunkStart = 0;
                        totalBytes = null;
                        lastReportedProgress = -1;
                    }
                    if (currentChunkStart == 0)
                    {
                        downloadValidator = WriteDownloadValidator(partialPath, response);
                    }

                    var serverTotalBytes = response.Content.Headers.ContentRange?.Length;
                    if (serverTotalBytes.HasValue)
                    {
                        totalBytes = serverTotalBytes.Value;
                    }
                    else if (!responseIsPartial && response.Content.Headers.ContentLength.HasValue)
                    {
                        totalBytes = response.Content.Headers.ContentLength.Value;
                    }

                    if (totalBytes.HasValue && downloadedBytes > 0 && progress is not null)
                    {
                        var existingProgress = (double)downloadedBytes / totalBytes.Value;
                        if (existingProgress - lastReportedProgress >= 0.01)
                        {
                            progress.Report(existingProgress);
                            detailedProgress?.Report(new KomgaDownloadProgress(downloadedBytes, totalBytes));
                            lastReportedProgress = existingProgress;
                        }
                    }

                    var bytesReadThisChunk = 0L;
                    await using var contentStream = await response.Content.ReadAsStreamAsync(cancellationToken);
                    await using var fileStream = new FileStream(partialPath, downloadedBytes > 0 ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.None, 81920, true);
                    var reader = PipeReader.Create(contentStream, new StreamPipeReaderOptions(bufferSize: 64 * 1024, minimumReadSize: 16 * 1024, leaveOpen: false));
                    var writer = PipeWriter.Create(fileStream, new StreamPipeWriterOptions(minimumBufferSize: 64 * 1024, leaveOpen: false));
                    Exception? copyException = null;
                    try
                    {
                        while (true)
                        {
                            var result = await reader.ReadAsync(cancellationToken);
                            var buffer = result.Buffer;

                            if (buffer.IsEmpty && result.IsCompleted)
                            {
                                break;
                            }

                            foreach (var segment in buffer)
                            {
                                var destination = writer.GetSpan(segment.Length);
                                segment.Span.CopyTo(destination);
                                writer.Advance(segment.Length);
                                bytesReadThisChunk += segment.Length;

                                if (totalBytes.HasValue && progress is not null)
                                {
                                    var currentProgress = (double)(downloadedBytes + bytesReadThisChunk) / totalBytes.Value;
                                    if (currentProgress - lastReportedProgress >= 0.01 || currentProgress >= 1.0)
                                    {
                                        progress.Report(currentProgress);
                                        detailedProgress?.Report(new KomgaDownloadProgress(downloadedBytes + bytesReadThisChunk, totalBytes));
                                        lastReportedProgress = currentProgress;
                                    }
                                }
                            }

                            reader.AdvanceTo(buffer.End);
                            var flushResult = await writer.FlushAsync(cancellationToken);
                            if (flushResult.IsCompleted)
                            {
                                break;
                            }

                            if (result.IsCompleted)
                            {
                                break;
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        copyException = ex;
                        throw;
                    }
                    finally
                    {
                        await writer.CompleteAsync(copyException);
                        await reader.CompleteAsync(copyException);
                    }

                    downloadedBytes += bytesReadThisChunk;
                    if (bytesReadThisChunk == 0)
                    {
                        return new KomgaDownloadResult(false, Resources.Loc.Instance.KomgaDownloadEmptyChunk);
                    }

                    if (!responseIsPartial || (totalBytes.HasValue && downloadedBytes >= totalBytes.Value))
                    {
                        File.Move(partialPath, outputPath, true);
                        DeleteDownloadValidator(partialPath);
                        progress?.Report(1.0);
                        detailedProgress?.Report(new KomgaDownloadProgress(downloadedBytes, totalBytes));
                        return new KomgaDownloadResult(true);
                    }

                    break;
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && attempt < maxAttempts)
                {
                    lastErrorMessage = Resources.Loc.Instance.KomgaDownloadTimedOut;
                    await Task.Delay(TimeSpan.FromSeconds(Math.Pow(2, attempt)), cancellationToken);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    return new KomgaDownloadResult(false, lastErrorMessage ?? "Download timed out while reading data from the server.");
                }
                catch (HttpRequestException ex) when (attempt < maxAttempts)
                {
                    lastErrorMessage = ex.Message;
                    if (TryFinalizeDownloadFromPartial(partialPath, outputPath, totalBytes, ref downloadedBytes, progress, detailedProgress))
                    {
                        return new KomgaDownloadResult(true);
                    }

                    await Task.Delay(TimeSpan.FromSeconds(Math.Pow(2, attempt)), cancellationToken);
                }
                catch (IOException ex) when (attempt < maxAttempts)
                {
                    lastErrorMessage = ex.Message;
                    if (TryFinalizeDownloadFromPartial(partialPath, outputPath, totalBytes, ref downloadedBytes, progress, detailedProgress))
                    {
                        return new KomgaDownloadResult(true);
                    }

                    await Task.Delay(TimeSpan.FromSeconds(Math.Pow(2, attempt)), cancellationToken);
                }
                catch (HttpRequestException ex)
                {
                    lastErrorMessage = ex.Message;
                    if (TryFinalizeDownloadFromPartial(partialPath, outputPath, totalBytes, ref downloadedBytes, progress, detailedProgress))
                    {
                        return new KomgaDownloadResult(true);
                    }

                    return new KomgaDownloadResult(false, lastErrorMessage);
                }
                catch (IOException ex)
                {
                    lastErrorMessage = ex.Message;
                    if (TryFinalizeDownloadFromPartial(partialPath, outputPath, totalBytes, ref downloadedBytes, progress, detailedProgress))
                    {
                        return new KomgaDownloadResult(true);
                    }

                    return new KomgaDownloadResult(false, lastErrorMessage);
                }
            }
        }
    }

    private static bool TryFinalizeDownloadFromPartial(
        string partialPath,
        string outputPath,
        long? totalBytes,
        ref long downloadedBytes,
        IProgress<double>? progress,
        IProgress<KomgaDownloadProgress>? detailedProgress)
    {
        if (!File.Exists(partialPath))
        {
            return false;
        }

        var partialLength = new FileInfo(partialPath).Length;
        if (partialLength > downloadedBytes)
        {
            downloadedBytes = partialLength;
        }

        if (!totalBytes.HasValue || partialLength < totalBytes.Value)
        {
            return false;
        }

        File.Move(partialPath, outputPath, true);

        DeleteDownloadValidator(partialPath);
        progress?.Report(1.0);
        detailedProgress?.Report(new KomgaDownloadProgress(partialLength, totalBytes));
        return true;
    }

    private static bool IsTransientStatusCode(HttpStatusCode statusCode)
    {
        return statusCode is HttpStatusCode.RequestTimeout or
            HttpStatusCode.TooManyRequests or
            HttpStatusCode.BadGateway or
            HttpStatusCode.ServiceUnavailable or
            HttpStatusCode.GatewayTimeout;
    }

    #endregion

    #region Read Progress

    /// <summary>
    /// Updates read progress for a book on Komga
    /// </summary>
    public async Task<bool> UpdateReadProgressAsync(string bookId, int page, bool completed = false)
    {
        EnsureConfigured();
        
        var payload = new KomgaReadProgressUpdate
        {
            Page = page,
            Completed = completed
        };
        
        var json = JsonSerializer.Serialize(payload, StripWolfJsonContext.Default.KomgaReadProgressUpdate);
        var content = new StringContent(json, Encoding.UTF8, "application/json");
        
        using var response = await _httpClient!.PatchAsync($"api/v1/books/{bookId}/read-progress", content);
        return response.IsSuccessStatusCode;
    }

    /// <summary>
    /// Marks a book as read on Komga
    /// </summary>
    public async Task<bool> MarkBookAsReadAsync(string bookId, int page = 0)
    {
        EnsureConfigured();
        
        return await UpdateReadProgressAsync(bookId, page, completed: true);
    }

    /// <summary>
    /// Deletes read progress for a book on Komga
    /// </summary>
    public async Task<bool> DeleteReadProgressAsync(string bookId)
    {
        EnsureConfigured();
        
        using var response = await _httpClient!.DeleteAsync($"api/v1/books/{bookId}/read-progress");
        return response.IsSuccessStatusCode;
    }

    #endregion

    #region Read Lists

    /// <summary>
    /// Gets all read lists with pagination
    /// </summary>
    public async Task<KomgaPage<KomgaReadList>> GetReadListsAsync(int page = 0, int size = 20)
    {
        EnsureConfigured();
        
        var url = $"api/v1/readlists?page={page}&size={size}";
        
        using var response = await _httpClient!.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
        response.EnsureSuccessStatusCode();
        
        using var stream = await response.Content.ReadAsStreamAsync();
        return await JsonSerializer.DeserializeAsync(stream, StripWolfJsonContext.Default.KomgaPageKomgaReadList) ?? new KomgaPage<KomgaReadList>();
    }

    /// <summary>
    /// Gets all read lists across all pages.
    /// </summary>
    public async Task<List<KomgaReadList>> GetAllReadListsAsync(int pageSize = 100)
    {
        EnsureConfigured();

        var readLists = new List<KomgaReadList>();
        var page = 0;

        while (true)
        {
            var result = await GetReadListsAsync(page, pageSize);
            readLists.AddRange(result.Content);

            if (result.Last)
            {
                break;
            }

            page++;
        }

        return readLists;
    }

    /// <summary>
    /// Gets a specific read list by ID
    /// </summary>
    public async Task<KomgaReadList?> GetReadListAsync(string readListId)
    {
        EnsureConfigured();
        
        using var response = await _httpClient!.GetAsync($"api/v1/readlists/{readListId}", HttpCompletionOption.ResponseHeadersRead);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
        
        response.EnsureSuccessStatusCode();
        
        using var stream = await response.Content.ReadAsStreamAsync();
        return await JsonSerializer.DeserializeAsync(stream, StripWolfJsonContext.Default.KomgaReadList);
    }

    /// <summary>
    /// Updates a read list.
    /// </summary>
    public async Task<bool> UpdateReadListAsync(string readListId, string? name = null, string? summary = null, IReadOnlyCollection<string>? bookIds = null, bool? ordered = null)
    {
        EnsureConfigured();

        var payload = new KomgaReadListUpdate
        {
            Name = name,
            Summary = summary,
            BookIds = bookIds,
            Ordered = ordered
        };

        var json = JsonSerializer.Serialize(payload, StripWolfJsonContext.Default.KomgaReadListUpdate);
        var content = new StringContent(json, Encoding.UTF8, "application/json");

        using var response = await _httpClient!.PatchAsync($"api/v1/readlists/{readListId}", content);
        return response.IsSuccessStatusCode;
        }

    /// <summary>
    /// Gets read list thumbnail
    /// </summary>
    public async Task<byte[]?> GetReadListThumbnailAsync(string readListId, CancellationToken cancellationToken = default)
    {
        EnsureConfigured();

        using var request = new HttpRequestMessage(HttpMethod.Get, $"api/v1/readlists/{readListId}/thumbnail");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("*/*"));
        using var response = await _httpClient!.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return null;
        }
        
        return await response.Content.ReadAsByteArrayAsync(cancellationToken);
    }

    /// <summary>
    /// Gets books for a read list with pagination
    /// </summary>
    public async Task<KomgaPage<KomgaBook>> GetBooksForReadListAsync(string readListId, int page = 0, int size = 20)
    {
        EnsureConfigured();
        
        using var response = await _httpClient!.GetAsync($"api/v1/readlists/{readListId}/books?page={page}&size={size}", HttpCompletionOption.ResponseHeadersRead);
        response.EnsureSuccessStatusCode();
        
        using var stream = await response.Content.ReadAsStreamAsync();
        return await JsonSerializer.DeserializeAsync(stream, StripWolfJsonContext.Default.KomgaPageKomgaBook) ?? new KomgaPage<KomgaBook>();
    }

    /// <summary>
    /// Gets the thumbnail URL for a read list
    /// </summary>
    public string GetReadListThumbnailUrl(string readListId)
    {
        return GetAbsoluteApiUrl($"{KnownApiPath}readlists/{readListId}/thumbnail");
    }

    #endregion

    #region Smart Lists (Keep Reading, On Deck, Recently Added)

    /// <summary>
    /// Gets books that are currently in progress (keep reading)
    /// </summary>
    public async Task<KomgaPage<KomgaBook>> GetBooksInProgressAsync(int page = 0, int size = 20)
    {
        EnsureConfigured();
        
        var url = $"api/v1/books?page={page}&size={size}&read_status=IN_PROGRESS&sort=readProgress.lastModified,desc";
        var body = BuildSearchBody(writer => WriteConditions(writer, [w => WriteCondition(w, "readStatus", "is", "IN_PROGRESS")]));
        
        using var response = await SendListRequestAsync(
            $"api/v1/books/list?page={page}&size={size}&sort=readProgress.lastModified,desc",
            body,
            url);
        response.EnsureSuccessStatusCode();
        
        using var stream = await response.Content.ReadAsStreamAsync();
        return await JsonSerializer.DeserializeAsync(stream, StripWolfJsonContext.Default.KomgaPageKomgaBook) ?? new KomgaPage<KomgaBook>();
    }

    /// <summary>
    /// Gets books on deck (first unread book of series with at least one book read)
    /// </summary>
    public async Task<KomgaPage<KomgaBook>> GetBooksOnDeckAsync(int page = 0, int size = 20)
    {
        EnsureConfigured();
        
        var url = $"api/v1/books/ondeck?page={page}&size={size}";
        
        using var response = await _httpClient!.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
        response.EnsureSuccessStatusCode();
        
        using var stream = await response.Content.ReadAsStreamAsync();
        return await JsonSerializer.DeserializeAsync(stream, StripWolfJsonContext.Default.KomgaPageKomgaBook) ?? new KomgaPage<KomgaBook>();
    }

    /// <summary>
    /// Gets recently added/updated books
    /// </summary>
    public async Task<KomgaPage<KomgaBook>> GetBooksLatestAsync(int page = 0, int size = 20)
    {
        EnsureConfigured();
        
        var url = $"api/v1/books/latest?page={page}&size={size}";
        
        using var response = await _httpClient!.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
        response.EnsureSuccessStatusCode();
        
        using var stream = await response.Content.ReadAsStreamAsync();
        return await JsonSerializer.DeserializeAsync(stream, StripWolfJsonContext.Default.KomgaPageKomgaBook) ?? new KomgaPage<KomgaBook>();
    }

    /// <summary>
    /// Gets recently added/updated series
    /// </summary>
    public async Task<KomgaPage<KomgaSeries>> GetSeriesLatestAsync(int page = 0, int size = 20)
    {
        EnsureConfigured();
        
        var url = $"api/v1/series/latest?page={page}&size={size}";
        
        using var response = await _httpClient!.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
        response.EnsureSuccessStatusCode();
        
        using var stream = await response.Content.ReadAsStreamAsync();
        return await JsonSerializer.DeserializeAsync(stream, StripWolfJsonContext.Default.KomgaPageKomgaSeries) ?? new KomgaPage<KomgaSeries>();
    }

    #endregion

    #region StripWolf Server

    /// <summary>
    /// The type of the configured server, as stored with its settings (<see cref="KomgaServer.Type"/>)
    /// </summary>
    public ServerType ServerType => _currentServer?.Type ?? ServerType.Unknown;

    /// <summary>
    /// Whether the configured server is a StripWolf Server: then every request goes to the StripWolf API
    /// </summary>
    public bool IsStripWolfServer => ServerType == ServerType.StripWolf;

    /// <summary>
    /// The capabilities of a StripWolf Server, once read (null for Komga or before <see cref="GetStripWolfCapabilitiesAsync"/>)
    /// </summary>
    public CapabilitiesDto? KnownStripWolfCapabilities => IsStripWolfServer ? _stripWolfCapabilities : null;

    /// <summary>
    /// Reads which features and limits a StripWolf Server has (<c>GET api/stripwolf/v1/capabilities</c>, once per
    /// configuration). Komga is never asked: for a server that isn't stored as a StripWolf Server this returns null
    /// without a request. A failed request is asked again the next time.
    /// </summary>
    /// <returns>The capabilities, null for Komga or when they could not be read</returns>
    public async Task<CapabilitiesDto?> GetStripWolfCapabilitiesAsync(CancellationToken cancellationToken = default)
    {
        if (!IsStripWolfServer)
        {
            return null;
        }

        if (_stripWolfCapabilities is { } known)
        {
            return known;
        }

        var (_, capabilities) = await ReadCapabilitiesAsync(cancellationToken).ConfigureAwait(false);
        if (capabilities is not null && IsStripWolfServer)
        {
            _stripWolfCapabilities = capabilities;
        }
        return capabilities;
    }

    /// <summary>
    /// Reads the capabilities of a StripWolf Server again the next time they are asked for, e.g. because it was updated
    /// </summary>
    public void ForgetStripWolfCapabilities() => _stripWolfCapabilities = null;

    /// <summary>
    /// Finds out once whether a server stored before its type was asked (<see cref="ServerType.Unknown"/>) is a StripWolf
    /// Server, so the type can be saved with the server: <c>GET api/stripwolf/v1/capabilities</c> answers 200 with
    /// <c>"server": "StripWolf"</c> there; a 404 or any other answer means Komga. 401/403, 408/429, server errors and connection
    /// problems are no clear answer. Not used for servers with a stored type.
    /// </summary>
    /// <returns>The type, <see cref="ServerType.Unknown"/> when there was no clear answer</returns>
    public async Task<ServerType> DetectServerTypeAsync(CancellationToken cancellationToken = default)
    {
        var (isClear, capabilities) = await ReadCapabilitiesAsync(cancellationToken).ConfigureAwait(false);
        if (!isClear)
        {
            return ServerType.Unknown;
        }

        return capabilities is null ? ServerType.Komga : ServerType.StripWolf;
    }

    /// <summary>
    /// <c>GET api/stripwolf/v1/capabilities</c>
    /// </summary>
    /// <returns>IsClear: false for 401/403, 408/429, server errors and connection problems. Capabilities: the answer of a
    /// StripWolf Server, null for any other answer</returns>
    private async Task<(bool IsClear, CapabilitiesDto? Capabilities)> ReadCapabilitiesAsync(CancellationToken cancellationToken)
    {
        var httpClient = _httpClient;
        if (!IsConfigured || httpClient is null)
        {
            return (false, null);
        }

        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(ConnectionTestTimeout);

            using var response = await httpClient.GetAsync("api/stripwolf/v1/capabilities", HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token);
            var statusCode = (int)response.StatusCode;
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests
                || statusCode >= 500)
            {
                // No clear answer: credentials refused, or the server (or a proxy in front of it) has a problem
                return (false, null);
            }

            CapabilitiesDto? capabilities = null;
            if (response.IsSuccessStatusCode)
            {
                var body = await HttpContentReader.ReadLimitedAsync(response.Content, MaxCapabilitiesBytes, timeoutCts.Token);
                if (body is not null)
                {
                    try
                    {
                        capabilities = JsonSerializer.Deserialize(body, ContractsJson.Default.CapabilitiesDto);
                    }
                    catch (JsonException)
                    {
                        // E.g. the HTML page of a web application behind the same address: not a StripWolf Server
                    }
                }
            }

            if (capabilities is not null && capabilities.IsStripWolf())
            {
                Logger.Info($"Server '{_currentServer?.Name}' is StripWolf Server {capabilities.Version} (API {capabilities.Api})");
                return (true, capabilities);
            }

            return (true, null);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException)
        {
            Logger.Info($"Reading the StripWolf Server capabilities failed: {ex.Message}");
            return (false, null);
        }
    }

    /// <summary>
    /// The API path for URLs built without a request (thumbnail URLs): the StripWolf API for a StripWolf Server, else the Komga API
    /// </summary>
    private string KnownApiPath => IsStripWolfServer ? StripWolfApiRouter.StripWolfApiPath : "api/v1/";

    /// <summary>
    /// Sends several reading progress changes in one <c>PUT api/stripwolf/v1/read-progress</c> (StripWolf Server with the
    /// <see cref="StripWolfFeatures.ReadProgressBatch"/> feature). Connection errors are thrown.
    /// </summary>
    /// <returns>One result per item in request order, null when the server refused the batch or answered something unexpected</returns>
    public async Task<ReadProgressBatchResponseDto?> PutReadProgressBatchAsync(IReadOnlyList<ReadProgressBatchItemDto> items, CancellationToken cancellationToken = default)
    {
        EnsureConfigured();

        var json = JsonSerializer.Serialize(new ReadProgressBatchRequestDto(items), StripWolfJsonContext.Default.ReadProgressBatchRequestDto);
        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        using var response = await _httpClient!.PutAsync("api/stripwolf/v1/read-progress", content, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            Logger.Warning($"StripWolf Server refused the reading progress batch: {(int)response.StatusCode} {response.ReasonPhrase}");
            return null;
        }

        ReadProgressBatchResponseDto? result;
        try
        {
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            result = await JsonSerializer.DeserializeAsync(stream, ContractsJson.Default.ReadProgressBatchResponseDto, cancellationToken);
        }
        catch (JsonException ex)
        {
            Logger.Warning($"StripWolf Server sent an unreadable reading progress batch answer: {ex.Message}");
            return null;
        }

        if (result?.Results is null || result.Results.Count != items.Count)
        {
            Logger.Warning("StripWolf Server answered the reading progress batch with the wrong number of results");
            return null;
        }

        return result;
    }

    /// <summary>
    /// One page of <c>GET api/stripwolf/v1/sync</c> (StripWolf Server with the <see cref="StripWolfFeatures.Sync"/>
    /// feature): with <paramref name="since"/> the changes since that cursor, with <paramref name="continuation"/> the next page of
    /// a full pass, with neither the first page of a full pass. Connection errors are thrown.
    /// </summary>
    /// <returns>The page; a refused cursor (400) is answered like the server asking for a resync; null for any other refusal</returns>
    public async Task<SyncResponseDto?> GetSyncAsync(long? since, string? continuation, int limit, CancellationToken cancellationToken = default)
    {
        EnsureConfigured();

        var url = $"api/stripwolf/v1/sync?limit={limit.ToString(System.Globalization.CultureInfo.InvariantCulture)}";
        if (since is { } cursor)
        {
            url += $"&since={cursor.ToString(System.Globalization.CultureInfo.InvariantCulture)}";
        }
        else if (!string.IsNullOrEmpty(continuation))
        {
            url += $"&continuation={Uri.EscapeDataString(continuation)}";
        }

        using var response = await _httpClient!.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (response.StatusCode == HttpStatusCode.BadRequest && since is not null)
        {
            // A cursor this server never gave out (e.g. its database was replaced): start over
            Logger.Info($"StripWolf Server refused the sync cursor {since}, starting a full sync");
            return new SyncResponseDto { Resync = true };
        }

        if (!response.IsSuccessStatusCode)
        {
            Logger.Warning($"StripWolf Server refused the sync: {(int)response.StatusCode} {response.ReasonPhrase}");
            return null;
        }

        try
        {
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            return await JsonSerializer.DeserializeAsync(stream, ContractsJson.Default.SyncResponseDto, cancellationToken);
        }
        catch (JsonException ex)
        {
            Logger.Warning($"StripWolf Server sent an unreadable sync answer: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// Several covers in one <c>POST api/stripwolf/v1/thumbnails</c> (StripWolf Server with the
    /// <see cref="StripWolfFeatures.ThumbnailBatch"/> feature). Connection errors are thrown.
    /// </summary>
    /// <returns>The records in request order (fewer than the items when the answer broke off), null when the server refused
    /// the batch or answered something unexpected</returns>
    public async Task<List<ThumbnailBatchRecord>?> GetThumbnailBatchAsync(IReadOnlyList<ThumbnailBatchItemDto> items, CancellationToken cancellationToken = default)
    {
        EnsureConfigured();

        var json = JsonSerializer.Serialize(new ThumbnailBatchRequestDto(items), ContractsJson.Default.ThumbnailBatchRequestDto);
        using var request = new HttpRequestMessage(HttpMethod.Post, "api/stripwolf/v1/thumbnails");
        request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(StripWolfThumbnailBatch.MediaType));
        using var response = await _httpClient!.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            Logger.Warning($"StripWolf Server refused the thumbnail batch: {(int)response.StatusCode} {response.ReasonPhrase}");
            return null;
        }

        try
        {
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            return await StripWolfThumbnailBatch.ReadAsync(stream, items.Count, cancellationToken);
        }
        catch (InvalidDataException ex)
        {
            Logger.Warning($"StripWolf Server sent an unreadable thumbnail batch: {ex.Message}");
            return null;
        }
    }

    #endregion

    private void EnsureConfigured()
    {
        if (!IsConfigured)
        {
            throw new InvalidOperationException("Komga API service is not configured. Call Configure() first.");
        }
    }

    #region Search list API (Komga >= 1.19.0) with fallback

    /// <summary>
    /// Whether the server has the POST .../list endpoints, null while that is not known yet.
    /// </summary>
    public bool? SupportsSearchListApi => Volatile.Read(ref _listApiState) switch
    {
        ListApiSupported => true,
        ListApiUnsupported => false,
        _ => null
    };

    /// <summary>
    /// Finds out whether the server has the current search API (Komga 1.19.0+) and, when the user may see it, its version.
    /// Returns null when the server could not be asked (offline, authentication failed, ...).
    /// </summary>
    public async Task<KomgaServerCompatibility?> CheckServerCompatibilityAsync(CancellationToken cancellationToken = default)
    {
        if (!IsConfigured)
        {
            return null;
        }

        try
        {
            bool supportsListApi;
            using (var request = CreateListRequest("api/v1/series/list?page=0&size=1", "{}"))
            using (var response = await _httpClient!.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken))
            {
                if (response.IsSuccessStatusCode)
                {
                    supportsListApi = true;
                }
                else if (IsMissingEndpoint(response.StatusCode))
                {
                    supportsListApi = false;
                }
                else
                {
                    return null;
                }
            }

            Volatile.Write(ref _listApiState, supportsListApi ? ListApiSupported : ListApiUnsupported);
            var version = await GetServerVersionAsync(cancellationToken);
            return new KomgaServerCompatibility(supportsListApi, version);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Logger.Warning($"Komga server compatibility check failed: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// The Komga version from actuator/info, Komga only allows this for administrators, so null for normal users.
    /// </summary>
    private async Task<string?> GetServerVersionAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var response = await _httpClient!.GetAsync("api/v1/actuator/info", HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
            if (document.RootElement.ValueKind == JsonValueKind.Object &&
                document.RootElement.TryGetProperty("build", out var build) &&
                build.ValueKind == JsonValueKind.Object &&
                build.TryGetProperty("version", out var version) &&
                version.ValueKind == JsonValueKind.String)
            {
                return version.GetString();
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException)
        {
            Logger.Warning($"Komga server version could not be read: {ex.Message}");
        }

        return null;
    }

    /// <summary>
    /// Sends a POST .../list search, or the deprecated GET when the server is older than Komga 1.19.0.
    /// An old server answers the POST with 404 or 405, after that only the GET is used for this server.
    /// </summary>
    private async Task<HttpResponseMessage> SendListRequestAsync(string listUrl, string jsonBody, string legacyUrl, CancellationToken cancellationToken = default)
    {
        return await TrySendListRequestAsync(listUrl, jsonBody, cancellationToken)
            ?? await _httpClient!.GetAsync(legacyUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
    }

    /// <summary>
    /// Sends a POST .../list search, null when the server is older than Komga 1.19.0 and doesn't have it
    /// </summary>
    private async Task<HttpResponseMessage?> TrySendListRequestAsync(string listUrl, string jsonBody, CancellationToken cancellationToken)
    {
        var state = Volatile.Read(ref _listApiState);
        if (state != ListApiUnsupported)
        {
            HttpResponseMessage response;
            using (var request = CreateListRequest(listUrl, jsonBody))
            {
                response = await _httpClient!.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            }

            // Once the list API is known to work, a 404 is a real "not found" and is returned as such
            if (state == ListApiSupported || !IsMissingEndpoint(response.StatusCode))
            {
                if (response.IsSuccessStatusCode && state == ListApiUnknown)
                {
                    Volatile.Write(ref _listApiState, ListApiSupported);
                }
                return response;
            }

            response.Dispose();
            Volatile.Write(ref _listApiState, ListApiUnsupported);
            Logger.Warning($"Komga server has no {listUrl.Split('?')[0]} (Komga older than {KomgaServerCompatibility.MinimumRecommendedVersion}), using the deprecated API");
        }

        return null;
    }

    private static HttpRequestMessage CreateListRequest(string listUrl, string jsonBody)
    {
        return new HttpRequestMessage(HttpMethod.Post, listUrl)
        {
            Content = new StringContent(jsonBody, Encoding.UTF8, "application/json")
        };
    }

    private static bool IsMissingEndpoint(HttpStatusCode statusCode)
    {
        return statusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed;
    }

    /// <summary>
    /// Writes the SeriesSearch / BookSearch JSON object, written by hand to stay trimming/AOT friendly.
    /// </summary>
    private static string BuildSearchBody(Action<Utf8JsonWriter> writeProperties)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writeProperties(writer);
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    /// <summary>
    /// Writes "condition": nothing for no conditions, the condition itself for one, an allOf for more.
    /// </summary>
    private static void WriteConditions(Utf8JsonWriter writer, IReadOnlyList<Action<Utf8JsonWriter>> conditions)
    {
        if (conditions.Count == 0)
        {
            return;
        }

        writer.WritePropertyName("condition");
        if (conditions.Count == 1)
        {
            conditions[0](writer);
            return;
        }

        writer.WriteStartObject();
        writer.WriteStartArray("allOf");
        foreach (var condition in conditions)
        {
            condition(writer);
        }
        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    private static void WriteAnyOf(Utf8JsonWriter writer, IEnumerable<Action<Utf8JsonWriter>> conditions)
    {
        writer.WriteStartObject();
        writer.WriteStartArray("anyOf");
        foreach (var condition in conditions)
        {
            condition(writer);
        }
        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    /// <summary>
    /// Writes e.g. {"libraryId":{"operator":"is","value":"0LIB1"}}
    /// </summary>
    private static void WriteCondition(Utf8JsonWriter writer, string field, string op, string value)
    {
        writer.WriteStartObject();
        writer.WriteStartObject(field);
        writer.WriteString("operator", op);
        writer.WriteString("value", value);
        writer.WriteEndObject();
        writer.WriteEndObject();
    }

    #endregion

    private string GetAbsoluteApiUrl(string relativePath)
    {
        if (!IsConfigured)
        {
            return string.Empty;
        }

        return new Uri(_httpClient!.BaseAddress!, relativePath).ToString();
    }

    private static string NormalizeServerBaseUrl(string baseUrl)
    {
        var trimmedBaseUrl = baseUrl.Trim().TrimEnd('/');
        if (!Uri.TryCreate(trimmedBaseUrl, UriKind.Absolute, out var parsedUri))
        {
            return trimmedBaseUrl;
        }

        var normalizedPath = parsedUri.AbsolutePath.TrimEnd('/');
        if (normalizedPath.EndsWith("/api/stripwolf/v1", StringComparison.OrdinalIgnoreCase))
        {
            normalizedPath = normalizedPath[..^17];
        }
        else if (normalizedPath.EndsWith("/api/v1", StringComparison.OrdinalIgnoreCase) || normalizedPath.EndsWith("/api/v2", StringComparison.OrdinalIgnoreCase))
        {
            normalizedPath = normalizedPath[..^7];
        }
        else if (normalizedPath.EndsWith("/api", StringComparison.OrdinalIgnoreCase))
        {
            normalizedPath = normalizedPath[..^4];
        }

        if (string.IsNullOrWhiteSpace(normalizedPath))
        {
            normalizedPath = "/";
        }

        var builder = new UriBuilder(parsedUri)
        {
            Path = normalizedPath
        };

        return builder.Uri.GetLeftPart(UriPartial.Path).TrimEnd('/');
    }

    public void Dispose()
    {
        _httpClient?.Dispose();
        _httpClient = null;
    }
}

/// <summary>
/// A delegating handler that forces the underlying HTTP send operation to run on a background thread.
/// This prevents NetworkOnMainThreadException on Android when requests are initiated from the UI thread.
/// </summary>
internal sealed class BackgroundHttpHandler : DelegatingHandler
{
    public BackgroundHttpHandler(HttpMessageHandler innerHandler) : base(innerHandler)
    {
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        return Task.Run(() => base.SendAsync(request, cancellationToken), cancellationToken);
    }
}
