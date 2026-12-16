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

using StripWolf.Core.Services;
using Xunit;

namespace StripWolf.Core.Tests;

/// <summary>
/// stripwolf://pair links are untrusted input (any web page or QR code can hold one): only exactly what StripWolf Server
/// makes is accepted
/// </summary>
public sealed class PairingLinkTests
{
    private const string LongCode = "q2Zr8x0-aBcDeFgHiJkLmNoPqRsTuVwXyZ012345678";

    private static string Link(string url, string code = LongCode) => $"stripwolf://pair?url={Uri.EscapeDataString(url)}&code={Uri.EscapeDataString(code)}";

    [Fact]
    public void LongCodeConstant_HasTheLengthOfTheServerCode()
    {
        Assert.Equal(PairingCodeRules.LongCodeLength, LongCode.Length);
    }

    [Theory]
    [InlineData("https://comics.example.org", "https://comics.example.org")]
    [InlineData("https://comics.example.org/", "https://comics.example.org")]
    [InlineData("https://comics.example.org/sw", "https://comics.example.org/sw")]
    [InlineData("https://comics.example.org/sw/", "https://comics.example.org/sw")]
    [InlineData("http://192.168.1.20:25600", "http://192.168.1.20:25600")]
    [InlineData("http://[fd00::1]:8080", "http://[fd00::1]:8080")]
    [InlineData("HTTPS://Comics.Example.org", "https://comics.example.org")]
    public void ValidLink_IsParsed(string url, string expectedBaseUrl)
    {
        Assert.True(PairingLink.TryParse(Link(url), out var link));
        Assert.Equal(expectedBaseUrl, link.BaseUrl);
        Assert.Equal(LongCode, link.Code);
    }

    [Fact]
    public void ExactServerFormat_IsParsed()
    {
        // As made by PairingAddress.Link on the server
        Assert.True(PairingLink.TryParse("stripwolf://pair?url=https%3A%2F%2Fcomics.example.org%2Fsw&code=" + LongCode, out var link));
        Assert.Equal("https://comics.example.org/sw", link.BaseUrl);
    }

    [Theory]
    [InlineData("STRIPWOLF://pair?url=https%3A%2F%2Fcomics.example.org&code=GVK8Y68R")]
    [InlineData("stripwolf://pair/?url=https%3A%2F%2Fcomics.example.org&code=GVK8Y68R")]
    [InlineData("stripwolf://pair?code=GVK8Y68R&url=https%3A%2F%2Fcomics.example.org")]
    public void Variants_AreParsed(string text)
    {
        Assert.True(PairingLink.TryParse(text, out var link));
        Assert.Equal("https://comics.example.org", link.BaseUrl);
        Assert.Equal("GVK8Y68R", link.Code);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("stripwolf://pair")]
    [InlineData("stripwolf://pair?")]
    [InlineData("stripwolf:pair?url=https%3A%2F%2Fcomics.example.org&code=GVK8Y68R")]
    // Wrong scheme or host
    [InlineData("https://pair?url=https%3A%2F%2Fcomics.example.org&code=GVK8Y68R")]
    [InlineData("javascript:alert(1)//stripwolf://pair?url=https%3A%2F%2Fcomics.example.org&code=GVK8Y68R")]
    [InlineData("stripwolf://connect?url=https%3A%2F%2Fcomics.example.org&code=GVK8Y68R")]
    [InlineData("stripwolf://pairing?url=https%3A%2F%2Fcomics.example.org&code=GVK8Y68R")]
    [InlineData("stripwolf://pair.evil.example?url=https%3A%2F%2Fcomics.example.org&code=GVK8Y68R")]
    [InlineData("stripwolf://user@pair?url=https%3A%2F%2Fcomics.example.org&code=GVK8Y68R")]
    [InlineData("stripwolf://pair:80?url=https%3A%2F%2Fcomics.example.org&code=GVK8Y68R")]
    [InlineData("stripwolf://pair/other?url=https%3A%2F%2Fcomics.example.org&code=GVK8Y68R")]
    // Missing, repeated or extra parameters
    [InlineData("stripwolf://pair?url=https%3A%2F%2Fcomics.example.org")]
    [InlineData("stripwolf://pair?code=GVK8Y68R")]
    [InlineData("stripwolf://pair?url=https%3A%2F%2Fcomics.example.org&code=GVK8Y68R&apiKey=abc")]
    [InlineData("stripwolf://pair?url=https%3A%2F%2Fcomics.example.org&code=GVK8Y68R&")]
    [InlineData("stripwolf://pair?url=https%3A%2F%2Fevil.example&url=https%3A%2F%2Fcomics.example.org&code=GVK8Y68R")]
    [InlineData("stripwolf://pair?url=https%3A%2F%2Fcomics.example.org&code=GVK8Y68R&code=ABCDEFGH")]
    [InlineData("stripwolf://pair?url=https%3A%2F%2Fcomics.example.org&code")]
    [InlineData("stripwolf://pair?url=https%3A%2F%2Fcomics.example.org&code=GVK8Y68R#fragment")]
    // Hostile addresses
    [InlineData("stripwolf://pair?url=javascript%3Aalert(1)&code=GVK8Y68R")]
    [InlineData("stripwolf://pair?url=file%3A%2F%2F%2Fetc%2Fpasswd&code=GVK8Y68R")]
    [InlineData("stripwolf://pair?url=ftp%3A%2F%2Fcomics.example.org&code=GVK8Y68R")]
    [InlineData("stripwolf://pair?url=https%3A%2F%2Fuser%3Apass%40comics.example.org&code=GVK8Y68R")]
    [InlineData("stripwolf://pair?url=https%3A%2F%2Fcomics.example.org%40evil.example&code=GVK8Y68R")]
    [InlineData("stripwolf://pair?url=https%3A%2F%2Fcomics.example.org%3Fx%3D1&code=GVK8Y68R")]
    [InlineData("stripwolf://pair?url=https%3A%2F%2Fcomics.example.org%23x&code=GVK8Y68R")]
    [InlineData("stripwolf://pair?url=https%3A%2F%2Fcomics.example.org%0A&code=GVK8Y68R")]
    [InlineData("stripwolf://pair?url=https%3A%2F%2Fcomics.exa%20mple.org&code=GVK8Y68R")]
    [InlineData("stripwolf://pair?url=%2Fcomics&code=GVK8Y68R")]
    [InlineData("stripwolf://pair?url=comics.example.org&code=GVK8Y68R")]
    [InlineData("stripwolf://pair?url=https%3A%2F%2F&code=GVK8Y68R")]
    [InlineData("stripwolf://pair?url=https%3A%2F%2Fcomics.example.org%5C%5Cevil&code=GVK8Y68R")]
    [InlineData("stripwolf://pair?url=%ZZ&code=GVK8Y68R")]
    // Bad codes
    [InlineData("stripwolf://pair?url=https%3A%2F%2Fcomics.example.org&code=")]
    [InlineData("stripwolf://pair?url=https%3A%2F%2Fcomics.example.org&code=GVK8Y68")]
    [InlineData("stripwolf://pair?url=https%3A%2F%2Fcomics.example.org&code=GVK8Y68RX")]
    [InlineData("stripwolf://pair?url=https%3A%2F%2Fcomics.example.org&code=GVK0Y68R")]
    [InlineData("stripwolf://pair?url=https%3A%2F%2Fcomics.example.org&code=q2Zr8x0-aBcDeFgHiJkLmNoPqRsTuVwXyZ01234567%2B")]
    [InlineData("stripwolf://pair?url=https%3A%2F%2Fcomics.example.org&code=q2Zr8x0-aBcDeFgHiJkLmNoPqRsTuVwXyZ0123456789")]
    [InlineData("stripwolf://pair?url=https%3A%2F%2Fcomics.example.org&code=%3Cscript%3E")]
    // White space and control characters in the link itself
    [InlineData(" stripwolf://pair?url=https%3A%2F%2Fcomics.example.org&code=GVK8Y68R")]
    [InlineData("stripwolf://pair?url=https%3A%2F%2Fcomics.example.org&code=GVK8 Y68R")]
    [InlineData("stripwolf://pair?url=https%3A%2F%2Fcomics.example.org&code=GVK8Y68R\n")]
    [InlineData("stripwolf://pair?url=https%3A%2F%2Fcomics.exämple.org&code=GVK8Y68R")]
    public void InvalidLink_IsRejected(string? text)
    {
        Assert.False(PairingLink.TryParse(text, out var link));
        Assert.Null(link);
    }

    [Fact]
    public void OverlongAddress_IsRejected()
    {
        var url = "https://comics.example.org/" + new string('a', PairingAddress.MaxLength);
        Assert.False(PairingLink.TryParse(Link(url), out _));

        var longestAllowed = "https://comics.example.org/" + new string('a', PairingAddress.MaxLength - "https://comics.example.org/".Length);
        Assert.True(PairingLink.TryParse(Link(longestAllowed), out var link));
        Assert.Equal(longestAllowed, link.BaseUrl);
    }

    [Fact]
    public void OverlongLink_IsRejected()
    {
        Assert.False(PairingLink.TryParse(Link("https://comics.example.org") + new string('a', PairingLink.MaxLength), out _));
    }

    [Fact]
    public void InternationalHost_IsShownAsPunycode()
    {
        // A homograph must not look like the name it imitates
        Assert.True(PairingLink.TryParse(Link("https://exаmple.org"), out var link)); // Cyrillic "а"
        Assert.StartsWith("xn--", PairingCodeRules.GetDisplayHost(link.BaseUrl), StringComparison.Ordinal);
    }

    [Fact]
    public void ToString_DoesNotShowTheCode()
    {
        Assert.True(PairingLink.TryParse(Link("https://comics.example.org"), out var link));
        Assert.DoesNotContain(LongCode, link.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("GVK8Y68R", "GVK8Y68R")]
    [InlineData("gvk8 y68r", "GVK8Y68R")]
    [InlineData("GVK8-Y68R", "GVK8Y68R")]
    [InlineData("  g-v-k-8 y68r ", "GVK8Y68R")]
    [InlineData(LongCode, LongCode)]
    public void Code_IsNormalized(string input, string expected)
    {
        Assert.True(PairingCodeRules.TryNormalizeCode(input, out var code));
        Assert.Equal(expected, code);
    }

    [Theory]
    [InlineData("")]
    [InlineData("GVK8Y6")]
    [InlineData("GVK8Y68RA")]
    [InlineData("GVK1Y68R")] // 1 is not in the alphabet
    [InlineData("GVKOY68R")] // O neither
    [InlineData("GVK8_Y68R")]
    [InlineData("G-V-K-8-Y-6-8-R-------")]
    public void InvalidCode_IsRejected(string input)
    {
        Assert.False(PairingCodeRules.TryNormalizeCode(input, out _));
    }

    [Theory]
    [InlineData("http://comics.example.org", true)]
    [InlineData("https://comics.example.org", false)]
    public void PlainHttp_IsDetected(string baseUrl, bool expected)
    {
        Assert.Equal(expected, PairingCodeRules.IsPlainHttp(baseUrl));
    }

    [Theory]
    [InlineData("https://comics.example.org", "comics.example.org")]
    [InlineData("https://comics.example.org:8443/sw", "comics.example.org:8443")]
    [InlineData("http://192.168.1.20:80", "192.168.1.20")]
    public void DisplayHost_ShowsHostAndPort(string baseUrl, string expected)
    {
        Assert.Equal(expected, PairingCodeRules.GetDisplayHost(baseUrl));
    }

    [Theory]
    [InlineData("https://comics.example.org", "https://Comics.Example.org/", true)]
    [InlineData("https://comics.example.org/sw", "https://comics.example.org/sw/", true)]
    [InlineData("https://comics.example.org", "http://comics.example.org", false)]
    [InlineData("https://comics.example.org", "https://comics.example.org/sw", false)]
    [InlineData("not a url", "not a url", false)]
    public void SameBaseUrl(string first, string second, bool expected)
    {
        Assert.Equal(expected, PairingCodeRules.IsSameBaseUrl(first, second));
    }

    [Theory]
    [InlineData("stripwolf://pair?url=x&code=y", true)]
    [InlineData("StripWolf:anything", true)]
    [InlineData("/home/user/comics/stripwolf.cbz", false)]
    [InlineData("C:\\Comics\\stripwolf:x.cbz", false)]
    [InlineData("file:///home/user/a.cbz", false)]
    [InlineData(null, false)]
    public void IsStripWolfUri(string? text, bool expected)
    {
        Assert.Equal(expected, PairingLink.IsStripWolfUri(text));
    }
}
