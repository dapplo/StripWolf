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
using StripWolf.Formats.Metadata;

namespace StripWolf.Core.Services;

/// <summary>
/// ACBF (Advanced Comic Book Format) describes every page with its frames (panels) in reading order, which StripWolf uses for
/// guided reading. Reading, writing and matching pages to images come from the shared Dapplo.StripWolf.Formats package (the
/// server reads the same files the same way); this class adds what only the app needs: panels for the reader.
/// </summary>
public static class AcbfService
{
    /// <summary>
    /// Frames smaller than this part of the page width or height are ignored (e.g. a stray point).
    /// </summary>
    private const double MinimumFrameSize = 0.01;

    /// <summary>
    /// Reads an ACBF document, returns null when the stream isn't a readable ACBF document.
    /// </summary>
    public static AcbfDocument? Read(Stream stream)
    {
        var document = AcbfParser.Parse(stream);
        if (document is null)
        {
            Logger.Warning("AcbfService: could not read the ACBF document");
        }

        return document;
    }

    /// <summary>
    /// Writes a minimal ACBF 1.1 document with the pages and their frames: the first page is the cover page, the
    /// others form the body. The required metadata (author, genre) is filled with placeholders.
    /// </summary>
    /// <param name="stream">The stream to write to, UTF-8</param>
    /// <param name="pages">The pages, the first one is the cover</param>
    /// <param name="title">The book title, optional</param>
    public static void Write(Stream stream, IReadOnlyList<AcbfPage> pages, string? title = null) => AcbfWriter.Write(stream, pages, title);

    /// <summary>
    /// A rectangular frame from a panel normalized to 0-1 (like <see cref="ComicPanel"/>), in pixels of the image
    /// </summary>
    public static AcbfFrame FrameFromBox(double x, double y, double width, double height, int imageWidth, int imageHeight) =>
        AcbfFrame.Rectangle(x * imageWidth, y * imageHeight, (x + width) * imageWidth, (y + height) * imageHeight);

    /// <summary>
    /// Parses the points attribute of a frame: "x1,y1 x2,y2 ...", in pixels of the page image. Malformed points are skipped.
    /// </summary>
    public static List<AcbfPoint> ParsePoints(string? points) => AcbfFrames.ParsePoints(points);

    /// <summary>
    /// Converts the frames of a page to panels in reading order. Guided reading shows rectangles, so a frame
    /// polygon becomes its bounding box, clipped to the page and normalized to 0-1.
    /// A page without (usable) frames is shown as one panel, like a splash page.
    /// </summary>
    /// <param name="pageIndex">The page index in StripWolf</param>
    /// <param name="frames">The frames of the ACBF page</param>
    /// <param name="imageWidth">The width of the page image in pixels, the frame coordinates use this</param>
    /// <param name="imageHeight">The height of the page image in pixels</param>
    public static PagePanelInfo ToPagePanelInfo(int pageIndex, IReadOnlyList<AcbfFrame> frames, int imageWidth, int imageHeight)
    {
        var panels = new List<ComicPanel>();
        if (imageWidth > 0 && imageHeight > 0)
        {
            foreach (var frame in frames)
            {
                var left = Math.Clamp(frame.MinX / imageWidth, 0, 1);
                var top = Math.Clamp(frame.MinY / imageHeight, 0, 1);
                var right = Math.Clamp(frame.MaxX / imageWidth, 0, 1);
                var bottom = Math.Clamp(frame.MaxY / imageHeight, 0, 1);
                if (right - left < MinimumFrameSize || bottom - top < MinimumFrameSize)
                {
                    continue;
                }

                panels.Add(new ComicPanel
                {
                    PageIndex = pageIndex,
                    PanelIndex = panels.Count,
                    X = left,
                    Y = top,
                    Width = right - left,
                    Height = bottom - top,
                    Confidence = 1.0
                });
            }
        }

        var isSplashPage = panels.Count == 0;
        if (isSplashPage)
        {
            panels.Add(new ComicPanel { PageIndex = pageIndex, PanelIndex = 0, X = 0, Y = 0, Width = 1, Height = 1, Confidence = 1.0 });
        }

        return new PagePanelInfo
        {
            PageIndex = pageIndex,
            Panels = panels,
            DetectionSuccessful = true,
            IsSplashPage = isSplashPage,
            IsFromComicPanelData = true
        };
    }

    /// <summary>
    /// Maps every ACBF page with an image in the comic to the StripWolf page index, by the image href.
    /// Hrefs are relative to the ACBF document inside the archive; when that doesn't match, a file name which is
    /// unique in the archive is accepted too. Embedded (#id) and external (zip:, http:) images don't map.
    /// </summary>
    /// <param name="document">The ACBF document</param>
    /// <param name="acbfEntryName">The entry name of the ACBF document in the archive, hrefs are relative to it</param>
    /// <param name="pageNames">The page entry names of the comic, in StripWolf page order</param>
    public static Dictionary<int, IReadOnlyList<AcbfFrame>> MapPages(AcbfDocument document, string acbfEntryName, IReadOnlyList<string> pageNames)
    {
        var resolve = AcbfPages.Resolver(acbfEntryName, pageNames);
        var result = new Dictionary<int, IReadOnlyList<AcbfFrame>>();
        foreach (var page in document.Pages)
        {
            if (resolve(page.ImageHref) is { } pageIndex)
            {
                result.TryAdd(pageIndex, page.Frames);
            }
        }

        return result;
    }
}
