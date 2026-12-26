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
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StripWolf.Core.Editing;
using StripWolf.Core.Reading;

namespace StripWolf.Core.ViewModels;

/// <summary>
/// Showing the pages without their white border. Only in the normal mode: guided and zoomed reading fill the screen with a part of the page
/// anyway, and in continuous scrolling the strips of a webtoon must keep the same width to fit together. The file is not changed.
/// </summary>
public partial class ReaderViewModel
{
    /// <summary>The part of each page that is shown, found when the page is decoded for the first time</summary>
    private readonly ConcurrentDictionary<int, NormalizedRect> _pageCrops = new();

    /// <summary>The white borders are cut off while reading. The choice is remembered.</summary>
    [ObservableProperty]
    private bool _isCroppingBorders;

    /// <summary>The page editor works on the whole page</summary>
    private bool ShowsCroppedPages => IsCroppingBorders && IsNormalMode && PanelFix is null;

    partial void OnIsCroppingBordersChanged(bool value)
    {
        ClearBitmapPrefetchCache();
        if (IsNormalMode)
        {
            ReloadPages();
        }
    }

    [RelayCommand]
    private Task ToggleCropBordersAsync()
    {
        IsCroppingBorders = !IsCroppingBorders;
        var value = IsCroppingBorders;
        return _settingsService.UpdateSettingsAsync(settings => settings.CropWhiteBorders = value);
    }

    /// <summary>The part of the page to show</summary>
    /// <param name="page">The page (index in the file)</param>
    /// <param name="image">The page as it is in the file, at its start</param>
    /// <param name="width">The width of the page in pixels</param>
    private NormalizedRect GetPageCrop(int page, Stream image, int width) =>
        _pageCrops.TryGetValue(page, out var crop) ? crop : _pageCrops[page] = PageCropper.Find(image, width);
}
