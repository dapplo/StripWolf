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
/// The comic information: the comic's details from their one source (<see cref="ComicDetailsService"/>) and its cover. The library and
/// the reader each have one, shown by the same view (<c>ComicDetailsView</c>).
/// </summary>
public sealed partial class ComicDetailsViewModel : ObservableObject
{
    private readonly ComicDetailsService _detailsService;
    private readonly IExternalLinkService _externalLinkService;
    private int _version;

    public ComicDetailsViewModel(ComicDetailsService detailsService, IExternalLinkService externalLinkService, ComicBookCoverViewModel bookCover)
    {
        _detailsService = detailsService;
        _externalLinkService = externalLinkService;
        BookCover = bookCover;
        _detailsService.Changed += (_, comicId) =>
        {
            if (Comic?.Id == comicId)
            {
                Dispatcher.UIThread.Post(() => _ = RefreshAsync());
            }
        };
    }

    /// <summary>The comic shown (pages, format and file), null while nothing is</summary>
    [ObservableProperty]
    private Comic? _comic;

    [ObservableProperty]
    private ComicDetails _details = ComicDetails.Empty;

    /// <summary>The cover as a 3D book (setting "Covers as 3D books")</summary>
    public ComicBookCoverViewModel BookCover { get; }

    /// <summary>Shows <paramref name="comic"/>; null lets go of it</summary>
    public async Task PrepareAsync(Comic? comic)
    {
        // what the library's entry says at once, the rest when it is read
        Details = comic is null ? ComicDetails.Empty
            : ComicDetails.Empty with { Title = comic.Title, Series = comic.SeriesName, Number = comic.Number?.ToString(System.Globalization.CultureInfo.InvariantCulture) };
        Comic = comic;
        await Task.WhenAll(BookCover.PrepareAsync(comic), RefreshAsync());
    }

    private async Task RefreshAsync()
    {
        var version = ++_version;
        if (Comic is not { } comic)
        {
            return;
        }
        try
        {
            var details = await _detailsService.GetAsync(comic);
            if (version == _version)
            {
                Details = details;
            }
        }
        catch (Exception ex)
        {
            Logger.Warning($"The details of {comic.FilePath} could not be read: {ex.Message}");
        }
    }

    /// <summary>Opens the comic's page in a catalogue</summary>
    [RelayCommand]
    private void OpenCatalogue(CatalogueLink link)
    {
        if (link.Url is { } url)
        {
            _externalLinkService.OpenUrl(url);
        }
    }
}
