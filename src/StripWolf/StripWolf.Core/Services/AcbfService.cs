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
using System.Xml;
using System.Xml.Linq;
using StripWolf.Core.Models;

namespace StripWolf.Core.Services;

/// <summary>
/// One page of an ACBF document: the image it shows and its frames (panels) in reading order.
/// </summary>
/// <param name="ImageHref">The href of the page image, relative to the ACBF document (or #id for an embedded binary)</param>
/// <param name="Frames">The frames in reading order, each a polygon in pixel coordinates of the image</param>
public sealed record AcbfPage(string ImageHref, IReadOnlyList<AcbfFrame> Frames);

/// <summary>
/// A frame (panel) of an ACBF page: a polygon in pixel coordinates of the page image.
/// </summary>
public sealed record AcbfFrame(IReadOnlyList<(double X, double Y)> Points)
{
    public double MinX => Points.Min(p => p.X);
    public double MinY => Points.Min(p => p.Y);
    public double MaxX => Points.Max(p => p.X);
    public double MaxY => Points.Max(p => p.Y);
}

/// <summary>
/// The parts of an ACBF document StripWolf uses: the pages (cover page first) with their frames.
/// </summary>
public sealed record AcbfDocument(IReadOnlyList<AcbfPage> Pages)
{
    /// <summary>
    /// True when at least one page has frames, an ACBF document without any is only metadata.
    /// </summary>
    public bool HasFrames => Pages.Any(page => page.Frames.Count > 0);
}

/// <summary>
/// Reads ACBF (Advanced Comic Book Format, https://acbf.fandom.com/wiki/Specifications) documents.
/// ACBF describes every page with its frames (panels) in reading order, which StripWolf uses for guided reading
/// instead of detecting the panels.
/// Elements are matched by local name, so ACBF 1.0 and 1.1 (different namespaces) are both read.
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
        try
        {
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                IgnoreComments = true,
                IgnoreWhitespace = true
            };
            using var reader = XmlReader.Create(stream, settings);
            var document = XDocument.Load(reader);
            return Read(document);
        }
        catch (Exception ex) when (ex is XmlException or InvalidOperationException)
        {
            Logger.Warning($"AcbfService: could not read the ACBF document: {ex.Message}");
            return null;
        }
    }

    private static AcbfDocument? Read(XDocument document)
    {
        var root = document.Root;
        if (root is null || !root.Name.LocalName.Equals("ACBF", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var pages = new List<AcbfPage>();

        // The cover page is the first page of the comic, it's defined in meta-data/book-info and can have frames too
        var coverPage = Child(Child(Child(root, "meta-data"), "book-info"), "coverpage");
        if (coverPage is not null && ReadPage(coverPage) is { } cover)
        {
            pages.Add(cover);
        }

        var body = Child(root, "body");
        if (body is not null)
        {
            foreach (var pageElement in body.Elements().Where(e => e.Name.LocalName == "page"))
            {
                if (ReadPage(pageElement) is { } page)
                {
                    pages.Add(page);
                }
            }
        }

        return new AcbfDocument(pages);
    }

    private static AcbfPage? ReadPage(XElement pageElement)
    {
        // A page has one background image (the cover page may list more, the first one is the cover)
        var href = pageElement.Elements()
            .Where(e => e.Name.LocalName == "image")
            .Select(GetHref)
            .FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));
        if (href is null)
        {
            return null;
        }

        var frames = pageElement.Elements()
            .Where(e => e.Name.LocalName == "frame")
            .Select(e => ParsePoints((string?)e.Attribute("points")))
            .Where(points => points.Count >= 2)
            .Select(points => new AcbfFrame(points))
            .ToList();

        return new AcbfPage(href.Trim(), frames);
    }

    /// <summary>
    /// The href of an image, ACBF uses a plain href attribute, but some tools write xlink:href
    /// </summary>
    private static string? GetHref(XElement image)
    {
        return image.Attributes().FirstOrDefault(a => a.Name.LocalName == "href")?.Value;
    }

    private static XElement? Child(XElement? parent, string localName)
    {
        return parent?.Elements().FirstOrDefault(e => e.Name.LocalName == localName);
    }

    /// <summary>
    /// The namespace of ACBF 1.1, used when writing
    /// </summary>
    public const string Namespace11 = "http://www.acbf.info/xml/acbf/1.1";

    /// <summary>
    /// Writes a minimal ACBF 1.1 document with the pages and their frames: the first page is the cover page, the
    /// others form the body. The required metadata (author, genre) is filled with placeholders.
    /// </summary>
    /// <param name="stream">The stream to write to, UTF-8</param>
    /// <param name="document">The pages, the first one is the cover</param>
    /// <param name="title">The book title, optional</param>
    public static void Write(Stream stream, AcbfDocument document, string? title = null)
    {
        if (document.Pages.Count == 0)
        {
            throw new ArgumentException("An ACBF document needs at least a cover page", nameof(document));
        }

        var settings = new XmlWriterSettings { Indent = true, Encoding = new System.Text.UTF8Encoding(false) };
        using var writer = XmlWriter.Create(stream, settings);
        writer.WriteStartDocument();
        writer.WriteStartElement("ACBF", Namespace11);
        writer.WriteStartElement("meta-data", Namespace11);
        writer.WriteStartElement("book-info", Namespace11);
        writer.WriteStartElement("author", Namespace11);
        writer.WriteElementString("nickname", Namespace11, "Unknown");
        writer.WriteEndElement();
        if (!string.IsNullOrWhiteSpace(title))
        {
            writer.WriteElementString("book-title", Namespace11, title);
        }

        writer.WriteElementString("genre", Namespace11, "other");
        writer.WriteStartElement("coverpage", Namespace11);
        WritePageContent(writer, document.Pages[0]);
        writer.WriteEndElement();
        writer.WriteEndElement(); // book-info
        writer.WriteStartElement("document-info", Namespace11);
        writer.WriteStartElement("author", Namespace11);
        writer.WriteElementString("nickname", Namespace11, "StripWolf");
        writer.WriteEndElement();
        writer.WriteEndElement(); // document-info
        writer.WriteEndElement(); // meta-data

        writer.WriteStartElement("body", Namespace11);
        foreach (var page in document.Pages.Skip(1))
        {
            writer.WriteStartElement("page", Namespace11);
            WritePageContent(writer, page);
            writer.WriteEndElement();
        }

        writer.WriteEndElement(); // body
        writer.WriteEndElement(); // ACBF
        writer.WriteEndDocument();
    }

    private static void WritePageContent(XmlWriter writer, AcbfPage page)
    {
        writer.WriteStartElement("image", Namespace11);
        writer.WriteAttributeString("href", page.ImageHref);
        writer.WriteEndElement();
        foreach (var frame in page.Frames)
        {
            writer.WriteStartElement("frame", Namespace11);
            writer.WriteAttributeString("points", string.Join(' ', frame.Points.Select(point =>
                string.Create(CultureInfo.InvariantCulture, $"{Math.Round(point.X):0},{Math.Round(point.Y):0}"))));
            writer.WriteEndElement();
        }
    }

    /// <summary>
    /// A rectangular frame from a panel normalized to 0-1 (like <see cref="ComicPanel"/>), in pixels of the image
    /// </summary>
    public static AcbfFrame FrameFromBox(double x, double y, double width, double height, int imageWidth, int imageHeight)
    {
        double left = x * imageWidth, top = y * imageHeight;
        double right = (x + width) * imageWidth, bottom = (y + height) * imageHeight;
        return new AcbfFrame([(left, top), (right, top), (right, bottom), (left, bottom)]);
    }

    /// <summary>
    /// Parses the points attribute of a frame: "x1,y1 x2,y2 ...", in pixels of the page image. Malformed points are skipped.
    /// </summary>
    public static List<(double X, double Y)> ParsePoints(string? points)
    {
        var result = new List<(double X, double Y)>();
        if (string.IsNullOrWhiteSpace(points))
        {
            return result;
        }

        foreach (var pair in points.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = pair.Split(',');
            if (parts.Length == 2 &&
                double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var x) &&
                double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var y))
            {
                result.Add((x, y));
            }
        }

        return result;
    }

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
        var byPath = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var byFileName = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var duplicateFileNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < pageNames.Count; index++)
        {
            byPath.TryAdd(NormalizePath(pageNames[index]), index);
            var fileName = Path.GetFileName(NormalizePath(pageNames[index]));
            if (!byFileName.TryAdd(fileName, index))
            {
                duplicateFileNames.Add(fileName);
            }
        }

        var acbfDirectory = Path.GetDirectoryName(NormalizePath(acbfEntryName))?.Replace('\\', '/') ?? string.Empty;
        var result = new Dictionary<int, IReadOnlyList<AcbfFrame>>();
        foreach (var page in document.Pages)
        {
            var href = page.ImageHref;
            if (href.StartsWith('#') || href.Contains(':'))
            {
                continue;
            }

            href = NormalizePath(Uri.UnescapeDataString(href));
            var relativeToAcbf = NormalizePath(string.IsNullOrEmpty(acbfDirectory) ? href : $"{acbfDirectory}/{href}");
            if (!byPath.TryGetValue(relativeToAcbf, out var pageIndex) && !byPath.TryGetValue(href, out pageIndex))
            {
                var fileName = Path.GetFileName(href);
                if (duplicateFileNames.Contains(fileName) || !byFileName.TryGetValue(fileName, out pageIndex))
                {
                    continue;
                }
            }

            result.TryAdd(pageIndex, page.Frames);
        }

        return result;
    }

    /// <summary>
    /// Normalizes an archive path: forward slashes, no leading slash, "." and ".." resolved
    /// </summary>
    private static string NormalizePath(string path)
    {
        var parts = new List<string>();
        foreach (var part in path.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (part == ".")
            {
                continue;
            }

            if (part == "..")
            {
                if (parts.Count > 0)
                {
                    parts.RemoveAt(parts.Count - 1);
                }

                continue;
            }

            parts.Add(part);
        }

        return string.Join('/', parts);
    }
}
