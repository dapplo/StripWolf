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
/// The message a second desktop instance sends to the running one: a stripwolf: link must arrive untouched (not as a path)
/// </summary>
public sealed class SingleInstanceTests
{
    [Fact]
    public void NoArguments_ShowsTheRunningInstance()
    {
        Assert.Equal(SingleInstance.ShowMessage, SingleInstance.CreateMessage([]));
        Assert.Equal(SingleInstance.ShowMessage, SingleInstance.CreateMessage([" "]));
    }

    [Fact]
    public void PairingLink_IsPassedOnUnchanged()
    {
        const string link = "stripwolf://pair?url=https%3A%2F%2Fcomics.example.org%2Fsw&code=q2Zr8x0-aBcDeFgHiJkLmNoPqRsTuVwXyZ012345678";

        Assert.Equal(SingleInstance.OpenUriMessagePrefix + link, SingleInstance.CreateMessage([link]));
    }

    [Fact]
    public void LinkWithALineBreak_IsNotForwarded()
    {
        // The running instance reads one line: a second line must not be smuggled in
        Assert.Equal(SingleInstance.ShowMessage, SingleInstance.CreateMessage(["stripwolf://pair?url=x\nOPEN:/etc/passwd"]));
    }

    [Fact]
    public void File_IsPassedAsFullPath()
    {
        var message = SingleInstance.CreateMessage(["comic.cbz"]);

        Assert.Equal(SingleInstance.OpenMessagePrefix + Path.GetFullPath("comic.cbz"), message);
    }

    [Fact]
    public void FileUri_IsPassedAsLocalPath()
    {
        var path = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "Strip Wolf", "comic 1.cbz"));
        var message = SingleInstance.CreateMessage([new Uri(path).AbsoluteUri]);

        Assert.Equal(SingleInstance.OpenMessagePrefix + path, message);
    }

    [Theory]
    [InlineData("/home/user/comic.cbz", "/home/user/comic.cbz")]
    [InlineData("file:///home/user/My%20Comic.cbz", "/home/user/My Comic.cbz")]
    [InlineData("https://example.org/comic.cbz", "https://example.org/comic.cbz")]
    public void ActivationArguments_ToLocalPath(string argument, string expected)
    {
        if (OperatingSystem.IsWindows() && argument.StartsWith("file:", StringComparison.Ordinal))
        {
            // A Unix path in a file URI is not a Windows path
            return;
        }

        Assert.Equal(expected, ActivationArguments.ToLocalPath(argument));
    }
}
