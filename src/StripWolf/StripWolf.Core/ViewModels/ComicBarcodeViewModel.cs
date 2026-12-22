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
using StripWolf.Core.Resources;
using StripWolf.Core.Services;

namespace StripWolf.Core.ViewModels;

/// <summary>
/// The barcode (ISBN or UPC) of the comic in the comic information: what the background search found, and "Read barcode", which
/// searches the comic's pages right away (also for a comic from a server or one the background search skipped).
/// </summary>
public sealed partial class ComicBarcodeViewModel : ObservableObject
{
    private readonly ComicBarcodeService _barcodeService;
    private readonly ComicTextService _textService;
    private Comic? _comic;
    private int _prepareVersion;

    public ComicBarcodeViewModel(ComicBarcodeService barcodeService, ComicTextService textService)
    {
        _textService = textService;
        _barcodeService = barcodeService;
        _barcodeService.Searched += (_, comicId) =>
        {
            if (_comic?.Id == comicId && !IsReading)
            {
                Dispatcher.UIThread.Post(() => _ = PrepareAsync(_comic));
            }
        };
    }

    /// <summary>The found barcode as stored (13 digits, a space and the add-on), null when there is none</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCode))]
    private string? _code;

    /// <summary>The barcode as shown: "ISBN 9789…" or the code with its add-on</summary>
    [ObservableProperty]
    private string? _display;

    /// <summary>The result of the last "Read barcode" (nothing found, unreadable), shown under the button</summary>
    [ObservableProperty]
    private string? _message;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ReadCommand))]
    private bool _isReading;

    public bool HasCode => Code is not null;

    /// <summary>"Read barcode" found a code (the stored form), for the GTIN field of the metadata editor</summary>
    public event EventHandler<string>? Found;

    /// <summary>Shows the stored result of <paramref name="comic"/></summary>
    public async Task PrepareAsync(Comic? comic)
    {
        var version = ++_prepareVersion;
        if (!ReferenceEquals(_comic, comic))
        {
            Message = null;
        }
        _comic = comic;
        ComicBarcode? stored = null;
        if (comic is not null)
        {
            try
            {
                stored = await _barcodeService.GetAsync(comic.Id);
            }
            catch (Exception ex)
            {
                Logger.Info($"No stored barcode for {comic.FilePath}: {ex.Message}");
            }
        }
        if (version == _prepareVersion)
        {
            Show(stored?.Code, stored?.Isbn);
        }
    }

    private void Show(string? code, string? isbn)
    {
        Code = code;
        Display = code is null ? null : isbn is not null ? $"ISBN {isbn}" : code;
    }

    private bool CanRead() => !IsReading;

    [RelayCommand(CanExecute = nameof(CanRead))]
    private async Task ReadAsync()
    {
        if (_comic is not { } comic)
        {
            return;
        }
        IsReading = true;
        Message = Loc.Instance.ReadingBarcode;
        try
        {
            var found = await _barcodeService.SearchNowAsync(comic);
            if (!ReferenceEquals(_comic, comic))
            {
                return;
            }
            var (code, isbn) = (found?.Stored, found?.Isbn);
            if (code is null && _textService.IsReady)
            {
                Message = Loc.Instance.ReadingImprintPage;
                var text = await _textService.SearchNowAsync(comic);
                if (!ReferenceEquals(_comic, comic))
                {
                    return;
                }
                (code, isbn) = (text?.Code, text?.Isbn);
            }
            Show(code, isbn);
            Message = code is not null ? null : _textService.IsReady ? Loc.Instance.NoBarcodeOrImprintFound : Loc.Instance.NoBarcodeFound;
            if (code is not null)
            {
                Found?.Invoke(this, code);
            }
        }
        catch (Exception ex)
        {
            Logger.Info($"Barcode of {comic.FilePath} not read: {ex.Message}");
            if (ReferenceEquals(_comic, comic))
            {
                Message = Loc.Instance.BarcodeNotRead;
            }
        }
        finally
        {
            IsReading = false;
        }
    }
}
