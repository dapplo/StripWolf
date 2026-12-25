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
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;

namespace StripWolf.Core.Services;

/// <summary>
/// What came of trying the home address of a server
/// </summary>
public enum HomeAddressStatus
{
    /// <summary>
    /// The server answers there and proved that it is this one
    /// </summary>
    Reached,

    /// <summary>
    /// Nothing answers: usually this device is not at home
    /// </summary>
    NotReached,

    /// <summary>
    /// Something answers, but not this server: another network uses the same address
    /// </summary>
    OtherServer,

    /// <summary>
    /// The server does not say how to recognize it: it is older, or has a certificate of its own which this device does not trust
    /// </summary>
    NotSupported
}

/// <summary>
/// Sends the requests for a StripWolf Server to its address in the home network while that is reached, and to its public address
/// otherwise, so the pages don't take the detour through the internet at home.
/// <para>
/// The same private address belongs to somebody else's device in another network. So the connection is always TLS, and is only
/// accepted when the server proves that it holds the key whose hash (<c>homeKeyHash</c> of its capabilities) was read from the public
/// address, or has a certificate this device trusts for that name. That happens before anything is sent: no other device ever gets
/// the API key. See docs/api-auth.md of StripWolf Server, "Home address".
/// </para>
/// </summary>
internal sealed class HomeAddressHandler : DelegatingHandler
{
    private const string CapabilitiesPath = StripWolfApiRouter.StripWolfApiPath + "capabilities";
    private const int MaxCapabilitiesBytes = 64 * 1024;

    // Away from home a private address usually doesn't answer at all; requests wait for the first check only
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan PublicTimeout = TimeSpan.FromSeconds(20);

    /// <summary>
    /// How long the public address is used before the home address is tried again (a change of network is noticed at once)
    /// </summary>
    internal static readonly TimeSpan CheckAgainAfter = TimeSpan.FromMinutes(1);

    private readonly string _publicBase;
    private readonly string _homeBase;
    private readonly Action<HttpRequestHeaders> _addCredentials;
    private readonly Action<string>? _keyHashChanged;
    private readonly TimeProvider _clock;
    private readonly Lock _lock = new();

    private volatile string? _keyHash;
    private Visit _visit;

    /// <summary>
    /// The time in one network: a new one starts when the network changes, with new connections and nothing known
    /// </summary>
    private sealed class Visit(HttpMessageInvoker home)
    {
        public HttpMessageInvoker Home { get; } = home;

        /// <summary>
        /// Ends requests that still wait for an answer of the network that was left
        /// </summary>
        public CancellationTokenSource Left { get; } = new();

        public bool IsHome { get; set; }

        public Task<HomeAddressStatus>? Check { get; set; }

        public long? CheckedAt { get; set; }
    }

    /// <param name="publicBase">The public address of the server, ending with '/'</param>
    /// <param name="homeAddress">The home address (<see cref="HomeAddress.TryNormalize"/>)</param>
    /// <param name="keyHash">The hash of the server's key, when it was read before</param>
    /// <param name="addCredentials">Signs a request of this handler in at the server</param>
    /// <param name="keyHashChanged">Told when the public address gave a new hash, to keep it: at home it works without internet then</param>
    /// <param name="publicHandler">Sends to the public address</param>
    /// <param name="clock">The clock, for the tests</param>
    public HomeAddressHandler(Uri publicBase, string homeAddress, string? keyHash, Action<HttpRequestHeaders> addCredentials,
        Action<string>? keyHashChanged, HttpMessageHandler publicHandler, TimeProvider? clock = null) : base(publicHandler)
    {
        _publicBase = publicBase.AbsoluteUri;
        _homeBase = homeAddress.TrimEnd('/') + "/";
        _keyHash = keyHash;
        _addCredentials = addCredentials;
        _keyHashChanged = keyHashChanged;
        _clock = clock ?? TimeProvider.System;
        _visit = new Visit(CreateHomeClient());
    }

    /// <summary>
    /// The network changed: tries the home address again with the next request
    /// </summary>
    public void OnNetworkChanged()
    {
        Visit left;
        lock (_lock)
        {
            left = _visit;
            _visit = new Visit(CreateHomeClient());
        }

        // Its connections are not closed: a download which still gets its data goes on
        left.Left.Cancel();
    }

    /// <summary>
    /// Tries the home address now, and asks the public address for the server's key when that is needed
    /// </summary>
    public async Task<HomeAddressStatus> CheckAsync(CancellationToken cancellationToken)
    {
        Visit visit;
        lock (_lock)
        {
            visit = _visit;
        }

        var status = await TryHomeAsync(visit, cancellationToken);
        if (status == HomeAddressStatus.OtherServer)
        {
            status = await TryHomeWithNewKeyAsync(visit, cancellationToken);
        }

        cancellationToken.ThrowIfCancellationRequested();
        return status;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var publicUri = request.RequestUri;
        if (publicUri is null || !publicUri.AbsoluteUri.StartsWith(_publicBase, StringComparison.Ordinal)
            || await GetVisitAtHomeAsync(cancellationToken) is not { } visit)
        {
            return await base.SendAsync(request, cancellationToken);
        }

        var isRead = request.Content is null && (request.Method == HttpMethod.Get || request.Method == HttpMethod.Head);
        // Built as a string: the path and query are already escaped and must stay exactly as they are
        request.RequestUri = new Uri(_homeBase + publicUri.AbsoluteUri[_publicBase.Length..]);
        try
        {
            // Something that is changed may have arrived although the answer didn't, so only a read is given up when the network changes
            using var end = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, isRead ? visit.Left.Token : CancellationToken.None);
            return await visit.Home.SendAsync(request, end.Token);
        }
        catch (HttpRequestException ex)
        {
            Leave(visit, ex.Message);
            if (!isRead && !IsNeverSent(ex))
            {
                throw;
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // No connection in time (then nothing was sent), or the network changed while a read waited
            Leave(visit, "no connection");
        }
        finally
        {
            request.RequestUri = publicUri;
        }

        return await base.SendAsync(request, cancellationToken);
    }

    /// <summary>
    /// No connection was made, so the server got nothing of the request
    /// </summary>
    private static bool IsNeverSent(HttpRequestException exception) =>
        exception.HttpRequestError is HttpRequestError.ConnectionError or HttpRequestError.NameResolutionError or HttpRequestError.SecureConnectionError;

    /// <summary>
    /// The current visit when the home address is reached, else null. Waits for the first check in a network; later ones run beside
    /// the requests, which go to the public address meanwhile.
    /// </summary>
    private async Task<Visit?> GetVisitAtHomeAsync(CancellationToken cancellationToken)
    {
        Visit visit;
        Task<HomeAddressStatus>? firstCheck = null;
        lock (_lock)
        {
            visit = _visit;
            if (visit.IsHome)
            {
                return visit;
            }

            if (visit.Check is null)
            {
                firstCheck = StartCheck(visit);
            }
            else if (visit.CheckedAt is not { } checkedAt)
            {
                firstCheck = visit.Check;
            }
            else if (_clock.GetElapsedTime(checkedAt) >= CheckAgainAfter && visit.Check.IsCompleted)
            {
                StartCheck(visit);
            }
        }

        if (firstCheck is not null)
        {
            await firstCheck.WaitAsync(cancellationToken);
        }

        lock (_lock)
        {
            return visit.IsHome ? visit : null;
        }
    }

    private Task<HomeAddressStatus> StartCheck(Visit visit)
    {
        var check = Task.Run(() => TryHomeAsync(visit, visit.Left.Token));
        visit.Check = check;
        // Nobody waits for the public address here, it can be slow
        _ = Task.Run(async () =>
        {
            if (await check == HomeAddressStatus.OtherServer)
            {
                await TryHomeWithNewKeyAsync(visit, visit.Left.Token);
            }
        });
        return check;
    }

    /// <summary>
    /// Asks the public address for the server's key, which is new when the server's data folder is, and tries again with it
    /// </summary>
    private async Task<HomeAddressStatus> TryHomeWithNewKeyAsync(Visit visit, CancellationToken cancellationToken)
    {
        using var publicClient = new HttpMessageInvoker(InnerHandler!, disposeHandler: false);
        var (answer, keyHash) = await ReadKeyHashAsync(publicClient, _publicBase, PublicTimeout, cancellationToken);
        if (answer != Answer.StripWolfServer)
        {
            return HomeAddressStatus.OtherServer;
        }

        if (string.IsNullOrEmpty(keyHash))
        {
            return HomeAddressStatus.NotSupported;
        }

        if (keyHash == _keyHash)
        {
            return HomeAddressStatus.OtherServer;
        }

        _keyHash = keyHash;
        _keyHashChanged?.Invoke(keyHash);
        return await TryHomeAsync(visit, cancellationToken);
    }

    private async Task<HomeAddressStatus> TryHomeAsync(Visit visit, CancellationToken cancellationToken)
    {
        var (answer, _) = await ReadKeyHashAsync(visit.Home, _homeBase, CheckTimeout, cancellationToken);
        var status = answer switch
        {
            Answer.StripWolfServer => HomeAddressStatus.Reached,
            Answer.NotTrusted => HomeAddressStatus.OtherServer,
            _ => HomeAddressStatus.NotReached
        };

        lock (_lock)
        {
            if (visit.IsHome != (status == HomeAddressStatus.Reached))
            {
                visit.IsHome = !visit.IsHome;
                Logger.Info(visit.IsHome ? "The server is reached at its home address" : "The server is not reached at its home address");
            }
            visit.CheckedAt = _clock.GetTimestamp();
        }
        return status;
    }

    private void Leave(Visit visit, string reason)
    {
        lock (_lock)
        {
            if (visit.IsHome)
            {
                Logger.Info($"The home address of the server stopped answering, the public address is used: {reason}");
            }
            visit.IsHome = false;
            visit.CheckedAt = _clock.GetTimestamp();
        }
    }

    private enum Answer
    {
        /// <summary>
        /// Nothing, an error, or something else than a StripWolf Server
        /// </summary>
        None,

        /// <summary>
        /// The TLS handshake failed: not the key of this server, or no TLS at all
        /// </summary>
        NotTrusted,

        StripWolfServer
    }

    /// <summary>
    /// <c>GET capabilities</c>; cancelled counts as no answer
    /// </summary>
    private async Task<(Answer Answer, string? KeyHash)> ReadKeyHashAsync(HttpMessageInvoker client, string address, TimeSpan timeout, CancellationToken cancellationToken)
    {
        using var end = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        end.CancelAfter(timeout);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(address + CapabilitiesPath));
            _addCredentials(request.Headers);
            using var response = await client.SendAsync(request, end.Token);
            if (response.StatusCode == HttpStatusCode.OK
                && await HttpContentReader.ReadLimitedAsync(response.Content, MaxCapabilitiesBytes, end.Token) is { } body
                && JsonSerializer.Deserialize(body, ContractsJson.Default.CapabilitiesDto) is { } capabilities && capabilities.IsStripWolf())
            {
                return (Answer.StripWolfServer, capabilities.HomeKeyHash);
            }
        }
        catch (HttpRequestException ex) when (ex.HttpRequestError == HttpRequestError.SecureConnectionError)
        {
            return (Answer.NotTrusted, null);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException or OperationCanceledException)
        {
            // No answer
        }
        return (Answer.None, null);
    }

    private HttpMessageInvoker CreateHomeClient() => new(new SocketsHttpHandler
    {
        ConnectTimeout = ConnectTimeout,
        AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
        // Nothing is ever sent to another address than the one that was checked
        AllowAutoRedirect = false,
        UseProxy = false,
        UseCookies = false,
        SslOptions = new SslClientAuthenticationOptions { RemoteCertificateValidationCallback = IsThisServer }
    });

    private bool IsThisServer(object sender, X509Certificate? certificate, X509Chain? chain, SslPolicyErrors errors)
    {
        if (certificate is null)
        {
            return false;
        }

        // A certificate of the owner for this very name, which the device trusts
        if (errors == SslPolicyErrors.None)
        {
            return true;
        }

        if (_keyHash is not { Length: > 0 } keyHash)
        {
            return false;
        }

        // Whoever ends the TLS handshake with this key holds it, so neither the name nor the dates matter
        using var copy = X509CertificateLoader.LoadCertificate(certificate.GetRawCertData());
        return string.Equals(Convert.ToHexStringLower(SHA256.HashData(copy.PublicKey.ExportSubjectPublicKeyInfo())), keyHash, StringComparison.OrdinalIgnoreCase);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            lock (_lock)
            {
                _visit.Left.Cancel();
                _visit.Home.Dispose();
            }
        }
        base.Dispose(disposing);
    }
}
