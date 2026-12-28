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

using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StripWolf.Core.Models;
using StripWolf.Core.Services;

namespace StripWolf.Core.ViewModels;

/// <summary>
/// The buttons "Want to read" and "Set aside" for the comic or series that is shown (library, server books and server series)
/// </summary>
public partial class ReadingMarksViewModel : ViewModelBase
{
    private readonly ReadingMarkService _service;
    private ReadingTarget? _book;
    private ReadingTarget? _series;
    private int _preparation;

    public ReadingMarksViewModel(ReadingMarkService service)
    {
        _service = service;
        _service.MarksChanged += (_, _) => Dispatcher.UIThread.Post(() => _ = RefreshAsync());
    }

    /// <summary>A comic is shown, not a series as a whole</summary>
    [ObservableProperty]
    private bool _hasBook;

    /// <summary>The comic belongs to a series, or a series is shown</summary>
    [ObservableProperty]
    private bool _hasSeries;

    [ObservableProperty]
    private bool _isBookWanted;

    [ObservableProperty]
    private bool _isSeriesWanted;

    [ObservableProperty]
    private bool _isSetAside;

    /// <summary>A comic of the library, null: none is shown</summary>
    public async Task PrepareAsync(Comic? comic)
    {
        var preparation = ++_preparation;
        if (comic is null)
        {
            Prepare(null, null);
            return;
        }

        var state = await _service.GetStateAsync();
        if (preparation == _preparation)
        {
            Show(state, state.BookOf(comic), state.SeriesOf(comic));
        }
    }

    /// <summary>A book, a series or both of a server; null and null: nothing to mark, the buttons are hidden</summary>
    public void Prepare(ReadingTarget? book, ReadingTarget? series)
    {
        _preparation++;
        _book = book;
        _series = series;
        HasBook = book is not null;
        HasSeries = series is { IsSeries: true };
        IsBookWanted = IsSeriesWanted = IsSetAside = false;
        _ = RefreshAsync();
    }

    private async Task RefreshAsync()
    {
        if (_book is null && _series is null)
        {
            return;
        }

        var preparation = _preparation;
        var state = await _service.GetStateAsync();
        if (preparation == _preparation)
        {
            Show(state, _book, _series);
        }
    }

    private void Show(ReadingMarkState state, ReadingTarget? book, ReadingTarget? series)
    {
        _book = book;
        _series = series;
        HasBook = book is not null;
        HasSeries = series is { IsSeries: true };
        IsBookWanted = book is not null && state.IsWanted(book);
        IsSeriesWanted = series is { IsSeries: true } && state.IsWanted(series);
        IsSetAside = series is not null && state.IsSetAside(series);
    }

    [RelayCommand]
    private Task ToggleBookWantedAsync() => SetAsync(ReadingMarkKind.WantToRead, _book, IsBookWanted = !IsBookWanted);

    [RelayCommand]
    private Task ToggleSeriesWantedAsync() => SetAsync(ReadingMarkKind.WantToRead, _series, IsSeriesWanted = !IsSeriesWanted);

    [RelayCommand]
    private Task ToggleSetAsideAsync() => SetAsync(ReadingMarkKind.SetAside, _series, IsSetAside = !IsSetAside);

    private Task SetAsync(ReadingMarkKind kind, ReadingTarget? target, bool set) => target is null ? Task.CompletedTask : _service.SetAsync(kind, target, set);
}
