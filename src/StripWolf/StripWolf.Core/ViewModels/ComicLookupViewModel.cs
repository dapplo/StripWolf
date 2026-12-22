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
using StripWolf.Formats.Catalogues;

namespace StripWolf.Core.ViewModels;

/// <summary>
/// "Look up details" in the metadata editor: asks the online catalogues about the ISBN or UPC in the GTIN field and fills the empty
/// fields. Which catalogues know the comic is one of its details (<see cref="ComicDetailsViewModel"/>).
/// </summary>
public sealed partial class ComicLookupViewModel : ObservableObject
{
    private readonly ComicLookupService _lookupService;
    private Comic? _comic;

    public ComicLookupViewModel(ComicLookupService lookupService)
    {
        _lookupService = lookupService;
    }

    /// <summary>What the last "Look up details" did, shown below the button</summary>
    [ObservableProperty]
    private string? _message;

    [ObservableProperty]
    private bool _isLookingUp;

    /// <summary>The comic that is looked up</summary>
    public void Prepare(Comic? comic)
    {
        if (!ReferenceEquals(_comic, comic))
        {
            Message = null;
        }
        _comic = comic;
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
