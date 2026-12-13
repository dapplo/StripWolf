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
using StripWolf.Core.Models;
using FormatsEpubReader = StripWolf.Formats.Epub.EpubReader;
using EpubException = StripWolf.Formats.Epub.EpubException;

namespace StripWolf.Core.Services;

/// <summary>
/// The fast path for picture-book EPUBs (comics: every spine document shows one image): the shared Dapplo.StripWolf.Formats package
/// recognizes them (the same check the server uses) and their page images are copied into a CBZ as they are. No WebView, no
/// rendering, no re-encoding: much faster, and the pages keep their full quality. Text EPUBs are left to the WebView converter.
/// </summary>
public static class PictureEpubConverter
{
    /// <summary>
    /// Converts the EPUB to <paramref name="cbzPath"/> when it is a picture book; null (and nothing written) when it is not, or
    /// when it cannot be read as one (the WebView converter then gets its turn)
    /// </summary>
    public static ComicImportData? TryConvert(string epubPath, string cbzPath, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        using var stream = new FileStream(epubPath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.RandomAccess);
        ZipArchive zip;
        try
        {
            zip = new ZipArchive(stream, ZipArchiveMode.Read);
        }
        catch (InvalidDataException)
        {
            return null;
        }

        using (zip)
        {
            StripWolf.Formats.Epub.EpubPackage package;
            try
            {
                package = FormatsEpubReader.Read(zip, cancellationToken: cancellationToken);
            }
            catch (Exception ex) when (ex is EpubException or InvalidDataException)
            {
                Logger.Warning($"PictureEpubConverter: {Path.GetFileName(epubPath)} is not a readable EPUB package: {ex.Message}");
                return null;
            }

            // The shared check also calls a book a comic when a few pages are text; copying only the images would lose
            // those pages, so the fast path is taken only when every spine document is one image.
            if (!package.IsComic || package.PageEntries.Count == 0 || package.PageEntries.Count != package.SpineDocuments)
            {
                return null;
            }

            var comicInfo = ComicInfoXmlService.ToApp(FormatsEpubReader.ToComicInfo(package.Metadata));
            comicInfo.PageCount = package.PageEntries.Count;
            comicInfo.Notes = "Converted from a picture-book EPUB: the page images are the originals.";

            Stream? cover = null;
            try
            {
                using (var archive = ZipFile.Open(cbzPath, ZipArchiveMode.Create))
                {
                    for (var index = 0; index < package.PageEntries.Count; index++)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var source = zip.GetEntry(package.PageEntries[index])!;
                        var extension = Path.GetExtension(source.Name).ToLowerInvariant();
                        // Images are compressed already
                        var target = archive.CreateEntry($"{index + 1:0000}{(extension.Length is > 1 and <= 5 ? extension : ".img")}", CompressionLevel.NoCompression);
                        using (var input = source.Open())
                        using (var output = target.Open())
                        {
                            input.CopyTo(output);
                        }

                        progress?.Report((index + 1d) / package.PageEntries.Count);
                    }

                    var infoEntry = archive.CreateEntry("ComicInfo.xml", CompressionLevel.Optimal);
                    using (var infoStream = infoEntry.Open())
                    {
                        ComicInfoXmlService.Write(infoStream, comicInfo);
                    }
                }

                // The cover the EPUB names, otherwise its first page
                var coverEntry = zip.GetEntry(package.CoverEntry ?? package.PageEntries[0]) ?? zip.GetEntry(package.PageEntries[0])!;
                cover = RecyclableStreamManagerProvider.Manager.GetStream(nameof(PictureEpubConverter));
                using (var coverInput = coverEntry.Open())
                {
                    coverInput.CopyTo(cover);
                }

                cover.Position = 0;
                return new ComicImportData
                {
                    FilePath = cbzPath,
                    Format = ComicFormat.Cbz,
                    ComicInfo = comicInfo,
                    PageCount = package.PageEntries.Count,
                    FileSize = new FileInfo(cbzPath).Length,
                    CoverImageStream = cover
                };
            }
            catch
            {
                cover?.Dispose();
                try
                {
                    File.Delete(cbzPath);
                }
                catch (IOException)
                {
                }

                throw;
            }
        }
    }
}
