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

using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.Formats.Webp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using SixLabors.ImageSharp.Processing.Processors.Normalization;

namespace StripWolf.Core.Editing;

/// <summary>
/// Renders an edited page: the source pages (parts) are rotated and cropped, placed side by side at a common height,
/// then the page is rotated, cropped, filtered and scaled.
/// </summary>
public static class PageRenderer
{
    /// <summary>
    /// Renders a page
    /// </summary>
    /// <param name="editor">The editor with the project (for the source sizes)</param>
    /// <param name="page">The page to render</param>
    /// <param name="loadSource">Loads a source page by its index, the renderer disposes the image</param>
    /// <param name="fit">The size the result has to fit in (keeping the aspect ratio, never enlarged), null for the full size</param>
    public static Image<Rgba32> Render(ComicEditor editor, EditorPage page, Func<int, Image<Rgba32>> loadSource, (int Width, int Height)? fit = null)
    {
        Image<Rgba32> image;
        if (page.Parts.Count == 1)
        {
            image = RenderPart(page.Parts[0], loadSource);
        }
        else
        {
            var parts = page.Parts.Select(part => RenderPart(part, loadSource)).ToList();
            try
            {
                var layout = EditorGeometry.SideBySide(parts.Select(part => (part.Width, part.Height)).ToList());
                image = new Image<Rgba32>(layout.Width, layout.Height, Color.White.ToPixel<Rgba32>());
                for (int i = 0; i < parts.Count; i++)
                {
                    int x = (int)Math.Round(layout.Offsets[i] * layout.Width);
                    int width = Math.Max(1, (int)Math.Round(layout.Widths[i] * layout.Width));
                    if (parts[i].Height != layout.Height || parts[i].Width != width)
                    {
                        parts[i].Mutate(context => context.Resize(width, layout.Height));
                    }

                    var part = parts[i];
                    image.Mutate(context => context.DrawImage(part, new Point(x, 0), 1f));
                }
            }
            finally
            {
                parts.ForEach(part => part.Dispose());
            }
        }

        try
        {
            Transform(image, page.Rotation, page.Crop);
            ApplyFilters(image, page.Filters);
            if (fit is { } target)
            {
                var size = new EditorSaveOptions { MaxWidth = target.Width, MaxHeight = target.Height }.FitSize((image.Width, image.Height));
                if (size != (image.Width, image.Height))
                {
                    image.Mutate(context => context.Resize(size.Width, size.Height, KnownResamplers.Lanczos3));
                }
            }

            return image;
        }
        catch
        {
            image.Dispose();
            throw;
        }
    }

    private static Image<Rgba32> RenderPart(PagePart part, Func<int, Image<Rgba32>> loadSource)
    {
        var image = loadSource(part.SourceIndex);
        try
        {
            Transform(image, part.Rotation, part.Crop);
            return image;
        }
        catch
        {
            image.Dispose();
            throw;
        }
    }

    private static void Transform(Image<Rgba32> image, int rotation, NormalizedRect? crop)
    {
        var rotateMode = EditorGeometry.NormalizeRotation(rotation) switch
        {
            90 => RotateMode.Rotate90,
            180 => RotateMode.Rotate180,
            270 => RotateMode.Rotate270,
            _ => RotateMode.None
        };
        if (rotateMode != RotateMode.None)
        {
            image.Mutate(context => context.Rotate(rotateMode));
        }

        if (crop is not null)
        {
            var pixels = EditorGeometry.ToPixels(crop, (image.Width, image.Height));
            if (pixels != (0, 0, image.Width, image.Height))
            {
                image.Mutate(context => context.Crop(new Rectangle(pixels.X, pixels.Y, pixels.Width, pixels.Height)));
            }
        }
    }

    /// <summary>
    /// Applies the filters of a page
    /// </summary>
    public static void ApplyFilters(Image<Rgba32> image, PageFilters filters)
    {
        if (filters.IsNone)
        {
            return;
        }

        image.Mutate(context =>
        {
            if (filters.Despeckle)
            {
                context.MedianBlur(1, true);
            }

            if (filters.AutoLevels)
            {
                context.HistogramEqualization(new HistogramEqualizationOptions
                {
                    Method = HistogramEqualizationMethod.Global,
                    ClipHistogram = true,
                    ClipLimit = 350
                });
            }

            if (Math.Abs(filters.Brightness - 1) > 0.001)
            {
                context.Brightness((float)filters.Brightness);
            }

            if (Math.Abs(filters.Contrast - 1) > 0.001)
            {
                context.Contrast((float)filters.Contrast);
            }

            if (filters.Grayscale)
            {
                context.Grayscale();
            }

            if (filters.Sharpen > 0)
            {
                context.GaussianSharpen((float)filters.Sharpen);
            }
        });
    }

    /// <summary>
    /// The file extension (with dot) of an image format, ".jpg", ".png" or ".webp"
    /// </summary>
    public static string ExtensionOf(EditorImageFormat format) => format switch
    {
        EditorImageFormat.Jpeg => ".jpg",
        EditorImageFormat.WebP => ".webp",
        _ => ".png"
    };

    /// <summary>
    /// The format a changed page is saved in: the chosen one, or for "keep" the format of its (first) source page
    /// </summary>
    public static EditorImageFormat ResolveFormat(EditorImageFormat format, string sourceName)
    {
        if (format != EditorImageFormat.Keep)
        {
            return format;
        }

        return Path.GetExtension(sourceName).ToLowerInvariant() switch
        {
            ".jpg" or ".jpeg" or ".jfif" => EditorImageFormat.Jpeg,
            ".webp" => EditorImageFormat.WebP,
            _ => EditorImageFormat.Png
        };
    }

    public static IImageEncoder CreateEncoder(EditorImageFormat format, int quality) => format switch
    {
        EditorImageFormat.Jpeg => new JpegEncoder { Quality = Math.Clamp(quality, 1, 100) },
        EditorImageFormat.WebP => new WebpEncoder { Quality = Math.Clamp(quality, 1, 100) },
        _ => new PngEncoder { CompressionLevel = PngCompressionLevel.BestCompression }
    };
}
