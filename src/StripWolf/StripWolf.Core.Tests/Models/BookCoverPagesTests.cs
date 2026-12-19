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

using StripWolf.Core.Models;
using Xunit;

namespace StripWolf.Core.Tests;

public sealed class BookCoverPagesTests
{
    private static readonly HashSet<int> NoneSkipped = [];

    [Fact]
    public void The_back_cover_is_the_last_page_without_page_types()
    {
        Assert.Equal(47, BookCoverPages.BackCoverIndex(48, new Dictionary<int, ComicPageType>(), NoneSkipped));
    }

    [Fact]
    public void A_BackCover_page_wins_over_the_last_page()
    {
        var types = new Dictionary<int, ComicPageType> { [45] = ComicPageType.BackCover, [47] = ComicPageType.Advertisement };
        Assert.Equal(45, BookCoverPages.BackCoverIndex(48, types, NoneSkipped));
    }

    [Fact]
    public void Deleted_and_server_skipped_pages_are_passed_over()
    {
        var types = new Dictionary<int, ComicPageType> { [47] = ComicPageType.Deleted };
        Assert.Equal(45, BookCoverPages.BackCoverIndex(48, types, new HashSet<int> { 46 }));
    }

    [Fact]
    public void There_is_no_back_cover_without_another_page()
    {
        Assert.Null(BookCoverPages.BackCoverIndex(1, new Dictionary<int, ComicPageType>(), NoneSkipped));
        Assert.Null(BookCoverPages.BackCoverIndex(2, new Dictionary<int, ComicPageType> { [1] = ComicPageType.Deleted }, NoneSkipped));
        Assert.Null(BookCoverPages.BackCoverIndex(3, new Dictionary<int, ComicPageType> { [2] = ComicPageType.FrontCover }, new HashSet<int> { 0, 1 }));
    }

    [Fact]
    public void More_pages_make_a_thicker_book_within_the_limits()
    {
        Assert.True(BookCoverPages.Depth(48) < BookCoverPages.Depth(200));
        Assert.Equal(BookCoverPages.MinDepth, BookCoverPages.Depth(1));
        Assert.Equal(BookCoverPages.MaxDepth, BookCoverPages.Depth(5000));
        Assert.Equal(BookCoverPages.Depth(BookCoverPages.UnknownPages), BookCoverPages.Depth(0));
    }
}
