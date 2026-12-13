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


using System.IO.Compression;
using StripWolf.Core.Services;

namespace StripWolf.PanelBench;

/// <summary>
/// Writes a copy of every labelled comic as CBZ with an ACBF document (*.acbf) holding the reviewed labels as frames.
/// Opened in StripWolf, guided reading then uses the labels instead of the detection, which tests the ACBF support on
/// real comics. The copies contain the comic, so they stay with the comics (never commit private ones).
/// </summary>
public static class AcbfExport
{
    /// <param name="comicsFolder">The comics (.cbz/.cbr) with their "&lt;comic&gt;.panels.json"</param>
    /// <param name="editorRoot">The bench output folder, labels saved by the label editor are looked up there too</param>
    /// <param name="outputFolder">Where the CBZ copies are written</param>
    /// <param name="overwrite">Replace existing copies</param>
    public static int Run(string comicsFolder, string editorRoot, string outputFolder, bool overwrite)
    {
        Directory.CreateDirectory(outputFolder);
        var comics = Directory.EnumerateFiles(comicsFolder)
            .Where(path => ComicArchive.SupportedExtensions.Contains(Path.GetExtension(path).ToLowerInvariant()))
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToList();

        int written = 0;
        foreach (var comicPath in comics)
        {
            var comicName = Path.GetFileName(comicPath);
            var stem = Path.GetFileNameWithoutExtension(comicPath);
            var labels = LabelFile.TryLoad(comicPath, Path.Combine(editorRoot, SafeName(stem)));
            var reviewed = labels?.Pages.Where(page => page.Reviewed).ToDictionary(page => page.Name) ?? [];
            if (reviewed.Count == 0)
            {
                Console.WriteLine($"- {comicName}: no reviewed labels, skipped");
                continue;
            }

            var targetPath = Path.Combine(outputFolder, stem + ".cbz");
            if (File.Exists(targetPath) && !overwrite)
            {
                Console.WriteLine($"- {comicName}: {targetPath} exists, skipped (--overwrite replaces it)");
                continue;
            }

            var pages = ComicArchive.ReadPages(comicPath);
            var document = CreateDocument(pages, reviewed);
            WriteCbz(targetPath, stem + ".acbf", pages, document, labels?.Comic is { Length: > 0 } title ? Path.GetFileNameWithoutExtension(title) : stem);
            written++;
            Console.WriteLine($"- {comicName}: {targetPath}, frames for {reviewed.Keys.Count(name => pages.Any(page => page.Name == name))} of {pages.Count} pages");
        }

        Console.WriteLine($"{written} comic(s) with ACBF written to {outputFolder}");
        return 0;
    }

    /// <summary>
    /// The ACBF pages: the first page is the cover (with frames if reviewed), then every other reviewed page.
    /// Pages without reviewed labels are left out, so StripWolf detects their panels (a listed page without frames
    /// would be shown as one panel).
    /// </summary>
    public static IReadOnlyList<AcbfPage> CreateDocument(IReadOnlyList<ComicPage> pages, IReadOnlyDictionary<string, PageLabel> reviewed)
    {
        var acbfPages = new List<AcbfPage>();
        for (int index = 0; index < pages.Count; index++)
        {
            var page = pages[index];
            bool hasLabel = reviewed.TryGetValue(page.Name, out var label);
            if (index > 0 && !hasLabel)
            {
                continue;
            }

            var frames = new List<AcbfFrame>();
            if (label is not null)
            {
                var size = SixLabors.ImageSharp.Image.Identify(page.Data.AsSpan());
                frames.AddRange(label.Panels.Select(box => AcbfService.FrameFromBox(box.X, box.Y, box.W, box.H, size.Width, size.Height)));
            }

            acbfPages.Add(new AcbfPage(page.Name, frames));
        }

        return acbfPages;
    }

    private static void WriteCbz(string targetPath, string acbfName, IReadOnlyList<ComicPage> pages, IReadOnlyList<AcbfPage> document, string title)
    {
        var temporaryPath = targetPath + ".tmp";
        using (var archive = ZipFile.Open(temporaryPath, ZipArchiveMode.Create))
        {
            foreach (var page in pages)
            {
                // Images are compressed already
                var entry = archive.CreateEntry(page.Name, CompressionLevel.NoCompression);
                using var entryStream = entry.Open();
                entryStream.Write(page.Data);
            }

            var acbfEntry = archive.CreateEntry(acbfName, CompressionLevel.Optimal);
            using var acbfStream = acbfEntry.Open();
            AcbfService.Write(acbfStream, document, title);
        }

        File.Move(temporaryPath, targetPath, overwrite: true);
    }

    private static string SafeName(string name) =>
        string.Concat(name.Select(character => Path.GetInvalidFileNameChars().Contains(character) ? '_' : character));
}
