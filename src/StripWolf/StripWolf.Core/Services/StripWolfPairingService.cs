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
using System.Security.Authentication;
using System.Text;
using System.Text.Json;
using StripWolf.Core.Data;
using StripWolf.Core.Models;
using StripWolf.Core.Models.StripWolfApi;

namespace StripWolf.Core.Services;

/// <summary>
/// How a pairing redeem ended
/// </summary>
public enum PairingRedeemStatus
{
    /// <summary>
    /// The server sent an API key
    /// </summary>
    Success,

    /// <summary>
    /// 400: the code is unknown, expired, used or cancelled
    /// </summary>
    InvalidCode,

    /// <summary>
    /// 429: too many failed attempts, see <see cref="PairingRedeemOutcome.RetryAfter"/>
    /// </summary>
    RateLimited,

    /// <summary>
    /// Something answered, but not like a StripWolf Server (Komga, a web page, a redirect, ...)
    /// </summary>
    NotStripWolfServer,

    /// <summary>
    /// The server could not be reached (name not resolved, connection refused, ...)
    /// </summary>
    Unreachable,

    /// <summary>
    /// The TLS connection failed (e.g. a self-signed or expired certificate)
    /// </summary>
    CertificateError,

    /// <summary>
    /// No answer in time
    /// </summary>
    TimedOut,

    /// <summary>
    /// The server answered with an error (5xx)
    /// </summary>
    ServerError
}

/// <summary>
/// The result of <see cref="StripWolfPairingService.RedeemAsync"/>.
/// </summary>
/// <param name="Status">How it ended</param>
/// <param name="Response">The answer of the server for <see cref="PairingRedeemStatus.Success"/> (holds the API key: never log or show it)</param>
/// <param name="RetryAfter">For <see cref="PairingRedeemStatus.RateLimited"/>: how long to wait, when the server said so</param>
/// <param name="Detail">Technical detail for the message (status code or error text), never a secret</param>
public sealed record PairingRedeemOutcome(PairingRedeemStatus Status, PairingRedeemResponse? Response = null, TimeSpan? RetryAfter = null, string? Detail = null)
{
    public bool IsSuccess => Status == PairingRedeemStatus.Success && Response is not null;

    /// <summary>
    /// Never shows the API key
    /// </summary>
    public override string ToString() => $"PairingRedeemOutcome {{ Status = {Status}, RetryAfter = {RetryAfter}, Detail = {Detail} }}";
}

/// <summary>
/// Connects the app to a StripWolf Server with a one-time pairing code (QR code or short code):
/// <c>POST &lt;base url&gt;/api/stripwolf/v1/pairing/redeem</c> (anonymous) answers with an API key of the user who made the code.
/// See docs/stripwolf-api.md of StripWolf Server, "Pairing".
/// </summary>
public sealed class StripWolfPairingService
{
    /// <summary>
    /// Longest device name the server keeps (the API key comment "StripWolf on &lt;device&gt;" is cut there anyway)
    /// </summary>
    public const int MaxDeviceNameLength = 40;

    private const int MaxResponseBytes = 64 * 1024;
    private const int MaxApiKeyLength = 512;
    private static readonly TimeSpan RedeemTimeout = TimeSpan.FromSeconds(20);

    private readonly Func<HttpMessageHandler>? _handlerFactory;

    public StripWolfPairingService()
    {
    }

    /// <summary>
    /// Use a custom HTTP handler instead of the network (tests), like <see cref="KomgaApiService"/>
    /// </summary>
    internal StripWolfPairingService(Func<HttpMessageHandler> handlerFactory)
    {
        _handlerFactory = handlerFactory;
    }

    /// <summary>
    /// A name for this device, for the API key's comment on the server (the user can change it before connecting)
    /// </summary>
    public static string GetDefaultDeviceName()
    {
        string? name = null;
        try
        {
            name = Environment.MachineName;
        }
        catch (InvalidOperationException)
        {
            // Not available
        }

        if (string.IsNullOrWhiteSpace(name) || name.Equals("localhost", StringComparison.OrdinalIgnoreCase))
        {
            name = OperatingSystem.IsAndroid() ? "Android"
                : OperatingSystem.IsIOS() ? "iOS"
                : OperatingSystem.IsMacOS() ? "Mac"
                : OperatingSystem.IsWindows() ? "Windows"
                : OperatingSystem.IsLinux() ? "Linux"
                : "StripWolf";
        }

        return CleanDeviceName(name) ?? "StripWolf";
    }

    /// <summary>
    /// The device name as sent: control characters removed, trimmed, at most <see cref="MaxDeviceNameLength"/> characters;
    /// null when nothing is left.
    /// </summary>
    public static string? CleanDeviceName(string? name)
    {
        if (name is null)
        {
            return null;
        }

        var cleaned = new string(name.Where(character => !char.IsControl(character)).ToArray()).Trim();
        if (cleaned.Length > MaxDeviceNameLength)
        {
            cleaned = cleaned[..MaxDeviceNameLength].TrimEnd();
        }

        return cleaned.Length == 0 ? null : cleaned;
    }

    /// <summary>
    /// The configured server with this address (normalized, scheme and host case insensitive), null when there is none.
    /// Pairing again with such a server replaces its API key instead of adding it a second time.
    /// </summary>
    public static KomgaServer? FindServerWithBaseUrl(IEnumerable<KomgaServer> servers, string baseUrl)
    {
        return servers.FirstOrDefault(server => PairingRules.IsSameBaseUrl(server.BaseUrl, baseUrl));
    }

    /// <summary>
    /// The server to save after a successful redeem: <paramref name="existing"/> with the new API key, or a new server named
    /// after the StripWolf Server and its host. <paramref name="baseUrl"/> is the address the app used for the redeem (not
    /// the one in the answer: the user confirmed this one).
    /// </summary>
    public static KomgaServer ApplyPairing(KomgaServer? existing, string baseUrl, PairingRedeemResponse response)
    {
        if (string.IsNullOrEmpty(response.ApiKey))
        {
            throw new ArgumentException("The pairing answer has no API key", nameof(response));
        }

        if (existing is not null)
        {
            // The API key is preferred over user name and password (KomgaApiService.Configure)
            existing.ApiKey = response.ApiKey;
            // Pairing only works with a StripWolf Server, so this is one (whatever it was saved as)
            existing.Type = ServerType.StripWolf;
            return existing;
        }

        var serverName = CleanDeviceName(response.ServerName) ?? "StripWolf Server";
        return new KomgaServer
        {
            Name = $"{serverName} ({PairingRules.GetDisplayHost(baseUrl)})",
            BaseUrl = baseUrl,
            ApiKey = response.ApiKey,
            Type = ServerType.StripWolf
        };
    }

    /// <summary>
    /// Redeems a pairing code at a StripWolf Server.
    /// </summary>
    /// <param name="baseUrl">The server address, already checked with <see cref="PairingRules.TryNormalizeBaseUrl"/></param>
    /// <param name="code">The code, already checked with <see cref="PairingRules.TryNormalizeCode"/></param>
    /// <param name="deviceName">The name of this device for the API key's comment</param>
    /// <param name="cancellationToken">Cancels the request</param>
    public async Task<PairingRedeemOutcome> RedeemAsync(string baseUrl, string code, string? deviceName, CancellationToken cancellationToken = default)
    {
        if (!PairingRules.TryNormalizeBaseUrl(baseUrl, out var normalizedBaseUrl))
        {
            throw new ArgumentException("Not a valid StripWolf Server address", nameof(baseUrl));
        }

        if (!PairingRules.TryNormalizeCode(code, out var normalizedCode))
        {
            return new PairingRedeemOutcome(PairingRedeemStatus.InvalidCode);
        }

        using var httpClient = new HttpClient(CreateHandler())
        {
            Timeout = Timeout.InfiniteTimeSpan
        };

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(RedeemTimeout);

        var body = JsonSerializer.Serialize(
            new PairingRedeemRequest { Code = normalizedCode, DeviceName = CleanDeviceName(deviceName) },
            StripWolfJsonContext.Default.PairingRedeemRequest);

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(normalizedBaseUrl + "/api/stripwolf/v1/pairing/redeem"))
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            };
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

            using var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token);
            return await ReadOutcomeAsync(response, timeoutCts.Token);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return new PairingRedeemOutcome(PairingRedeemStatus.TimedOut);
        }
        catch (HttpRequestException ex) when (ex.HttpRequestError == HttpRequestError.SecureConnectionError || HasInner<AuthenticationException>(ex))
        {
            Logger.Info($"Pairing: TLS connection to {PairingRules.GetDisplayHost(normalizedBaseUrl)} failed: {ex.Message}");
            return new PairingRedeemOutcome(PairingRedeemStatus.CertificateError, Detail: ex.Message);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            Logger.Info($"Pairing: {PairingRules.GetDisplayHost(normalizedBaseUrl)} could not be reached: {ex.Message}");
            return new PairingRedeemOutcome(PairingRedeemStatus.Unreachable, Detail: ex.Message);
        }
    }

    private static async Task<PairingRedeemOutcome> ReadOutcomeAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var statusCode = (int)response.StatusCode;
        switch (response.StatusCode)
        {
            case HttpStatusCode.OK:
                break;
            case HttpStatusCode.BadRequest when IsJson(response):
                // StripWolf answers every wrong code with the same 400 (a Spring error body)
                return new PairingRedeemOutcome(PairingRedeemStatus.InvalidCode);
            case HttpStatusCode.TooManyRequests:
                return new PairingRedeemOutcome(PairingRedeemStatus.RateLimited, RetryAfter: GetRetryAfter(response));
            default:
                return statusCode >= 500
                    ? new PairingRedeemOutcome(PairingRedeemStatus.ServerError, Detail: $"{statusCode} {response.ReasonPhrase}".Trim())
                    // 404 (Komga, or an older StripWolf Server), a redirect (not followed: the code goes to the confirmed address only), a web page...
                    : new PairingRedeemOutcome(PairingRedeemStatus.NotStripWolfServer, Detail: $"{statusCode} {response.ReasonPhrase}".Trim());
        }

        var bytes = await HttpContentReader.ReadLimitedAsync(response.Content, MaxResponseBytes, cancellationToken);
        PairingRedeemResponse? result = null;
        if (bytes is not null)
        {
            try
            {
                result = JsonSerializer.Deserialize(bytes, StripWolfJsonContext.Default.PairingRedeemResponse);
            }
            catch (JsonException)
            {
                // E.g. a web page answering every path with 200
            }
        }

        if (result is null || !IsPlausibleApiKey(result.ApiKey))
        {
            return new PairingRedeemOutcome(PairingRedeemStatus.NotStripWolfServer, Detail: "200");
        }

        return new PairingRedeemOutcome(PairingRedeemStatus.Success, result);
    }

    private static bool IsPlausibleApiKey(string? apiKey)
    {
        return !string.IsNullOrEmpty(apiKey)
               && apiKey.Length <= MaxApiKeyLength
               && apiKey.All(character => character is > ' ' and < '\u007F');
    }

    private static bool IsJson(HttpResponseMessage response)
    {
        var mediaType = response.Content.Headers.ContentType?.MediaType;
        return mediaType is not null && (mediaType.Equals("application/json", StringComparison.OrdinalIgnoreCase)
                                         || mediaType.EndsWith("+json", StringComparison.OrdinalIgnoreCase));
    }

    private static TimeSpan? GetRetryAfter(HttpResponseMessage response)
    {
        var retryAfter = response.Headers.RetryAfter;
        if (retryAfter?.Delta is { } delta)
        {
            return delta < TimeSpan.Zero ? TimeSpan.Zero : delta;
        }

        if (retryAfter?.Date is { } date)
        {
            var wait = date - DateTimeOffset.UtcNow;
            return wait < TimeSpan.Zero ? TimeSpan.Zero : wait;
        }

        return null;
    }

    private static bool HasInner<TException>(Exception exception) where TException : Exception
    {
        for (var inner = exception.InnerException; inner is not null; inner = inner.InnerException)
        {
            if (inner is TException)
            {
                return true;
            }
        }
        return false;
    }

    private HttpMessageHandler CreateHandler()
    {
        if (_handlerFactory is not null)
        {
            return _handlerFactory();
        }

        var handler = new HttpClientHandler
        {
            // The code is sent only to the address the user confirmed, never to wherever a redirect points
            AllowAutoRedirect = false,
            UseCookies = false
        };

        // See KomgaApiService.Configure: Android's native handler must not run on the UI thread
        return OperatingSystem.IsAndroid() ? new BackgroundHttpHandler(handler) : handler;
    }
}
