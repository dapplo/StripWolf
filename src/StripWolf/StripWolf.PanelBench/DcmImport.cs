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
using System.Text.Json;
using OpenCvSharp;

namespace StripWolf.PanelBench;

/// <summary>
/// Creates label files from the DCM772 dataset (public domain golden age comics from the Digital Comic Museum, panel
/// annotations by Nguyen, Rigaud and Burie, "Digital Comics Image Indexing Based on Deep Learning", J. Imaging 2018,
/// https://gitlab.univ-lr.fr/crigau02/dcm-dataset). The dataset has no images, the comics are downloaded from the
/// Digital Comic Museum. Per image the annotation is a text file with lines "class x1 y1 x2 y2" in pixels, class 8 is a
/// panel. The panels are in no particular order, they are put in reading order row by row.
/// </summary>
public static class DcmImport
{
    private const string PanelClass = "8";

    /// <param name="annotationsFolder">The annotation folder of the dataset (one folder per comic, one .txt per page)</param>
    /// <param name="comicsFolder">The downloaded comics (.cbz/.cbr), a label file is written next to each</param>
    /// <param name="overwrite">Replace existing label files</param>
    public static int Run(string annotationsFolder, string comicsFolder, bool overwrite)
    {
        // Page name (normalized, see Key) to annotation file, per comic folder of the dataset
        var albums = Directory.EnumerateDirectories(annotationsFolder, "*", SearchOption.AllDirectories)
            .Select(folder => (Folder: folder, Pages: Directory.EnumerateFiles(folder, "*.txt")
                .ToDictionary(file => Key(file), StringComparer.OrdinalIgnoreCase)))
            .Where(album => album.Pages.Count > 0)
            .ToList();
        Console.WriteLine($"{albums.Count} annotated comics in {annotationsFolder}");

        var comics = Directory.EnumerateFiles(comicsFolder)
            .Where(path => ComicArchive.SupportedExtensions.Contains(Path.GetExtension(path).ToLowerInvariant()))
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToList();
        foreach (var comicPath in comics)
        {
            var labelPath = LabelFile.PathFor(comicPath);
            if (File.Exists(labelPath) && !overwrite)
            {
                Console.WriteLine($"- {Path.GetFileName(comicPath)}: has labels, skipped (--overwrite replaces them)");
                continue;
            }

            var pages = ComicArchive.ReadPages(comicPath);
            var pageNames = pages.Select(page => Key(page.Name)).ToList();
            // Page names like "scan01" are used by several comics: the dataset folder named like the comic, else the one
            // with the most matching pages
            var comicKey = Key(comicPath);
            var album = albums.FirstOrDefault(candidate => string.Equals(Key(candidate.Folder), comicKey, StringComparison.OrdinalIgnoreCase));
            if (album.Pages is null || pageNames.Count(album.Pages.ContainsKey) == 0)
            {
                album = albums.MaxBy(candidate => pageNames.Count(candidate.Pages.ContainsKey));
            }

            if (album.Pages is null || pageNames.Count(album.Pages.ContainsKey) == 0)
            {
                Console.WriteLine($"- {Path.GetFileName(comicPath)}: no annotated pages found");
                continue;
            }

            var labels = new LabelFile { Comic = Path.GetFileName(comicPath) };
            int reviewed = 0;
            int withoutPanels = 0;
            foreach (var page in pages)
            {
                var label = new PageLabel { Name = page.Name };
                if (album.Pages.TryGetValue(Key(page.Name), out var annotation))
                {
                    var panels = ReadPanels(annotation, page.Data);
                    // Covers, text pages and ads have no panel annotations, they aren't splash pages: not scored
                    if (panels.Count > 0)
                    {
                        label.Panels = panels;
                        label.Reviewed = true;
                        reviewed++;
                    }
                    else
                    {
                        withoutPanels++;
                    }
                }

                labels.Pages.Add(label);
            }

            File.WriteAllText(labelPath, JsonSerializer.Serialize(labels, LabelFile.JsonOptions));
            Console.WriteLine($"- {Path.GetFileName(comicPath)}: {pages.Count} pages, {reviewed} labelled from {Path.GetFileName(album.Folder)}, " +
                              $"{withoutPanels} annotated without panels (not scored)");
        }

        return 0;
    }

    /// <summary>
    /// The file or folder name without extension, letters and digits only: the downloaded pages are sometimes named a
    /// little differently than the annotations (e.g. "no.5" and "no5").
    /// </summary>
    private static string Key(string path)
    {
        var name = Path.GetFileName(path.TrimEnd('/', '\\'));
        if (Path.HasExtension(name) && !Directory.Exists(path))
        {
            name = Path.GetFileNameWithoutExtension(name);
        }

        return new string(name.Where(char.IsLetterOrDigit).ToArray());
    }

    private static List<Box> ReadPanels(string annotationFile, byte[] imageData)
    {
        using var image = Cv2.ImDecode(imageData, ImreadModes.Unchanged);
        if (image.Empty())
        {
            return [];
        }

        double width = image.Cols;
        double height = image.Rows;
        var boxes = new List<Box>();
        foreach (var line in File.ReadLines(annotationFile))
        {
            var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 5 || parts[0] != PanelClass)
            {
                continue;
            }

            var values = parts.Skip(1).Take(4).Select(value => double.Parse(value, CultureInfo.InvariantCulture)).ToArray();
            double x1 = Math.Clamp(Math.Min(values[0], values[2]) / width, 0, 1);
            double y1 = Math.Clamp(Math.Min(values[1], values[3]) / height, 0, 1);
            double x2 = Math.Clamp(Math.Max(values[0], values[2]) / width, 0, 1);
            double y2 = Math.Clamp(Math.Max(values[1], values[3]) / height, 0, 1);
            if (x2 > x1 && y2 > y1)
            {
                boxes.Add(new Box(x1, y1, x2 - x1, y2 - y1));
            }
        }

        return ReadingOrder(boxes);
    }

    /// <summary>
    /// Row by row (a row starts with the highest panel and takes the panels starting above its middle), left to right.
    /// </summary>
    private static List<Box> ReadingOrder(List<Box> boxes)
    {
        var rows = new List<List<Box>>();
        foreach (var box in boxes.OrderBy(box => box.Y))
        {
            if (rows.Count > 0 && box.Y < rows[^1][0].Y + rows[^1][0].H * 0.5)
            {
                rows[^1].Add(box);
            }
            else
            {
                rows.Add([box]);
            }
        }

        return rows.SelectMany(row => row.OrderBy(box => box.X)).ToList();
    }
}
