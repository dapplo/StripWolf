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

using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StripWolf.Core.Models;
using StripWolf.Core.Resources;
using StripWolf.Core.Services;

namespace StripWolf.Core.ViewModels;

/// <summary>
/// One line of the reading history
/// </summary>
/// <param name="Entry">What was read</param>
/// <param name="Day">The day, only on the first entry of each day</param>
public sealed record ReadingHistoryItem(ReadingHistoryEntry Entry, string? Day)
{
    public string Title => Entry.Title;

    public string? SeriesName => Entry.SeriesName == Entry.Title ? null : Entry.SeriesName;

    /// <summary>From when to when, which pages, and whether the comic was finished</summary>
    public string Details
    {
        get
        {
            var from = Entry.StartedUtc.ToLocalTime().ToString("t");
            var until = Entry.EndedUtc.ToLocalTime().ToString("t");
            var pages = Entry.FromPage == Entry.ToPage
                ? string.Format(Loc.Instance.HistoryPage, Entry.ToPage)
                : string.Format(Loc.Instance.HistoryPages, Entry.FromPage, Entry.ToPage);
            return $"{(from == until ? from : $"{from} – {until}")} · {pages}{(Entry.Completed ? " · " + Loc.Instance.HistoryFinished : null)}";
        }
    }

    /// <summary>The comic is on this device, or the server told which series it is in</summary>
    public bool CanOpen => Entry.Comic is not null || Entry.SeriesId is not null;
}

/// <summary>
/// "Reading history" on the Activity tab
/// </summary>
public partial class ReadingHistoryViewModel(ReadingHistoryService service) : ViewModelBase
{
    private const int PageSize = 30;
    private int _limit = PageSize;

    /// <summary>A comic of the library is to be read</summary>
    public event EventHandler<int>? ComicOpenRequested;

    /// <summary>The comic is not on this device: its series on the server is to be shown</summary>
    public event EventHandler<KomgaSeriesNavigationRequest>? ViewSeriesRequested;

    [ObservableProperty]
    private ObservableCollection<ReadingHistoryItem> _items = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    private bool _isLoaded;

    [ObservableProperty]
    private bool _hasMore;

    [ObservableProperty]
    private bool _isConfirmingClear;

    public bool HasItems => Items.Count > 0;

    public bool IsEmpty => IsLoaded && Items.Count == 0;

    partial void OnItemsChanged(ObservableCollection<ReadingHistoryItem> value)
    {
        OnPropertyChanged(nameof(HasItems));
        OnPropertyChanged(nameof(IsEmpty));
    }

    /// <summary>The Activity tab is shown: the newest entries</summary>
    public Task ShowAsync()
    {
        _limit = PageSize;
        IsConfirmingClear = false;
        return ExecuteAsync(LoadAsync);
    }

    private async Task LoadAsync()
    {
        var (entries, hasMore) = await service.GetAsync(_limit);
        DateTime? day = null;
        var items = new List<ReadingHistoryItem>(entries.Count);
        foreach (var entry in entries)
        {
            var date = entry.EndedUtc.ToLocalTime().Date;
            items.Add(new ReadingHistoryItem(entry, date == day ? null : DayName(date)));
            day = date;
        }
        Items = new ObservableCollection<ReadingHistoryItem>(items);
        HasMore = hasMore;
        IsLoaded = true;
    }

    private static string DayName(DateTime date) => (DateTime.Today - date).Days switch
    {
        0 => Loc.Instance.Today,
        1 => Loc.Instance.Yesterday,
        _ => date.ToString("D")
    };

    [RelayCommand]
    private Task ShowMoreAsync()
    {
        _limit += PageSize;
        return ExecuteAsync(LoadAsync);
    }

    [RelayCommand]
    private void Open(ReadingHistoryItem? item)
    {
        if (item?.Entry.Comic is { } comic)
        {
            ComicOpenRequested?.Invoke(this, comic.Id);
        }
        else if (item?.Entry.SeriesId is { } seriesId)
        {
            ViewSeriesRequested?.Invoke(this, new KomgaSeriesNavigationRequest { SeriesId = seriesId, ServerId = item.Entry.ServerId });
        }
    }

    [RelayCommand]
    private Task RemoveAsync(ReadingHistoryItem? item) => item is null ? Task.CompletedTask : ExecuteAsync(async () =>
    {
        await service.RemoveAsync(item.Entry);
        await LoadAsync();
    }, Loc.Instance.HistoryRemoveFailed);

    [RelayCommand]
    private void AskClear() => IsConfirmingClear = true;

    [RelayCommand]
    private void CancelClear() => IsConfirmingClear = false;

    [RelayCommand]
    private Task ClearAsync()
    {
        IsConfirmingClear = false;
        return ExecuteAsync(async () =>
        {
            await service.ClearAsync();
            _limit = PageSize;
            await LoadAsync();
        }, Loc.Instance.HistoryRemoveFailed);
    }
}
