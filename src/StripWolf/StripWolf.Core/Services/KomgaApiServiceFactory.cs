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

using System.Collections.Concurrent;
using StripWolf.Core.Models;

namespace StripWolf.Core.Services;

/// <summary>
/// Maintains a dedicated API service instance per configured Komga server.
/// </summary>
public sealed class KomgaApiServiceFactory : IDisposable
{
    private readonly ConcurrentDictionary<int, (string Signature, KomgaApiService Service)> _servicesByServerId = new();
    private readonly SettingsService? _settingsService;
    private readonly INetworkConnectionService? _networkConnectionService;
    private readonly Lock _networkLock = new();
    private bool _isFollowingNetwork;
    private bool _isDisposed;

    public KomgaApiServiceFactory(SettingsService? settingsService = null, INetworkConnectionService? networkConnectionService = null)
    {
        _settingsService = settingsService;
        _networkConnectionService = networkConnectionService;
    }

    public KomgaApiService GetForServer(KomgaServer server)
    {
        if (server is null)
        {
            throw new ArgumentNullException(nameof(server));
        }

        if (server.Id <= 0)
        {
            throw new InvalidOperationException("Komga server must be saved before requesting a dedicated API service.");
        }

        ThrowIfDisposed();

        var signature = CreateSignature(server);
        var existing = _servicesByServerId.GetOrAdd(server.Id, _ => (signature, CreateService(server)));

        if (existing.Signature == signature)
        {
            return existing.Service;
        }

        var replacement = CreateService(server);
        _servicesByServerId[server.Id] = (signature, replacement);
        // The previous service is not disposed: downloads, thumbnail loads and syncs which are still running on it
        // failed with an ObjectDisposedException when the server settings were changed. It is released by the GC
        // once those are done (idle pooled connections are closed by the handler).
        return replacement;
    }

    private KomgaApiService CreateService(KomgaServer server)
    {
        var (id, baseUrl) = (server.Id, server.BaseUrl);
        var service = new KomgaApiService { HomeKeyHashChanged = keyHash => SaveHomeKeyHash(id, baseUrl, keyHash) };
        service.Configure(server);
        if (!string.IsNullOrEmpty(server.HomeUrl))
        {
            FollowNetwork();
        }
        return service;
    }

    private void SaveHomeKeyHash(int serverId, string baseUrl, string keyHash)
    {
        _ = _settingsService?.UpdateSettingsAsync(settings =>
        {
            // The address may have been changed meanwhile: the key belongs to the server at the old one
            if (settings.Servers.FirstOrDefault(server => server.Id == serverId) is { } server && server.BaseUrl == baseUrl)
            {
                server.HomeKeyHash = keyHash;
            }
        });
    }

    /// <summary>
    /// The network is only watched when a server has a home address
    /// </summary>
    private void FollowNetwork()
    {
        lock (_networkLock)
        {
            if (_isFollowingNetwork || _networkConnectionService is null)
            {
                return;
            }

            _isFollowingNetwork = true;
            _networkConnectionService.NetworkRestored += OnNetworkRestored;
        }
    }

    private void OnNetworkRestored(object? sender, EventArgs e)
    {
        foreach (var (_, service) in _servicesByServerId.Values)
        {
            service.OnNetworkChanged();
        }
    }

    public void Dispose()
    {
        if (_isDisposed)
        {
            return;
        }

        _isDisposed = true;
        lock (_networkLock)
        {
            if (_isFollowingNetwork)
            {
                _networkConnectionService!.NetworkRestored -= OnNetworkRestored;
            }
        }
        foreach (var (_, (_, service)) in _servicesByServerId)
        {
            service.Dispose();
        }

        _servicesByServerId.Clear();
    }

    private static string CreateSignature(KomgaServer server)
    {
        var headerPart = string.Join("|", server.CustomHeaders
            .Where(header => !string.IsNullOrWhiteSpace(header.Name))
            .Select(header => $"{header.Name}:{header.Value}")
            .OrderBy(value => value, StringComparer.Ordinal));

        return string.Join("||",
            server.BaseUrl ?? string.Empty,
            server.HomeUrl ?? string.Empty,
            server.Username ?? string.Empty,
            server.Password ?? string.Empty,
            server.ApiKey ?? string.Empty,
            server.BypassSslValidation.ToString(),
            server.Type.ToString(),
            headerPart);
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_isDisposed, this);
    }
}
