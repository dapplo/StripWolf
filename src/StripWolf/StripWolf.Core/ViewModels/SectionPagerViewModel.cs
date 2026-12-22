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

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StripWolf.Core.Resources;

namespace StripWolf.Core.ViewModels;

/// <summary>
/// The pages of a home section that shows one page at a time: which one is shown, how many items there are, and the
/// previous / next buttons
/// </summary>
/// <param name="showPageAsync">Loads a page (0-based) and shows it with <see cref="Show"/></param>
public partial class SectionPagerViewModel(Func<int, Task> showPageAsync) : ObservableObject
{
    private int _pageSize;
    private int _itemsOnPage;
    private bool _isCountOfNew;
    private int _loadVersion;

    /// <summary>The page shown (0-based)</summary>
    public int Page { get; private set; }

    /// <summary>The items on all pages; 0 when the section has no pages</summary>
    public int TotalItems { get; private set; }

    /// <summary>Whether there is more than the page shown</summary>
    public bool HasPages => TotalItems > _pageSize;

    /// <summary>"12 new" for the section header, empty when the items are not counted as new</summary>
    public string NewText => _isCountOfNew && TotalItems > 0 ? string.Format(Loc.Instance.RecentCountNew, TotalItems) : string.Empty;

    /// <summary>"11-20 of 37"</summary>
    public string RangeText => TotalItems == 0
        ? string.Empty
        : string.Format(Loc.Instance.PagerRange, Page * _pageSize + 1, Page * _pageSize + _itemsOnPage, TotalItems);

    private bool CanShowPrevious => Page > 0;

    private bool CanShowNext => (Page + 1) * _pageSize < TotalItems;

    [RelayCommand(CanExecute = nameof(CanShowPrevious))]
    private Task PreviousAsync() => showPageAsync(Page - 1);

    [RelayCommand(CanExecute = nameof(CanShowNext))]
    private Task NextAsync() => showPageAsync(Page + 1);

    /// <summary>Starts loading a page; a page that is still loading is no longer wanted</summary>
    /// <returns>The version for <see cref="IsCurrent"/></returns>
    public int BeginLoad() => ++_loadVersion;

    /// <summary>Whether no other load or <see cref="Reset"/> came after <see cref="BeginLoad"/></summary>
    public bool IsCurrent(int version) => version == _loadVersion;

    /// <summary>A page was loaded</summary>
    public void Show(int page, int pageSize, int itemsOnPage, int totalItems, bool isCountOfNew)
    {
        Page = page;
        _pageSize = pageSize;
        _itemsOnPage = itemsOnPage;
        TotalItems = totalItems;
        _isCountOfNew = isCountOfNew;
        Refresh();
    }

    /// <summary>Back to a section without pages</summary>
    public void Reset()
    {
        _loadVersion++;
        Show(0, 0, 0, 0, isCountOfNew: false);
    }

    /// <summary>Everything shown again, also in another language</summary>
    public void Refresh()
    {
        OnPropertyChanged(string.Empty);
        PreviousCommand.NotifyCanExecuteChanged();
        NextCommand.NotifyCanExecuteChanged();
    }
}
