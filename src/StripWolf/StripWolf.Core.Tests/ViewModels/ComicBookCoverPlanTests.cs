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
using StripWolf.Core.ViewModels;
using StripWolf.Formats.Images;
using Xunit;

namespace StripWolf.Core.Tests;

public sealed class ComicBookCoverPlanTests
{
    /// <summary>A book whose pages are only sizes and types, as a server or a file would tell them</summary>
    private sealed class FakeSource((int, int) cover, (int, int) page, string?[] types, bool rightToLeft = false) : IBookCoverSource
    {
        public string Name => "fake";
        public int PageCount => types.Length;
        public Task<(int Width, int Height)?> CoverSizeAsync() => Task.FromResult<(int, int)?>(cover);
        public Task<IReadOnlyList<(int? Width, int? Height)>> OtherPageSizesAsync() =>
            Task.FromResult<IReadOnlyList<(int?, int?)>>([(page.Item1, page.Item2), (page.Item1, page.Item2)]);
        public Task<(IReadOnlyList<string?> Types, IReadOnlySet<int> Hidden)> PageFactsAsync() =>
            Task.FromResult<(IReadOnlyList<string?>, IReadOnlySet<int>)>((types, new HashSet<int>()));
        public Task<bool> RightToLeftAsync() => Task.FromResult(rightToLeft);
        public Task<byte[]?> CoverAsync() => Task.FromResult<byte[]?>(null);
        public Task<byte[]?> PageAsync(int index) => Task.FromResult<byte[]?>(null);
    }

    [Fact]
    public async Task An_upright_cover_gets_the_last_page_as_its_back()
    {
        var plan = await ComicBookCoverViewModel.PlanAsync(new FakeSource((1065, 1400), (1065, 1400), new string?[48]));
        Assert.NotNull(plan);
        Assert.False(plan.Wide);
        Assert.Equal(48, plan.BackPage);
        Assert.Equal(BookCovers.Depth(48), plan.Depth);
    }

    [Fact]
    public async Task A_wrap_around_scan_is_split_into_front_spine_and_back_with_the_spine_as_depth()
    {
        // Lustiges Taschenbuch Crime 001: back, spine and front on a 3600 x 2414 page, the other pages 2118 x 3067
        var plan = await ComicBookCoverViewModel.PlanAsync(new FakeSource((3600, 2414), (2118, 3067), new string?[322]));
        Assert.NotNull(plan);
        Assert.True(plan.Wide);
        Assert.NotNull(plan.Parts?.Spine);
        Assert.False(plan.Parts!.SpineOnRight);
        Assert.Equal(BookCovers.MaxDepth, plan.Depth);
    }

    [Fact]
    public async Task A_landscape_album_stays_flat()
    {
        Assert.Null(await ComicBookCoverViewModel.PlanAsync(new FakeSource((1600, 1100), (1600, 1100), new string?[48])));
    }
}
