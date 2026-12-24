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
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using StripWolf.Core.Models;
using StripWolf.Core.Services;
using Xunit;

namespace StripWolf.Core.Tests.Services;

/// <summary>
/// The home address of a StripWolf Server: used while it is reached, and never trusted without proof
/// </summary>
public sealed class HomeAddressTests
{
    private const string ApiKey = "the-api-key";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static (X509Certificate2 Certificate, string KeyHash) CreateKey()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var certificate = new CertificateRequest("CN=StripWolf Server", key, HashAlgorithmName.SHA256)
            .CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        // Windows' TLS can't use a key which only exists in memory
        return (X509CertificateLoader.LoadPkcs12(certificate.Export(X509ContentType.Pfx), null),
            Convert.ToHexStringLower(SHA256.HashData(key.ExportSubjectPublicKeyInfo())));
    }

    private static LoopbackHttpServer StripWolfServer(string name, string? keyHash, X509Certificate2? certificate = null) => new(request =>
        request.PathAndQuery.EndsWith("/capabilities", StringComparison.Ordinal)
            ? LoopbackResponse.Json($$"""{"server":"StripWolf","version":"1","api":1,"features":[],"limits":null,"homeKeyHash":{{(keyHash is null ? "null" : $"\"{keyHash}\"")}}}""")
            : LoopbackResponse.Json($"\"{name}\""), certificate);

    /// <summary>
    /// A client as <see cref="KomgaApiService"/> builds it, with the API key on every request
    /// </summary>
    private sealed class Client : IDisposable
    {
        private readonly HttpClient _client;

        public Client(LoopbackHttpServer publicServer, string homeAddress, string? keyHash = null)
        {
            Handler = new HomeAddressHandler(new Uri(publicServer.BaseUrl), homeAddress, keyHash, headers => headers.Add("X-API-Key", ApiKey),
                KeyHashes.Add, new SocketsHttpHandler());
            _client = new HttpClient(Handler) { BaseAddress = new Uri(publicServer.BaseUrl) };
            _client.DefaultRequestHeaders.Add("X-API-Key", ApiKey);
        }

        public HomeAddressHandler Handler { get; }

        public List<string> KeyHashes { get; } = [];

        public async Task<string> GetAsync(string path = "api/stripwolf/v1/books?size=2&search=a%2Fb") => (await _client.GetStringAsync(path, Ct)).Trim('"');

        public async Task<string> PutAsync()
        {
            using var response = await _client.PutAsync("api/stripwolf/v1/read-progress", new StringContent("{}"), Ct);
            return (await response.Content.ReadAsStringAsync(Ct)).Trim('"');
        }

        public void Dispose() => _client.Dispose();
    }

    [Fact]
    public async Task HomeAddress_IsUsed_WithTheKeyFromThePublicAddress()
    {
        var (certificate, keyHash) = CreateKey();
        await using var publicServer = StripWolfServer("public", keyHash);
        await using var home = StripWolfServer("home", keyHash, certificate);
        using var client = new Client(publicServer, home.BaseUrl);

        Assert.Equal(HomeAddressStatus.Reached, await client.Handler.CheckAsync(Ct));
        Assert.Equal([keyHash], client.KeyHashes);
        Assert.Equal("home", await client.GetAsync());
        Assert.Equal("home", await client.PutAsync());
        Assert.Contains(home.Requests, request => request.PathAndQuery == "/api/stripwolf/v1/books?size=2&search=a%2Fb" && request.Headers["X-API-Key"] == ApiKey);
        // Only the question for the key went through the internet
        Assert.Equal("/api/stripwolf/v1/capabilities", Assert.Single(publicServer.Requests).PathAndQuery);
    }

    [Fact]
    public async Task HomeAddress_IsFoundByTheRequestsThemselves()
    {
        var (certificate, keyHash) = CreateKey();
        await using var publicServer = StripWolfServer("public", keyHash);
        await using var home = StripWolfServer("home", keyHash, certificate);
        using var client = new Client(publicServer, home.BaseUrl);

        // The first request doesn't wait for the key
        Assert.Equal("public", await client.GetAsync());
        var until = DateTime.UtcNow.AddSeconds(10);
        while (await client.GetAsync() != "home")
        {
            Assert.True(DateTime.UtcNow < until, "The home address was not used");
            await Task.Delay(20, Ct);
        }
    }

    [Fact]
    public async Task HomeAddress_WorksWithoutInternet_WhenTheKeyIsKnown()
    {
        var (certificate, keyHash) = CreateKey();
        var publicServer = StripWolfServer("public", keyHash);
        await publicServer.DisposeAsync();
        await using var home = StripWolfServer("home", keyHash, certificate);
        using var client = new Client(publicServer, home.BaseUrl, keyHash);

        Assert.Equal("home", await client.GetAsync());
    }

    /// <summary>
    /// The same address in another network: whoever is there gets no request, so no API key either
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OtherServerAtTheHomeAddress_GetsNothing(bool speaksTls)
    {
        var (strangersCertificate, _) = CreateKey();
        var (_, keyHash) = CreateKey();
        await using var publicServer = StripWolfServer("public", keyHash);
        // It names the right hash (that is no secret), but doesn't have the key
        await using var stranger = StripWolfServer("stranger", keyHash, speaksTls ? strangersCertificate : null);
        using var client = new Client(publicServer, stranger.BaseUrl.Replace("http:", "https:", StringComparison.Ordinal));

        // The one without TLS just waits for a request
        Assert.Equal(speaksTls ? HomeAddressStatus.OtherServer : HomeAddressStatus.NotReached, await client.Handler.CheckAsync(Ct));
        Assert.Equal("public", await client.GetAsync());
        Assert.Equal("public", await client.PutAsync());
        Assert.Empty(stranger.Requests);
    }

    [Fact]
    public async Task HomeAddressThatStopsAnswering_PublicAddressTakesOver()
    {
        var (certificate, keyHash) = CreateKey();
        await using var publicServer = StripWolfServer("public", keyHash);
        var home = StripWolfServer("home", keyHash, certificate);
        using var client = new Client(publicServer, home.BaseUrl, keyHash);
        Assert.Equal("home", await client.GetAsync());

        await home.DisposeAsync();

        // Nothing of the change was sent, so it is not lost either
        Assert.Equal("public", await client.PutAsync());
        Assert.Equal("public", await client.GetAsync());
        Assert.Equal(HomeAddressStatus.NotReached, await client.Handler.CheckAsync(Ct));
    }

    [Fact]
    public async Task ChangeOfNetwork_ReadThatWaits_GoesToThePublicAddress()
    {
        var (certificate, keyHash) = CreateKey();
        await using var publicServer = StripWolfServer("public", keyHash);
        await using var home = StripWolfServer("home", keyHash, certificate);
        using var client = new Client(publicServer, home.BaseUrl, keyHash);
        Assert.Equal("home", await client.GetAsync());

        using var waits = new ManualResetEventSlim();
        using var asked = new ManualResetEventSlim();
        home.Handler = _ =>
        {
            asked.Set();
            waits.Wait(TimeSpan.FromSeconds(20));
            return LoopbackResponse.Status(500);
        };
        var read = client.GetAsync();
        await Task.Run(() => asked.Wait(TimeSpan.FromSeconds(10), Ct), Ct);
        client.Handler.OnNetworkChanged();

        Assert.Equal("public", await read);
        waits.Set();
    }

    [Fact]
    public async Task OlderServer_HasNoHomeAddress()
    {
        var (certificate, _) = CreateKey();
        await using var publicServer = StripWolfServer("public", null);
        await using var home = StripWolfServer("home", null, certificate);
        using var client = new Client(publicServer, home.BaseUrl);

        Assert.Equal(HomeAddressStatus.NotSupported, await client.Handler.CheckAsync(Ct));
        Assert.Equal("public", await client.GetAsync());
        Assert.Empty(home.Requests);
    }

    [Fact]
    public async Task Factory_UsesTheHomeAddress_AndKeepsTheKey()
    {
        var (certificate, keyHash) = CreateKey();
        await using var publicServer = StripWolfServer("public", keyHash);
        await using var home = StripWolfServer("home", keyHash, certificate);
        await using var host = await TestServiceHost.CreateAsync(settings => settings.Servers.Add(new KomgaServer
        {
            Id = 1, Name = "Server", BaseUrl = publicServer.BaseUrl, HomeUrl = home.BaseUrl, ApiKey = ApiKey, Type = ServerType.StripWolf
        }));
        using var factory = new KomgaApiServiceFactory(host.Settings);

        var server = Assert.Single(host.Settings.LoadSettings().Servers);
        Assert.Equal(HomeAddressStatus.Reached, await factory.GetForServer(server).CheckHomeAddressAsync(Ct));

        Assert.Equal(keyHash, Assert.Single(host.Settings.LoadSettings().Servers).HomeKeyHash);
        // Komga has none
        server.Type = ServerType.Komga;
        Assert.Null(await factory.GetForServer(server).CheckHomeAddressAsync(Ct));
    }

    [Theory]
    [InlineData("192.168.1.20:8342", "https://192.168.1.20:8342")]
    [InlineData(" http://192.168.1.20:8342/ ", "https://192.168.1.20:8342")]
    [InlineData("nas", "https://nas:25600")]
    [InlineData("nas:443", "https://nas")]
    [InlineData("http://nas", "https://nas:80")]
    [InlineData("https://comics.home.example/stripwolf/", "https://comics.home.example/stripwolf")]
    [InlineData("nas.local:8342/comics", "https://nas.local:8342/comics")]
    [InlineData("[fd00::20]:8342", "https://[fd00::20]:8342")]
    public void TryNormalize_ReadsWhatIsTyped(string typed, string expected)
    {
        Assert.True(HomeAddress.TryNormalize(typed, out var address));
        Assert.Equal(expected, address);
        Assert.True(HomeAddress.TryNormalize(address, out var again));
        Assert.Equal(address, again);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(" ")]
    [InlineData("ftp://nas")]
    [InlineData("me:secret@nas:8342")]
    [InlineData("nas:port")]
    [InlineData("my nas")]
    [InlineData("nas:8342?x=1")]
    public void TryNormalize_RefusesWhatIsNoAddress(string? typed)
    {
        Assert.False(HomeAddress.TryNormalize(typed, out _));
    }
}
