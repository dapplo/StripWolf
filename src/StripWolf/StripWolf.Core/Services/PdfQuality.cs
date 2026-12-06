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

namespace StripWolf.Core.Services;

/// <summary>
/// The PDF page quality setting, applied to the PDF renderer of the platform
/// </summary>
public static class PdfQuality
{
    /// <summary>
    /// The quality in use, set from the settings at start and when they change
    /// </summary>
    public static PdfPageQuality Current { get; private set; } = PdfPageQuality.Original;

    /// <summary>
    /// Sets the DPI and JPEG quality of new render sessions; Original also makes the reader and the import use the
    /// image stored in the PDF where the platform can
    /// </summary>
    public static void Apply(IPdfRenderer renderer, PdfPageQuality quality)
    {
        Current = quality;
        (renderer.RenderDpi, renderer.JpegQuality) = quality switch
        {
            PdfPageQuality.Standard => (150, 85),
            PdfPageQuality.High => (300, 92),
            _ => (300, 95)
        };
    }
}
