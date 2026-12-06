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


using StripWolf.Core.Editing;
using Xunit;

namespace StripWolf.Core.Tests;

/// <summary>
/// Saving an edited Komga book back into its library folder
/// </summary>
public sealed class EditorKomgaContextTests
{
    [Theory]
    [InlineData("/data/comics/Saga/Saga 01.cbz", "/data/comics", "Saga")]
    [InlineData("/data/comics/Saga/Vol 1/Saga 01.cbz", "/data/comics/", "Saga/Vol 1")]
    [InlineData("/data/comics/Saga 01.cbz", "/data/comics", "")]
    [InlineData("file:///data/comics/My%20Series/Book.cbz", "file:///data/comics", "My Series")]
    [InlineData(@"C:\Comics\Series\Book.cbz", @"C:\Comics", "Series")]
    [InlineData("/data/comics2/Saga/Saga 01.cbz", "/data/comics", "")]
    [InlineData("/other/Saga/Saga 01.cbz", "/data/comics", "")]
    public void RelativeFolderOf_ReturnsTheBookFolderBelowTheLibraryRoot(string bookUrl, string root, string expected)
    {
        Assert.Equal(expected, EditorKomgaContext.RelativeFolderOf(bookUrl, root));
    }
}
