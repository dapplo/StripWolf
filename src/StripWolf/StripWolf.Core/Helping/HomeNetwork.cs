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
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text.Json;
using StripWolf.Core.Services;

namespace StripWolf.Core.Helping;

/// <summary>Port: whether a server and the shares of its folders are reached without leaving the private network</summary>
public interface IHomeNetwork
{
    Task<bool> IsHomeAsync(string server, IEnumerable<string> folders, CancellationToken cancellationToken);
}

/// <summary>How a computer is reached</summary>
public enum NetworkPath
{
    /// <summary>In the same private network</summary>
    Home,

    /// <summary>Over the internet, or through a VPN: that may be anywhere</summary>
    Away,

    /// <summary>Over Tailscale, which connects computers in the same room as well as far away ones: Tailscale knows</summary>
    Tailscale
}

/// <summary>An address of this computer: its network, and whether that is a cable or Wi-Fi rather than a tunnel</summary>
public readonly record struct OwnAddress(IPAddress Address, int PrefixLength, bool IsLocalLink);

/// <summary>
/// Looks at the address a connection really goes to. The speed would not tell: a hotel's network may be faster than the one at home.
/// Several GB go through it, so what cannot be told counts as away.
/// </summary>
public sealed class HomeNetwork : IHomeNetwork
{
    private const int SmbPort = 445;

    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(5);

    private static readonly IPNetwork[] PrivateNetworks =
        [.. new[] { "10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16", "169.254.0.0/16", "fe80::/10", "fc00::/7" }.Select(network => IPNetwork.Parse(network))];

    private static readonly IPNetwork[] TailscaleNetworks = [IPNetwork.Parse("100.64.0.0/10"), IPNetwork.Parse("fd7a:115c:a1e0::/48")];

    public async Task<bool> IsHomeAsync(string server, IEnumerable<string> folders, CancellationToken cancellationToken)
    {
        var address = new Uri(server);
        if (HttpClient.DefaultProxy.GetProxy(address) is { } proxy && proxy != address && !HttpClient.DefaultProxy.IsBypassed(address))
        {
            return false;
        }
        var own = OwnAddresses();
        if (!await IsHomeAsync(address.DnsSafeHost, address.Port, own, cancellationToken))
        {
            return false;
        }
        foreach (var host in folders.Select(ShareHost).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!await IsHomeAsync(host, SmbPort, own, cancellationToken))
            {
                return false;
            }
        }
        return true;
    }

    private static async Task<bool> IsHomeAsync(string host, int port, IReadOnlyList<OwnAddress> own, CancellationToken cancellationToken)
    {
        using var client = new TcpClient();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(ConnectTimeout);
        try
        {
            await client.ConnectAsync(host, port, timeout.Token);
        }
        catch (Exception exception) when (exception is SocketException || (exception is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            // nothing can be read from there now, and it is asked again soon: the helper says that the server is off
            return true;
        }
        if (client.Client is not { RemoteEndPoint: IPEndPoint remote, LocalEndPoint: IPEndPoint local })
        {
            return false;
        }
        return Classify(remote.Address, local.Address, own) switch
        {
            NetworkPath.Home => true,
            NetworkPath.Tailscale => await DirectTailscaleAddressAsync(remote.Address, cancellationToken) is { } direct && IsPrivate(direct, own),
            _ => false
        };
    }

    /// <summary>How the computer at <paramref name="remote"/> is reached from this one's address <paramref name="local"/></summary>
    internal static NetworkPath Classify(IPAddress remote, IPAddress local, IReadOnlyList<OwnAddress> own)
    {
        (remote, local) = (Plain(remote), Plain(local));
        if (IPAddress.IsLoopback(remote) || own.Any(address => address.Address.Equals(remote)))
        {
            // the server runs on this computer
            return NetworkPath.Home;
        }
        if (TailscaleNetworks.Any(network => network.Contains(remote)))
        {
            return NetworkPath.Tailscale;
        }
        // a private address behind a tunnel is one of the network at the other end
        var isLocalLink = own.Any(address => address.IsLocalLink && address.Address.Equals(local));
        return isLocalLink && IsPrivate(remote, own) ? NetworkPath.Home : NetworkPath.Away;
    }

    /// <summary>A private address, or one of the network this computer is in: IPv6 addresses are public at home too</summary>
    internal static bool IsPrivate(IPAddress address, IReadOnlyList<OwnAddress> own) =>
        PrivateNetworks.Any(network => network.Contains(address)) || own.Any(mine => mine.IsLocalLink && mine.Address.AddressFamily == address.AddressFamily
            && mine.PrefixLength > 0 && mine.PrefixLength < (address.AddressFamily == AddressFamily.InterNetwork ? 32 : 128) && InSameNetwork(mine, address));

    private static bool InSameNetwork(OwnAddress mine, IPAddress address)
    {
        var (first, second) = (mine.Address.GetAddressBytes(), address.GetAddressBytes());
        for (var bit = 0; bit < mine.PrefixLength; bit++)
        {
            if (((first[bit / 8] ^ second[bit / 8]) & (0x80 >> (bit % 8))) != 0)
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>IPv4 as IPv4, and without the zone of a link-local address</summary>
    private static IPAddress Plain(IPAddress address) => address.IsIPv4MappedToIPv6 ? address.MapToIPv4()
        : address.AddressFamily == AddressFamily.InterNetworkV6 ? new IPAddress(address.GetAddressBytes()) : address;

    private static List<OwnAddress> OwnAddresses()
    {
        var own = new List<OwnAddress>();
        foreach (var network in NetworkInterface.GetAllNetworkInterfaces().Where(network => network.OperationalStatus is OperationalStatus.Up or OperationalStatus.Unknown))
        {
            var isLocalLink = network.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211 or NetworkInterfaceType.GigabitEthernet
                or NetworkInterfaceType.FastEthernetT or NetworkInterfaceType.FastEthernetFx;
            own.AddRange(network.GetIPProperties().UnicastAddresses.Select(address => new OwnAddress(Plain(address.Address), address.PrefixLength, isLocalLink)));
        }
        return own;
    }

    // Shares

    /// <summary>The computer whose share a folder is on, null for a folder of this one</summary>
    internal static string? ShareHost(string folder)
    {
        if (OperatingSystem.IsWindows() && folder.Length >= 2 && folder[1] == ':')
        {
            var share = new char[1024];
            var length = share.Length;
            if (WNetGetConnection(folder[..2], share, ref length) != 0)
            {
                return null;
            }
            folder = new string(share).TrimEnd('\0');
        }
        if (!folder.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return null;
        }
        // \\nas\comics, \\nas@SSL\..., and not \\?\C:\...
        var host = folder[2..].Split('\\', 2)[0].Split('@')[0];
        return Uri.CheckHostName(host) == UriHostNameType.Unknown ? null : host;
    }

    [DllImport("mpr.dll", EntryPoint = "WNetGetConnectionW", CharSet = CharSet.Unicode)]
    private static extern int WNetGetConnection(string localName, [Out] char[] remoteName, ref int length);

    // Tailscale

    /// <summary>The address Tailscale reaches a computer at directly, null when it goes through a relay or Tailscale does not say</summary>
    private static async Task<IPAddress?> DirectTailscaleAddressAsync(IPAddress computer, CancellationToken cancellationToken)
    {
        string[] places = OperatingSystem.IsWindows()
            ? [Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Tailscale", "tailscale.exe")]
            : ["/usr/bin/tailscale", "/usr/local/bin/tailscale", "/opt/homebrew/bin/tailscale", "/Applications/Tailscale.app/Contents/MacOS/Tailscale"];
        if (places.FirstOrDefault(File.Exists) is not { } program)
        {
            return null;
        }
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(ConnectTimeout);
        try
        {
            using var process = Process.Start(new ProcessStartInfo(program, ["status", "--json"]) { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true });
            if (process is null)
            {
                return null;
            }
            try
            {
                return DirectAddress(await process.StandardOutput.ReadToEndAsync(timeout.Token), Plain(computer));
            }
            finally
            {
                if (!process.HasExited)
                {
                    process.Kill();
                }
            }
        }
        catch (Exception exception) when (exception is IOException or System.ComponentModel.Win32Exception or InvalidOperationException or JsonException
            || (exception is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            Logger.Warning($"Tailscale did not say how it is connected: {exception.Message}");
            return null;
        }
    }

    /// <summary>Reads <c>tailscale status --json</c>: a peer's <c>CurAddr</c> is where it is reached now, empty over a relay</summary>
    internal static IPAddress? DirectAddress(string status, IPAddress computer)
    {
        using var json = JsonDocument.Parse(status);
        if (!json.RootElement.TryGetProperty("Peer", out var peers) || peers.ValueKind != JsonValueKind.Object)
        {
            return null;
        }
        foreach (var peer in peers.EnumerateObject())
        {
            if (peer.Value.TryGetProperty("TailscaleIPs", out var addresses) && addresses.ValueKind == JsonValueKind.Array
                && addresses.EnumerateArray().Any(address => IPAddress.TryParse(address.GetString(), out var known) && known.Equals(computer)))
            {
                return peer.Value.TryGetProperty("CurAddr", out var current) && IPEndPoint.TryParse(current.GetString() ?? "", out var endpoint) ? Plain(endpoint.Address) : null;
            }
        }
        return null;
    }
}
