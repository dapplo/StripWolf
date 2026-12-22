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
using StripWolf.Formats.Identifiers;

namespace StripWolf.Core.ViewModels;

/// <summary>
/// The details of one comic as the comic information shows them, in the library and in the reader (<c>ComicDetailsView</c>): both take
/// them from <see cref="LibraryService.GetComicDetailsAsync(Comic)"/>, so they always say the same.
/// </summary>
public sealed partial class ComicDetailsViewModel : ObservableObject
{
    private readonly LibraryService _libraryService;
    private readonly ComicLookupService _lookupService;
    private readonly IExternalLinkService _externalLinkService;
    private Comic? _comic;
    private int _version;

    public ComicDetailsViewModel(LibraryService libraryService, ComicBarcodeService barcodeService, ComicLookupService lookupService, IExternalLinkService externalLinkService)
    {
        _libraryService = libraryService;
        _lookupService = lookupService;
        _externalLinkService = externalLinkService;
        // the view models that own this one live as long as the services
        barcodeService.Searched += OnDetailsFound;
        lookupService.LookedUp += OnDetailsFound;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Creators))]
    [NotifyPropertyChangedFor(nameof(Barcode))]
    private ComicInfo? _info;

    /// <summary>The catalogues that know the comic, with its page there</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCatalogues))]
    private IReadOnlyList<CatalogueLink> _catalogues = [];

    public bool HasCatalogues => Catalogues.Count > 0;

    public string? Creators => Info?.GetAuthors();

    /// <summary>"ISBN 9789…", or another code as it is</summary>
    public string? Barcode => CatalogueDetails.LookupCode(Info?.GTIN) is { } code && Isbn.Normalize(code) is { } isbn ? $"ISBN {isbn}" : Info?.GTIN;

    /// <summary>Shows the details of <paramref name="comic"/>: what the library knows at once, the rest when it is read</summary>
    public Task PrepareAsync(Comic? comic)
    {
        _comic = comic;
        Info = comic is null ? null : ComicDetails.Merge(comic, null, isSavedInApp: false, null, null);
        Catalogues = [];
        return RefreshAsync();
    }

    /// <summary>Reads the details of the comic again, after they changed</summary>
    public async Task RefreshAsync()
    {
        var version = ++_version;
        if (_comic is not { } comic)
        {
            return;
        }
        try
        {
            var info = await _libraryService.GetComicDetailsAsync(comic);
            var lookup = comic.Id == 0 ? null : await _lookupService.GetAsync(comic.Id);
            if (version == _version)
            {
                Info = info;
                Catalogues = lookup is not null && lookup.Code == CatalogueDetails.LookupCode(info.GTIN) ? lookup.Catalogues : [];
            }
        }
        catch (Exception ex)
        {
            Logger.Warning($"The details of {comic.FilePath} could not be read: {ex.Message}");
        }
    }

    private void OnDetailsFound(object? sender, int comicId) => Dispatcher.UIThread.Post(() =>
    {
        if (_comic?.Id == comicId)
        {
            _ = RefreshAsync();
        }
    });

    [RelayCommand]
    private void OpenCatalogue(CatalogueLink link)
    {
        if (link.Url is { } url)
        {
            _externalLinkService.OpenUrl(url);
        }
    }
}
