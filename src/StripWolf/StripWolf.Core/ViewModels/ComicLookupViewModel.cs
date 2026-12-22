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
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StripWolf.Core.Models;
using StripWolf.Core.Resources;
using StripWolf.Core.Services;
using StripWolf.Formats.Catalogues;

namespace StripWolf.Core.ViewModels;

/// <summary>
/// The online catalogues in the comic information: which ones know the comic, and "Look up details" in the metadata editor, which
/// asks them about the ISBN or UPC in the GTIN field and fills the empty fields
/// </summary>
public sealed partial class ComicLookupViewModel : ObservableObject
{
    private readonly ComicLookupService _lookupService;
    private Comic? _comic;
    private CatalogueLookup? _stored;
    private int _prepareVersion;

    public ComicLookupViewModel(ComicLookupService lookupService)
    {
        _lookupService = lookupService;
        _lookupService.LookedUp += (_, comicId) =>
        {
            if (_comic?.Id == comicId && !IsLookingUp)
            {
                Dispatcher.UIThread.Post(() => _ = PrepareAsync(_comic));
            }
        };
    }

    /// <summary>The catalogues that know the comic, with its page there</summary>
    public ObservableCollection<CatalogueLink> Catalogues { get; } = [];

    [ObservableProperty]
    private bool _hasCatalogues;

    /// <summary>What the last "Look up details" did, shown below the button</summary>
    [ObservableProperty]
    private string? _message;

    [ObservableProperty]
    private bool _isLookingUp;

    /// <summary>Shows the stored lookup of <paramref name="comic"/></summary>
    public async Task PrepareAsync(Comic? comic)
    {
        var version = ++_prepareVersion;
        if (!ReferenceEquals(_comic, comic))
        {
            Message = null;
            Show(null);
        }
        _comic = comic;
        CatalogueLookup? stored = null;
        if (comic is not null)
        {
            try
            {
                stored = await _lookupService.GetAsync(comic.Id);
            }
            catch (Exception ex)
            {
                Logger.Info($"No stored lookup for {comic.FilePath}: {ex.Message}");
            }
        }
        if (version == _prepareVersion)
        {
            Show(stored);
        }
    }

    private void Show(CatalogueLookup? lookup)
    {
        _stored = lookup;
        Catalogues.Clear();
        foreach (var link in lookup?.Catalogues ?? [])
        {
            Catalogues.Add(link);
        }
        HasCatalogues = Catalogues.Count > 0;
    }

    /// <summary>
    /// Fills the empty fields of the metadata editor with what the background lookup found, so saving the ComicInfo.xml keeps the
    /// details the library already shows
    /// </summary>
    public async Task FillFromStoredAsync(Comic comic, ComicInfo info)
    {
        var stored = ReferenceEquals(_comic, comic) && _stored is not null ? _stored : await _lookupService.GetAsync(comic.Id);
        if (stored?.Record is { } record && CatalogueDetails.LookupCode(info.GTIN) == stored.Code)
        {
            CatalogueDetails.FillInto(info, comic.FilePath, record, Urls(stored));
        }
    }

    /// <summary>"Look up details": asks the catalogues about the GTIN of <paramref name="info"/>; true when a field was filled</summary>
    public async Task<bool> LookUpAsync(Comic comic, ComicInfo info)
    {
        if (IsLookingUp)
        {
            return false;
        }
        if (CatalogueDetails.LookupCode(info.GTIN) is not { } code)
        {
            Message = Loc.Instance.LookupNeedsCode;
            return false;
        }
        IsLookingUp = true;
        Message = Loc.Instance.LookupRunning;
        try
        {
            var lookup = await _lookupService.LookupNowAsync(comic.Id, code);
            if (!ReferenceEquals(_comic, comic))
            {
                return false;
            }
            if (lookup.Record is not { } record)
            {
                Message = lookup.NeedsMetron ? Loc.Instance.LookupNeedsMetron
                    : lookup.Unavailable.Count > 0 ? string.Format(Loc.Instance.LookupUnavailable, Names(lookup.Unavailable))
                    : Loc.Instance.LookupUnknown;
                return false;
            }
            Show(lookup);
            var filled = CatalogueDetails.FillInto(info, comic.FilePath, record, Urls(lookup));
            Message = string.Format(filled ? Loc.Instance.LookupFilled : Loc.Instance.LookupNothingNew, Names(lookup.Catalogues.Select(link => link.Source)));
            return filled;
        }
        catch (Exception ex)
        {
            Logger.Info($"Details of {comic.FilePath} not looked up: {ex.Message}");
            if (ReferenceEquals(_comic, comic))
            {
                Message = Loc.Instance.LookupFailed;
            }
            return false;
        }
        finally
        {
            IsLookingUp = false;
        }
    }

    private static IEnumerable<string> Urls(CatalogueLookup lookup) => lookup.Catalogues.Select(link => link.Url).OfType<string>();

    private static string Names(IEnumerable<string> sources) => string.Join(", ", sources.Select(LookupSources.Name));
}
