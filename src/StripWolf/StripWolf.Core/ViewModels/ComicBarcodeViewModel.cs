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
using StripWolf.Core.Models;
using StripWolf.Core.Resources;
using StripWolf.Core.Services;

namespace StripWolf.Core.ViewModels;

/// <summary>
/// "Read barcode" in the metadata editor: searches the comic's pages for its barcode (ISBN or UPC) right away, also for a comic from a
/// server or one the background search skipped. The barcode itself is one of the comic's details (<see cref="ComicDetailsViewModel"/>).
/// </summary>
public sealed partial class ComicBarcodeViewModel : ObservableObject
{
    private readonly ComicBarcodeService _barcodeService;
    private readonly ComicTextService _textService;
    private Comic? _comic;

    public ComicBarcodeViewModel(ComicBarcodeService barcodeService, ComicTextService textService)
    {
        _textService = textService;
        _barcodeService = barcodeService;
    }

    /// <summary>The result of the last "Read barcode" (nothing found, unreadable), shown under the button</summary>
    [ObservableProperty]
    private string? _message;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ReadCommand))]
    private bool _isReading;

    /// <summary>"Read barcode" found a code (the stored form), for the GTIN field of the metadata editor</summary>
    public event EventHandler<string>? Found;

    /// <summary>The comic whose pages are searched</summary>
    public void Prepare(Comic? comic)
    {
        if (!ReferenceEquals(_comic, comic))
        {
            Message = null;
        }
        _comic = comic;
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
            var code = found?.Stored;
            if (code is null && _textService.IsReady)
            {
                Message = Loc.Instance.ReadingImprintPage;
                var text = await _textService.SearchNowAsync(comic);
                if (!ReferenceEquals(_comic, comic))
                {
                    return;
                }
                code = text?.Code;
            }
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
