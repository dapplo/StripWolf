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
using CommunityToolkit.Mvvm.ComponentModel;
using StripWolf.Core.Models;
using StripWolf.Core.Resources;

namespace StripWolf.Core.ViewModels;

public enum MetadataFieldKind
{
    Text,
    MultiLine,
    Number,
    Decimal,
    Choice
}

/// <summary>
/// One ComicInfo.xml field in the metadata form of the editor. The value is edited as text and written to the
/// ComicInfo object right away; numbers which can't be parsed are shown as error and not written.
/// </summary>
public sealed partial class EditorMetadataField : ObservableObject
{
    private readonly Func<ComicInfo, string?> _get;
    private readonly Action<ComicInfo, string?> _set;
    private readonly Func<string?, bool> _isValid;
    private ComicInfo _comicInfo;

    private EditorMetadataField(string key, MetadataFieldKind kind, ComicInfo comicInfo, Func<ComicInfo, string?> get,
        Action<ComicInfo, string?> set, Func<string?, bool>? isValid = null, IReadOnlyList<string>? choices = null)
    {
        Key = key;
        Kind = kind;
        _comicInfo = comicInfo;
        _get = get;
        _set = set;
        _isValid = isValid ?? (_ => true);
        Choices = choices ?? [];
        _value = get(comicInfo) ?? string.Empty;
    }

    /// <summary>
    /// The ComicInfo.xml element name
    /// </summary>
    public string Key { get; }

    public string Label => Loc.Instance.GetMetadataLabel(Key);

    public MetadataFieldKind Kind { get; }

    public bool IsMultiLine => Kind == MetadataFieldKind.MultiLine;
    public bool IsChoice => Kind == MetadataFieldKind.Choice;
    public bool IsTextBox => Kind != MetadataFieldKind.Choice;

    /// <summary>
    /// The values of a choice field, the first one (empty) means not set
    /// </summary>
    public IReadOnlyList<string> Choices { get; }

    [ObservableProperty]
    private string _value;

    [ObservableProperty]
    private bool _hasError;

    /// <summary>
    /// Raised after a valid value was written to the ComicInfo
    /// </summary>
    public event EventHandler? Changed;

    partial void OnValueChanged(string value)
    {
        var text = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        HasError = text is not null && !_isValid(text);
        if (HasError || text == _get(_comicInfo))
        {
            return;
        }

        _set(_comicInfo, text);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Shows the values of another ComicInfo (after undo or resume)
    /// </summary>
    public void Reload(ComicInfo comicInfo)
    {
        _comicInfo = comicInfo;
        var value = _get(comicInfo) ?? string.Empty;
        if (value != Value)
        {
            // Value equals the ComicInfo now, so OnValueChanged writes nothing
            Value = value;
        }

        HasError = false;
    }

    private static bool IsInt(string? text) => int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out _);

    private static int? ParseInt(string? text) =>
        int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : null;

    private static string? Format(int? value) => value?.ToString(CultureInfo.InvariantCulture);

    private static EditorMetadataField Text(string key, ComicInfo info, Func<ComicInfo, string?> get, Action<ComicInfo, string?> set, bool multiLine = false) =>
        new(key, multiLine ? MetadataFieldKind.MultiLine : MetadataFieldKind.Text, info, get, set);

    private static EditorMetadataField Number(string key, ComicInfo info, Func<ComicInfo, int?> get, Action<ComicInfo, int?> set) =>
        new(key, MetadataFieldKind.Number, info, i => Format(get(i)), (i, text) => set(i, ParseInt(text)), IsInt);

    private static EditorMetadataField Choice<T>(string key, ComicInfo info, Func<ComicInfo, T?> get, Action<ComicInfo, T?> set)
        where T : struct, Enum =>
        new(key, MetadataFieldKind.Choice, info,
            i => get(i)?.ToString() ?? string.Empty,
            (i, text) => set(i, Enum.TryParse<T>(text, out var value) ? value : null),
            text => Enum.TryParse<T>(text, out _),
            ["", .. Enum.GetNames<T>()]);

    /// <summary>
    /// All fields of ComicInfo.xml (v2.1), in the order of the schema, except the page list and page count which are
    /// written when saving
    /// </summary>
    public static List<EditorMetadataField> CreateAll(ComicInfo info) =>
    [
        Text("Title", info, i => i.Title, (i, v) => i.Title = v),
        Text("Series", info, i => i.Series, (i, v) => i.Series = v),
        Text("Number", info, i => i.Number, (i, v) => i.Number = v),
        Number("Count", info, i => i.Count, (i, v) => i.Count = v),
        Number("Volume", info, i => i.Volume, (i, v) => i.Volume = v),
        Text("AlternateSeries", info, i => i.AlternateSeries, (i, v) => i.AlternateSeries = v),
        Text("AlternateNumber", info, i => i.AlternateNumber, (i, v) => i.AlternateNumber = v),
        Number("AlternateCount", info, i => i.AlternateCount, (i, v) => i.AlternateCount = v),
        Text("Summary", info, i => i.Summary, (i, v) => i.Summary = v, multiLine: true),
        Text("Notes", info, i => i.Notes, (i, v) => i.Notes = v, multiLine: true),
        Number("Year", info, i => i.Year, (i, v) => i.Year = v),
        Number("Month", info, i => i.Month, (i, v) => i.Month = v),
        Number("Day", info, i => i.Day, (i, v) => i.Day = v),
        Text("Writer", info, i => i.Writer, (i, v) => i.Writer = v),
        Text("Penciller", info, i => i.Penciller, (i, v) => i.Penciller = v),
        Text("Inker", info, i => i.Inker, (i, v) => i.Inker = v),
        Text("Colorist", info, i => i.Colorist, (i, v) => i.Colorist = v),
        Text("Letterer", info, i => i.Letterer, (i, v) => i.Letterer = v),
        Text("CoverArtist", info, i => i.CoverArtist, (i, v) => i.CoverArtist = v),
        Text("Editor", info, i => i.Editor, (i, v) => i.Editor = v),
        Text("Translator", info, i => i.Translator, (i, v) => i.Translator = v),
        Text("Publisher", info, i => i.Publisher, (i, v) => i.Publisher = v),
        Text("Imprint", info, i => i.Imprint, (i, v) => i.Imprint = v),
        Text("Genre", info, i => i.Genre, (i, v) => i.Genre = v),
        Text("Tags", info, i => i.Tags, (i, v) => i.Tags = v),
        Text("Web", info, i => i.Web, (i, v) => i.Web = v),
        Text("LanguageISO", info, i => i.LanguageISO, (i, v) => i.LanguageISO = v),
        Text("Format", info, i => i.Format, (i, v) => i.Format = v),
        Choice<YesNo>("BlackAndWhite", info, i => i.BlackAndWhite, (i, v) => i.BlackAndWhite = v),
        Choice<Manga>("Manga", info, i => i.Manga, (i, v) => i.Manga = v),
        Text("Characters", info, i => i.Characters, (i, v) => i.Characters = v),
        Text("Teams", info, i => i.Teams, (i, v) => i.Teams = v),
        Text("Locations", info, i => i.Locations, (i, v) => i.Locations = v),
        Text("StoryArc", info, i => i.StoryArc, (i, v) => i.StoryArc = v),
        Text("StoryArcNumber", info, i => i.StoryArcNumber, (i, v) => i.StoryArcNumber = v),
        Text("SeriesGroup", info, i => i.SeriesGroup, (i, v) => i.SeriesGroup = v),
        Choice<AgeRating>("AgeRating", info, i => i.AgeRating, (i, v) => i.AgeRating = v),
        new("CommunityRating", MetadataFieldKind.Decimal, info,
            i => i.CommunityRating?.ToString(CultureInfo.InvariantCulture),
            (i, v) => i.CommunityRating = decimal.TryParse(v, NumberStyles.Number, CultureInfo.InvariantCulture, out var rating) ? rating : null,
            v => decimal.TryParse(v, NumberStyles.Number, CultureInfo.InvariantCulture, out var rating) && rating is >= 0 and <= 5),
        Text("ScanInformation", info, i => i.ScanInformation, (i, v) => i.ScanInformation = v),
        Text("MainCharacterOrTeam", info, i => i.MainCharacterOrTeam, (i, v) => i.MainCharacterOrTeam = v),
        Text("Review", info, i => i.Review, (i, v) => i.Review = v, multiLine: true),
        Text("GTIN", info, i => i.GTIN, (i, v) => i.GTIN = v)
    ];
}
