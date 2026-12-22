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
using StripWolf.Core.Helping;
using Xunit;

namespace StripWolf.Core.Tests;

/// <summary>Whether a server is reached inside the private network (<see cref="HomeNetwork"/>)</summary>
public sealed class HomeNetworkTests
{
    /// <summary>A laptop at home (cable, IPv4 and a public IPv6 network) with Tailscale and another VPN</summary>
    private static readonly OwnAddress[] Own =
    [
        new(IPAddress.Parse("192.168.1.20"), 24, true),
        new(IPAddress.Parse("2001:db8:1:2::20"), 64, true),
        new(IPAddress.Parse("100.101.1.1"), 32, false),
        new(IPAddress.Parse("10.8.0.2"), 24, false)
    ];

    [Theory]
    [InlineData("192.168.1.5", "192.168.1.20", NetworkPath.Home)]
    [InlineData("::ffff:192.168.1.5", "::ffff:192.168.1.20", NetworkPath.Home)]
    // another part of the home network
    [InlineData("10.1.2.3", "192.168.1.20", NetworkPath.Home)]
    [InlineData("127.0.0.1", "127.0.0.1", NetworkPath.Home)]
    [InlineData("192.168.1.20", "192.168.1.20", NetworkPath.Home)]
    [InlineData("2001:db8:1:2::5", "2001:db8:1:2::20", NetworkPath.Home)]
    [InlineData("2001:db8:1:3::5", "2001:db8:1:2::20", NetworkPath.Away)]
    [InlineData("203.0.113.9", "192.168.1.20", NetworkPath.Away)]
    // private addresses behind a tunnel
    [InlineData("10.8.0.1", "10.8.0.2", NetworkPath.Away)]
    [InlineData("192.168.7.5", "100.101.1.1", NetworkPath.Away)]
    [InlineData("100.101.1.2", "100.101.1.1", NetworkPath.Tailscale)]
    [InlineData("fd7a:115c:a1e0::2", "fd7a:115c:a1e0::1", NetworkPath.Tailscale)]
    public void The_address_of_the_connection_decides(string remote, string local, NetworkPath expected) =>
        Assert.Equal(expected, HomeNetwork.Classify(IPAddress.Parse(remote), IPAddress.Parse(local), Own));

    [Theory]
    [InlineData("100.101.1.2", "192.168.1.5")]
    [InlineData("100.101.1.3", "203.0.113.9")]
    [InlineData("fd7a:115c:a1e0::4", "2001:db8:1:2::5")]
    // over a relay, and unknown
    [InlineData("100.101.1.5", null)]
    [InlineData("100.101.1.6", null)]
    public void Tailscale_says_where_a_computer_is(string computer, string? expected)
    {
        const string Status = """
            { "Version": "1.90.1", "BackendState": "Running", "Self": { "TailscaleIPs": ["100.101.1.1"], "CurAddr": "" }, "Peer": {
              "nodekey:a": { "TailscaleIPs": ["100.101.1.2", "fd7a:115c:a1e0::2"], "CurAddr": "192.168.1.5:41641", "Relay": "fra", "Active": true },
              "nodekey:b": { "TailscaleIPs": ["100.101.1.3"], "CurAddr": "203.0.113.9:41641" },
              "nodekey:c": { "TailscaleIPs": ["100.101.1.4", "fd7a:115c:a1e0::4"], "CurAddr": "[2001:db8:1:2::5]:41641" },
              "nodekey:d": { "TailscaleIPs": ["100.101.1.5"], "CurAddr": "", "Relay": "fra" },
              "nodekey:e": { "TailscaleIPs": null } } }
            """;
        Assert.Equal(expected, HomeNetwork.DirectAddress(Status, IPAddress.Parse(computer))?.ToString());
        Assert.Null(HomeNetwork.DirectAddress("""{ "BackendState": "Stopped", "Peer": null }""", IPAddress.Parse(computer)));
    }

    [Theory]
    [InlineData(@"\\nas\comics", "nas")]
    [InlineData(@"\\192.168.1.5\comics\English", "192.168.1.5")]
    [InlineData(@"\\nas@SSL\DavWWWRoot", "nas")]
    [InlineData(@"\\?\Volume", null)]
    [InlineData("/mnt/comics", null)]
    [InlineData("", null)]
    public void A_share_names_its_computer(string folder, string? expected) => Assert.Equal(expected, HomeNetwork.ShareHost(folder));

    [Fact]
    public async Task A_server_on_this_computer_is_at_home()
    {
        using var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        Assert.True(await new HomeNetwork().IsHomeAsync($"http://127.0.0.1:{port}", ["", "/mnt/comics"], TestContext.Current.CancellationToken));
    }
}
