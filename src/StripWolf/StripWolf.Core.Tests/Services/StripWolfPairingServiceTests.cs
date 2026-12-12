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
using System.Text.Json;
using StripWolf.Core.Models;
using StripWolf.Core.Models.StripWolfApi;
using StripWolf.Core.Services;
using Xunit;

namespace StripWolf.Core.Tests;

/// <summary>
/// The pairing client against a fake server: every way a redeem can end has its own outcome (and message)
/// </summary>
public sealed class StripWolfPairingServiceTests
{
    private const string BaseUrl = "https://comics.example.org/sw";
    private const string ShortCode = "GVK8Y68R";
    private const string ApiKey = "4f0c0123456789abcdef0123456789abcdef0123456789abcdef0123456789ab";

    private const string RedeemAnswer = $$"""
        {"baseUrl": "https://comics.example.org/sw", "apiKey": "{{ApiKey}}", "user": {"email": "kim@example.com"},
         "serverName": "StripWolf Server", "serverVersion": "0.1.0"}
        """;

    private static (StripWolfPairingService Service, FakeKomgaServer Server) Create(Func<RecordedRequest, HttpResponseMessage> responder)
    {
        var server = new FakeKomgaServer(responder);
        return (new StripWolfPairingService(server.CreateHandler), server);
    }

    private static HttpResponseMessage SpringError(HttpStatusCode statusCode, string message)
    {
        return FakeKomgaServer.Json(
            $$"""{"timestamp":"2026-12-10T08:15:30Z","status":{{(int)statusCode}},"error":"Bad Request","message":"{{message}}","path":"/api/stripwolf/v1/pairing/redeem"}""",
            statusCode);
    }

    [Fact]
    public async Task Success_PostsCodeAndDeviceName_AndReturnsTheKey()
    {
        var (service, server) = Create(_ => FakeKomgaServer.Json(RedeemAnswer));

        var outcome = await service.RedeemAsync(BaseUrl + "/", "gvk8-y68r", "  My Tablet\u0007 ");

        Assert.True(outcome.IsSuccess);
        Assert.Equal(PairingRedeemStatus.Success, outcome.Status);
        Assert.Equal(ApiKey, outcome.Response!.ApiKey);
        Assert.Equal("kim@example.com", outcome.Response.User!.Email);
        Assert.Equal("StripWolf Server", outcome.Response.ServerName);

        var request = Assert.Single(server.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("https://comics.example.org/sw/api/stripwolf/v1/pairing/redeem", request.Uri.ToString());
        Assert.Equal("application/json", request.ContentType);
        Assert.Null(request.Header("X-API-Key"));
        Assert.Null(request.Header("Authorization"));
        using var body = JsonDocument.Parse(request.Body!);
        Assert.Equal(ShortCode, body.RootElement.GetProperty("code").GetString());
        Assert.Equal("My Tablet", body.RootElement.GetProperty("deviceName").GetString());
    }

    [Fact]
    public async Task Outcome_NeverShowsTheApiKey()
    {
        var (service, _) = Create(_ => FakeKomgaServer.Json(RedeemAnswer));

        var outcome = await service.RedeemAsync(BaseUrl, ShortCode, "Tablet");

        Assert.DoesNotContain(ApiKey, outcome.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task BadRequest_IsAnInvalidCode()
    {
        var (service, _) = Create(_ => SpringError(HttpStatusCode.BadRequest, "The pairing code is invalid or has expired"));

        var outcome = await service.RedeemAsync(BaseUrl, ShortCode, "Tablet");

        Assert.Equal(PairingRedeemStatus.InvalidCode, outcome.Status);
        Assert.Null(outcome.Response);
    }

    [Fact]
    public async Task TooManyRequests_IsRateLimited_WithRetryAfter()
    {
        var (service, _) = Create(_ =>
        {
            var response = SpringError(HttpStatusCode.TooManyRequests, "Too many attempts");
            response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(125));
            return response;
        });

        var outcome = await service.RedeemAsync(BaseUrl, ShortCode, "Tablet");

        Assert.Equal(PairingRedeemStatus.RateLimited, outcome.Status);
        Assert.Equal(TimeSpan.FromSeconds(125), outcome.RetryAfter);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)] // Komga, or a StripWolf Server without pairing
    [InlineData(HttpStatusCode.MethodNotAllowed)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.UnsupportedMediaType)]
    [InlineData(HttpStatusCode.Found)] // redirects are not followed: the code goes to the confirmed address only
    public async Task OtherAnswers_AreNoStripWolfServer(HttpStatusCode statusCode)
    {
        var (service, server) = Create(_ =>
        {
            var response = FakeKomgaServer.Status(statusCode);
            if (statusCode == HttpStatusCode.Found)
            {
                response.Headers.Location = new Uri("https://evil.example/collect");
            }
            return response;
        });

        var outcome = await service.RedeemAsync(BaseUrl, ShortCode, "Tablet");

        Assert.Equal(PairingRedeemStatus.NotStripWolfServer, outcome.Status);
        Assert.Contains(((int)statusCode).ToString(), outcome.Detail, StringComparison.Ordinal);
        Assert.Single(server.Requests);
    }

    [Fact]
    public async Task BadRequestWithAWebPage_IsNoStripWolfServer()
    {
        // e.g. nginx: "400 The plain HTTP request was sent to HTTPS port"
        var (service, _) = Create(_ => new HttpResponseMessage(HttpStatusCode.BadRequest)
        {
            Content = new StringContent("<html><body>400 Bad Request</body></html>", System.Text.Encoding.UTF8, "text/html")
        });

        var outcome = await service.RedeemAsync(BaseUrl, ShortCode, "Tablet");

        Assert.Equal(PairingRedeemStatus.NotStripWolfServer, outcome.Status);
    }

    [Theory]
    [InlineData("<!DOCTYPE html><html><body>Komga</body></html>")]
    [InlineData("{}")]
    [InlineData("{\"apiKey\": \"\"}")]
    [InlineData("{\"apiKey\": \"has spaces in it\"}")]
    [InlineData("[1, 2, 3]")]
    [InlineData("not json at all")]
    public async Task GarbageBody_IsNoStripWolfServer(string body)
    {
        var (service, _) = Create(_ => FakeKomgaServer.Json(body));

        var outcome = await service.RedeemAsync(BaseUrl, ShortCode, "Tablet");

        Assert.Equal(PairingRedeemStatus.NotStripWolfServer, outcome.Status);
        Assert.Null(outcome.Response);
    }

    [Fact]
    public async Task HugeBody_IsNotBuffered()
    {
        var (service, _) = Create(_ => FakeKomgaServer.Json("{\"apiKey\":\"" + new string('a', 200_000) + "\"}"));

        var outcome = await service.RedeemAsync(BaseUrl, ShortCode, "Tablet");

        Assert.Equal(PairingRedeemStatus.NotStripWolfServer, outcome.Status);
    }

    [Fact]
    public async Task ServerError_IsReportedWithTheStatus()
    {
        var (service, _) = Create(_ => FakeKomgaServer.Status(HttpStatusCode.BadGateway));

        var outcome = await service.RedeemAsync(BaseUrl, ShortCode, "Tablet");

        Assert.Equal(PairingRedeemStatus.ServerError, outcome.Status);
        Assert.Contains("502", outcome.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ConnectionError_IsUnreachable()
    {
        var (service, _) = Create(_ => throw new HttpRequestException(HttpRequestError.ConnectionError, "Connection refused"));

        var outcome = await service.RedeemAsync(BaseUrl, ShortCode, "Tablet");

        Assert.Equal(PairingRedeemStatus.Unreachable, outcome.Status);
    }

    [Fact]
    public async Task TlsError_IsACertificateError()
    {
        var (service, _) = Create(_ => throw new HttpRequestException(HttpRequestError.SecureConnectionError, "The SSL connection could not be established",
            new System.Security.Authentication.AuthenticationException("The remote certificate is invalid")));

        var outcome = await service.RedeemAsync(BaseUrl, ShortCode, "Tablet");

        Assert.Equal(PairingRedeemStatus.CertificateError, outcome.Status);
    }

    [Fact]
    public async Task InvalidCode_IsNotSent()
    {
        var (service, server) = Create(_ => FakeKomgaServer.Json(RedeemAnswer));

        var outcome = await service.RedeemAsync(BaseUrl, "nope", "Tablet");

        Assert.Equal(PairingRedeemStatus.InvalidCode, outcome.Status);
        Assert.Empty(server.Requests);
    }

    [Fact]
    public async Task InvalidAddress_Throws()
    {
        var (service, server) = Create(_ => FakeKomgaServer.Json(RedeemAnswer));

        await Assert.ThrowsAsync<ArgumentException>(() => service.RedeemAsync("https://user:pw@comics.example.org", ShortCode, "Tablet"));
        Assert.Empty(server.Requests);
    }

    [Fact]
    public async Task Cancellation_IsThrown()
    {
        var (service, _) = Create(_ => FakeKomgaServer.Json(RedeemAnswer));
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.RedeemAsync(BaseUrl, ShortCode, "Tablet", cts.Token));
    }

    [Fact]
    public void DeviceName_IsCleaned()
    {
        Assert.Equal("Tablet", StripWolfPairingService.CleanDeviceName("\tTablet\r\n"));
        Assert.Null(StripWolfPairingService.CleanDeviceName("  "));
        Assert.Equal(StripWolfPairingService.MaxDeviceNameLength, StripWolfPairingService.CleanDeviceName(new string('x', 100))!.Length);
        Assert.False(string.IsNullOrWhiteSpace(StripWolfPairingService.GetDefaultDeviceName()));
    }

    private static PairingRedeemResponse Response(string apiKey = ApiKey) => new()
    {
        ApiKey = apiKey,
        BaseUrl = "https://elsewhere.example",
        ServerName = "StripWolf Server",
        ServerVersion = "0.1.0",
        User = new PairingRedeemUser { Email = "kim@example.com" }
    };

    [Fact]
    public void ApplyPairing_NewServer_UsesTheAddressThatWasConfirmed()
    {
        var server = StripWolfPairingService.ApplyPairing(null, BaseUrl, Response());

        Assert.Equal("StripWolf Server (comics.example.org)", server.Name);
        // Not the baseUrl of the answer: the user confirmed the address the app used
        Assert.Equal(BaseUrl, server.BaseUrl);
        Assert.Equal(ApiKey, server.ApiKey);
        Assert.Equal(string.Empty, server.Username);
        Assert.Equal(string.Empty, server.Password);
        Assert.Equal(0, server.Id);
        Assert.Equal(ServerType.StripWolf, server.Type);
    }

    [Fact]
    public void ApplyPairing_ExistingServer_OnlyReplacesTheApiKey()
    {
        var existing = new KomgaServer { Id = 3, Name = "My comics", BaseUrl = "https://Comics.Example.org/sw/", ApiKey = "old", BypassSslValidation = true, Type = ServerType.Komga };
        var servers = new List<KomgaServer> { new() { Id = 1, BaseUrl = "https://komga.example.org" }, existing };

        var found = StripWolfPairingService.FindServerWithBaseUrl(servers, BaseUrl);
        var server = StripWolfPairingService.ApplyPairing(found, BaseUrl, Response("new-key"));

        Assert.Same(existing, found);
        Assert.Same(existing, server);
        Assert.Equal(3, server.Id);
        Assert.Equal("My comics", server.Name);
        Assert.Equal("new-key", server.ApiKey);
        Assert.True(server.BypassSslValidation);
        // Pairing only works with a StripWolf Server, so it is one now even if it was saved as Komga
        Assert.Equal(ServerType.StripWolf, server.Type);
    }

    [Fact]
    public void FindServerWithBaseUrl_OtherPathOrScheme_IsAnotherServer()
    {
        var servers = new List<KomgaServer>
        {
            new() { Id = 1, BaseUrl = "https://comics.example.org" },
            new() { Id = 2, BaseUrl = "http://comics.example.org/sw" }
        };

        Assert.Null(StripWolfPairingService.FindServerWithBaseUrl(servers, BaseUrl));
    }

    [Fact]
    public async Task PairedServer_IsStoredLikeAManuallyAddedOne()
    {
        // The API key goes to the encrypted credentials file, not settings.json
        await using var host = await TestServiceHost.CreateAsync();
        var server = StripWolfPairingService.ApplyPairing(null, BaseUrl, Response());
        server.Id = 1;
        await host.Settings.UpdateSettingsAsync(settings => settings.Servers.Add(server));

        var settingsJson = await File.ReadAllTextAsync(Path.Combine(host.AppDataDirectory, "settings.json"));
        Assert.DoesNotContain(ApiKey, settingsJson, StringComparison.Ordinal);
        var reloaded = new SettingsService(host.AppDataDirectory).LoadSettings();
        var stored = Assert.Single(reloaded.Servers);
        Assert.Equal(ApiKey, stored.ApiKey);
        Assert.Equal(BaseUrl, stored.BaseUrl);
    }
}
