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

using System.Globalization;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StripWolf.Core.Models;
using StripWolf.Core.Resources;
using StripWolf.Core.Services;

namespace StripWolf.Core.ViewModels;

/// <summary>
/// The reader's own bookmarks on pages (<see cref="PageBookmarkService"/>) and those inside the file (ComicInfo.xml): the bookmark panel,
/// the marks on the page slider and the keys
/// </summary>
public partial class ReaderViewModel
{
    private readonly PageBookmarkService _pageBookmarkService;

    [ObservableProperty]
    private bool _isBookmarksPanelVisible;

    /// <summary>The reader's own bookmarks in page order</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOwnBookmarks))]
    [NotifyPropertyChangedFor(nameof(BookmarkMarks))]
    [NotifyPropertyChangedFor(nameof(IsPageBookmarked))]
    [NotifyPropertyChangedFor(nameof(BookmarkIconKey))]
    [NotifyPropertyChangedFor(nameof(ToggleBookmarkText))]
    private IReadOnlyList<ReaderBookmarkItem> _ownBookmarks = [];

    /// <summary>The bookmarks inside the file</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFileBookmarks))]
    private IReadOnlyList<ReaderBookmarkItem> _fileBookmarks = [];

    public bool HasOwnBookmarks => OwnBookmarks.Count > 0;

    public bool HasFileBookmarks => FileBookmarks.Count > 0;

    /// <summary>Where the slider shows a mark: the pages the reader bookmarked</summary>
    public IReadOnlyList<double> BookmarkMarks => [.. OwnBookmarks.Select(bookmark => (double)bookmark.PageIndex)];

    /// <summary>A page on screen has a bookmark (of two pages: one of them)</summary>
    public bool IsPageBookmarked => MarkedPage is not null;

    public string BookmarkIconKey => IsPageBookmarked ? "Icon.Bookmark" : "Icon.BookmarkAdd";

    public string ToggleBookmarkText => string.Format(CultureInfo.CurrentCulture,
        IsPageBookmarked ? Loc.Instance.BookmarkRemovePage : Loc.Instance.BookmarkAddPage, ToDisplayPageNumber(MarkedPage ?? CurrentPage));

    private int? MarkedPage
    {
        get
        {
            var spread = GetCurrentSpread();
            return OwnBookmarks.FirstOrDefault(bookmark => spread.Contains(bookmark.PageIndex))?.PageIndex;
        }
    }

    /// <summary>Another page shows, or other pages belong together</summary>
    private void RefreshBookmarkState()
    {
        OnPropertyChanged(nameof(IsPageBookmarked));
        OnPropertyChanged(nameof(BookmarkIconKey));
        OnPropertyChanged(nameof(ToggleBookmarkText));
    }

    private void ResetBookmarks()
    {
        IsBookmarksPanelVisible = false;
        OwnBookmarks = [];
        FileBookmarks = [];
    }

    /// <summary>Reads the bookmarks of the open comic from this device</summary>
    private async Task LoadBookmarksAsync()
    {
        if (Comic is not { } comic)
        {
            return;
        }

        var bookmarks = await _pageBookmarkService.GetAsync(comic.Id);
        if (Comic?.Id != comic.Id)
        {
            return;
        }

        // A note being written is not lost when the sync brings other bookmarks
        var edited = OwnBookmarks.FirstOrDefault(bookmark => bookmark.IsEditing);
        OwnBookmarks = [.. bookmarks.Where(bookmark => bookmark.PageIndex < comic.PageCount).Select(bookmark =>
            edited?.PageIndex == bookmark.PageIndex ? edited : new ReaderBookmarkItem(bookmark.PageIndex, DescribePage(bookmark.PageIndex), bookmark.Note))];
        FileBookmarks = [.. (ComicInfo?.Pages ?? [])
            .Where(page => !string.IsNullOrWhiteSpace(page.Bookmark) && page.Image >= 0 && page.Image < comic.PageCount)
            .OrderBy(page => page.Image)
            .Select(page => new ReaderBookmarkItem(page.Image, DescribePage(page.Image), page.Bookmark!.Trim()))];
    }

    private string DescribePage(int pageIndex) => string.Format(CultureInfo.CurrentCulture, Loc.Instance.BookmarkPage, ToDisplayPageNumber(pageIndex));

    /// <summary>The sync stored other bookmarks</summary>
    private void OnBookmarksChanged(object? sender, int comicId) => Dispatcher.UIThread.Post(() =>
    {
        if (_isComicOpen && Comic?.Id == comicId)
        {
            _ = LoadBookmarksAsync();
        }
    });

    [RelayCommand]
    private async Task ToggleBookmarksPanelAsync()
    {
        if (IsBookmarksPanelVisible)
        {
            IsBookmarksPanelVisible = false;
            return;
        }

        if (Comic is not { } comic || !_isComicOpen)
        {
            return;
        }

        IsInfoPanelVisible = false;
        await LoadBookmarksAsync();
        IsBookmarksPanelVisible = true;
        // Another device may have changed them meanwhile
        _ = _pageBookmarkService.SyncComicAsync(comic);
    }

    /// <summary>Sets a bookmark on the page shown now, or removes it</summary>
    [RelayCommand]
    private async Task ToggleBookmarkAsync()
    {
        if (Comic is not { } comic || !_isComicOpen)
        {
            return;
        }

        if (MarkedPage is { } marked)
        {
            await _pageBookmarkService.RemoveAsync(comic.Id, marked);
        }
        else
        {
            await _pageBookmarkService.SetAsync(comic.Id, CurrentPage);
        }
        await StoredBookmarkAsync(comic);
    }

    /// <summary>The same by key: the panel stays closed, a short message says what happened</summary>
    [RelayCommand]
    private async Task ToggleBookmarkByKeyAsync()
    {
        if (!_isComicOpen)
        {
            return;
        }

        var page = ToDisplayPageNumber(MarkedPage ?? CurrentPage);
        await ToggleBookmarkAsync();
        if (!IsBookmarksPanelVisible)
        {
            await ShowPageNoticeAsync(string.Format(CultureInfo.CurrentCulture, IsPageBookmarked ? Loc.Instance.BookmarkSet : Loc.Instance.BookmarkRemoved, page), TimeSpan.FromSeconds(2));
        }
    }

    [RelayCommand]
    private void GoToBookmark(ReaderBookmarkItem bookmark)
    {
        IsBookmarksPanelVisible = false;
        CurrentPage = bookmark.PageIndex;
    }

    [RelayCommand]
    private async Task RemoveBookmarkAsync(ReaderBookmarkItem bookmark)
    {
        if (Comic is { } comic)
        {
            await _pageBookmarkService.RemoveAsync(comic.Id, bookmark.PageIndex);
            await StoredBookmarkAsync(comic);
        }
    }

    [RelayCommand]
    private void EditBookmarkNote(ReaderBookmarkItem bookmark)
    {
        CancelBookmarkNote();
        bookmark.EditedNote = bookmark.Note;
        bookmark.IsEditing = true;
        BookmarkNoteOpened?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>A note can be written now: the view puts the cursor there</summary>
    public event EventHandler? BookmarkNoteOpened;

    [RelayCommand]
    private async Task SaveBookmarkNoteAsync()
    {
        if (Comic is { } comic && OwnBookmarks.FirstOrDefault(bookmark => bookmark.IsEditing) is { } edited)
        {
            edited.IsEditing = false;
            await _pageBookmarkService.SetAsync(comic.Id, edited.PageIndex, edited.EditedNote);
            await StoredBookmarkAsync(comic);
        }
    }

    /// <returns>True when a note was being written</returns>
    public bool CancelBookmarkNote()
    {
        if (OwnBookmarks.FirstOrDefault(bookmark => bookmark.IsEditing) is not { } edited)
        {
            return false;
        }

        edited.IsEditing = false;
        return true;
    }

    private async Task StoredBookmarkAsync(Comic comic)
    {
        await LoadBookmarksAsync();
        // In the background: without a connection it is sent later
        _ = _pageBookmarkService.SyncComicAsync(comic);
    }
}

/// <summary>
/// One bookmark in the reader's bookmark panel
/// </summary>
public sealed partial class ReaderBookmarkItem(int pageIndex, string page, string note) : ObservableObject
{
    public int PageIndex { get; } = pageIndex;

    /// <summary>"Page 12", counted as the reader counts</summary>
    public string Page { get; } = page;

    public string Note { get; } = note;

    public bool HasNote => Note.Length > 0;

    [ObservableProperty]
    private bool _isEditing;

    [ObservableProperty]
    private string _editedNote = note;
}
