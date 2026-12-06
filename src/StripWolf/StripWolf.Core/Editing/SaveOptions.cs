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

using StripWolf.Core.Models;

namespace StripWolf.Core.Editing;

/// <summary>
/// The image format of the saved pages
/// </summary>
public enum EditorImageFormat
{
    /// <summary>The format of the source page (JPEG, PNG or WebP; other formats become PNG)</summary>
    Keep,
    Jpeg,
    WebP,
    Png
}

/// <summary>
/// A screen the pages can be reduced to, the size is in pixels with the device upright (portrait).
/// Wide pages (spreads) use the screen sideways.
/// </summary>
public sealed record ScreenPreset(string Id, string Name, int Width, int Height)
{
    public const string AsIsId = "as-is";
    public const string ThisDeviceId = "this-device";
    public const string CustomId = "custom";

    public bool IsAsIs => Id == AsIsId;

    public override string ToString() => Width > 0 ? $"{Name} ({Width}×{Height})" : Name;

    /// <summary>
    /// The presets for well known screens. "This device" and "Custom" are added by the editor with their measured or
    /// typed sizes.
    /// </summary>
    public static readonly IReadOnlyList<ScreenPreset> KnownScreens =
    [
        new("oneplus-pad-3", "OnePlus Pad 3", 2400, 3392),
        new("galaxy-tab-s10-ultra", "Galaxy Tab S10 Ultra", 1848, 2960),
        new("ipad-pro-13", "iPad Pro 13\" (M4)", 2064, 2752),
        new("ipad-pro-11", "iPad Pro 11\" (M4)", 1668, 2420),
        new("ipad-air-11", "iPad Air 11\" / iPad 10.9\"", 1640, 2360),
        new("ipad-mini", "iPad mini", 1488, 2266),
        new("galaxy-tab-s9-fe", "Galaxy Tab S9 FE / A9+", 1200, 1920),
        new("kindle-scribe", "Kindle Scribe", 1860, 2480),
        new("kobo-elipsa", "Kobo Elipsa / Sage", 1404, 1872),
        new("qhd-phone", "Phone QHD+", 1440, 3120),
        new("fhd-phone", "Phone FHD+", 1080, 2400),
        new("hd-phone", "Small phone / tablet HD", 720, 1600),
        new("fhd-monitor", "Monitor 1080p", 1080, 1920),
        new("qhd-monitor", "Monitor 1440p", 1440, 2560),
        new("uhd-monitor", "Monitor 4K", 2160, 3840)
    ];
}

/// <summary>
/// How a comic is saved
/// </summary>
public sealed record EditorSaveOptions
{
    /// <summary>
    /// The largest width of a portrait page in pixels, null to keep the size ("as is")
    /// </summary>
    public int? MaxWidth { get; init; }

    /// <summary>
    /// The largest height of a portrait page in pixels, null to keep the size ("as is")
    /// </summary>
    public int? MaxHeight { get; init; }

    public EditorImageFormat Format { get; init; } = EditorImageFormat.Keep;

    /// <summary>
    /// JPEG and WebP quality, 1-100
    /// </summary>
    public int Quality { get; init; } = 85;

    /// <summary>
    /// Writes the reviewed panels as ACBF document into the CBZ
    /// </summary>
    public bool WriteAcbf { get; init; } = true;

    public static EditorSaveOptions ForPreset(ScreenPreset preset) => preset.IsAsIs || preset.Width <= 0
        ? new EditorSaveOptions()
        : new EditorSaveOptions { MaxWidth = preset.Width, MaxHeight = preset.Height };

    public bool KeepsSize => MaxWidth is null || MaxHeight is null;

    /// <summary>
    /// The size a page is saved at: reduced to fit the screen (used sideways for wide pages), never enlarged
    /// </summary>
    public (int Width, int Height) FitSize((int Width, int Height) size)
    {
        if (KeepsSize)
        {
            return size;
        }

        int maxWidth = MaxWidth!.Value, maxHeight = MaxHeight!.Value;
        if (size.Width > size.Height != maxWidth > maxHeight)
        {
            (maxWidth, maxHeight) = (maxHeight, maxWidth);
        }

        double scale = Math.Min(1, Math.Min(maxWidth / (double)size.Width, maxHeight / (double)size.Height));
        return scale >= 1
            ? size
            : (Math.Max(1, (int)Math.Round(size.Width * scale)), Math.Max(1, (int)Math.Round(size.Height * scale)));
    }
}
