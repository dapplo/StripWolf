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
using System.IO.Compression;
using System.Text.Json;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.PixelFormats;
using StripWolf.Core.Data;
using StripWolf.Core.Models;
using StripWolf.Core.Services;

namespace StripWolf.Core.Editing;

/// <summary>
/// An opened comic in the editor: a directory with the extracted source pages and the edit project (project.json).
/// The project is saved after every change, so an editor session can be resumed after closing the app.
/// </summary>
public sealed class EditorWorkspace
{
    public const string ProjectFileName = "project.json";
    public const string SourcesDirectoryName = "sources";

    public EditorWorkspace(string directoryPath, ComicEditProject project)
    {
        DirectoryPath = directoryPath;
        Project = project;
        Editor = new ComicEditor(project);
    }

    public string DirectoryPath { get; }

    public ComicEditProject Project { get; }

    public ComicEditor Editor { get; }

    public string SourceFilePath(int sourceIndex) =>
        Path.Combine(DirectoryPath, SourcesDirectoryName, Project.SourceFiles[sourceIndex]);

    /// <summary>
    /// Decodes a source page, optionally reduced to about the given size (for previews)
    /// </summary>
    public Image<Rgba32> LoadSource(int sourceIndex, int? maxSize = null)
    {
        var options = new DecoderOptions();
        if (maxSize is { } size)
        {
            options = new DecoderOptions { TargetSize = new Size(size, size) };
        }

        return Image.Load<Rgba32>(options, SourceFilePath(sourceIndex));
    }

    /// <summary>
    /// Renders a page as it is saved, optionally fitted into a size (for previews)
    /// </summary>
    public Image<Rgba32> RenderPage(int pageIndex, (int Width, int Height)? fit = null)
    {
        int? decodeSize = fit is { } target ? Math.Max(target.Width, target.Height) : null;
        return PageRenderer.Render(Editor, Project.Pages[pageIndex], source => LoadSource(source, decodeSize), fit);
    }

    /// <summary>
    /// Writes project.json (atomically)
    /// </summary>
    public void Save()
    {
        var path = Path.Combine(DirectoryPath, ProjectFileName);
        var temporaryPath = path + ".tmp";
        File.WriteAllText(temporaryPath, JsonSerializer.Serialize(Project, StripWolfJsonContext.Default.ComicEditProject));
        File.Move(temporaryPath, path, overwrite: true);
    }

    public DateTime LastChanged => File.GetLastWriteTime(Path.Combine(DirectoryPath, ProjectFileName));
}

/// <summary>
/// Opens comics of every supported format for editing and saves the result as a new CBZ with ComicInfo.xml and the
/// reviewed panels as ACBF document. The original comic is never changed.
/// </summary>
public sealed class ComicEditorService
{
    private readonly ComicReaderService _comicReaderService;
    private readonly ComicConverterService _comicConverterService;
    private readonly PdfToCbzConverterService _pdfConverterService;
    private readonly EpubToCbzConverterService _epubConverterService;
    private readonly ComicDetailsService? _detailsService;

    public ComicEditorService(
        ComicReaderService comicReaderService,
        ComicConverterService comicConverterService,
        PdfToCbzConverterService pdfConverterService,
        EpubToCbzConverterService epubConverterService,
        ComicDetailsService detailsService)
        : this(comicReaderService, comicConverterService, pdfConverterService, epubConverterService, AppPaths.DefaultAppDataDirectory, detailsService)
    {
    }

    public ComicEditorService(
        ComicReaderService comicReaderService,
        ComicConverterService comicConverterService,
        PdfToCbzConverterService pdfConverterService,
        EpubToCbzConverterService epubConverterService,
        string appDataDirectory,
        ComicDetailsService? detailsService = null)
    {
        _detailsService = detailsService;
        _comicReaderService = comicReaderService;
        _comicConverterService = comicConverterService;
        _pdfConverterService = pdfConverterService;
        _epubConverterService = epubConverterService;
        WorkspacesDirectory = Path.Combine(appDataDirectory, "editor");
        OutputDirectory = Path.Combine(appDataDirectory, "editor-output");
        DownloadsDirectory = Path.Combine(appDataDirectory, "editor-downloads");
    }

    /// <summary>
    /// Where comics from Komga are downloaded to be edited, they are removed with their editor session
    /// </summary>
    public string DownloadsDirectory { get; }

    /// <summary>
    /// True for a comic which was downloaded only to be edited
    /// </summary>
    public bool IsEditorDownload(string path) =>
        Path.GetFullPath(path).StartsWith(Path.GetFullPath(DownloadsDirectory) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Where comics are saved first when the chosen file has no file system path (Android, iPad)
    /// </summary>
    public string OutputDirectory { get; }

    /// <summary>
    /// The directory with one sub directory per editor session
    /// </summary>
    public string WorkspacesDirectory { get; }

    #region Open, resume and discard

    /// <summary>
    /// Extracts the pages of a comic into a new workspace and reads its metadata and panels: the ACBF frames inside
    /// the archive (marked as reviewed), or else the labels of "&lt;comic&gt;.panels.json" next to it.
    /// </summary>
    public async Task<EditorWorkspace> OpenAsync(string comicPath, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        var directory = Path.Combine(WorkspacesDirectory, Guid.NewGuid().ToString("N"));
        var sourcesDirectory = Path.Combine(directory, EditorWorkspace.SourcesDirectoryName);
        Directory.CreateDirectory(sourcesDirectory);
        try
        {
            var pageNames = await _comicReaderService.GetPageNamesWithoutCacheAsync(comicPath);
            if (pageNames.Count == 0)
            {
                throw new InvalidDataException("The comic has no pages");
            }

            var project = new ComicEditProject
            {
                SourcePath = Path.GetFullPath(comicPath),
                SourcePageNames = pageNames
            };

            // PDF pages: the embedded page images or a high resolution render, not the reading quality of the reader
            using var pdfSession = ComicReaderService.GetComicFormat(comicPath) == ComicFormat.Pdf
                ? await _pdfConverterService.CreateRenderSessionAsync(comicPath)
                : null;
            for (int index = 0; index < pageNames.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                byte[] data;
                if (pdfSession is not null)
                {
                    using var pageStream = new MemoryStream();
                    await pdfSession.RenderPageOriginalAsync(index, pageStream);
                    data = pageStream.ToArray();
                }
                else
                {
                    data = await _comicReaderService.GetPageWithoutCacheAsync(comicPath, index);
                }

                var (extension, width, height) = Identify(data, pageNames[index]);
                var fileName = (index + 1).ToString("D4", CultureInfo.InvariantCulture) + extension;
                await File.WriteAllBytesAsync(Path.Combine(sourcesDirectory, fileName), data, cancellationToken);
                project.SourceFiles.Add(fileName);
                project.SourceSizes.Add(new PixelSize(width, height));
                project.Pages.Add(EditorPage.FromSource(index));
                progress?.Report((index + 1) / (double)pageNames.Count);
            }

            project.ComicInfo = await ReadComicInfoAsync(comicPath) ?? new ComicInfo { Title = Path.GetFileNameWithoutExtension(comicPath) };
            project.RightToLeft = project.ComicInfo.Manga is Manga.Yes or Manga.YesAndRightToLeft;
            ApplyPageInfo(project);
            if (!await Task.Run(() => LoadAcbfPanels(project), cancellationToken))
            {
                LoadPanelLabels(project, comicPath + ".panels.json");
            }

            // The page list of ComicInfo is written again when saving, from the pages as they are then
            project.ComicInfo.Pages = null;
            var workspace = new EditorWorkspace(directory, project);
            workspace.Save();
            return workspace;
        }
        catch
        {
            TryDeleteDirectory(directory);
            throw;
        }
    }

    /// <summary>
    /// The editor sessions which were not saved or discarded, newest first.
    /// A session which was saved is finished: it is left out, it is normally removed when the editor closes. When that
    /// didn't happen (the app was stopped), it is removed here a day later.
    /// </summary>
    public IReadOnlyList<EditorWorkspace> FindWorkspaces()
    {
        var result = new List<EditorWorkspace>();
        if (!Directory.Exists(WorkspacesDirectory))
        {
            return result;
        }

        foreach (var directory in Directory.EnumerateDirectories(WorkspacesDirectory))
        {
            var workspace = TryLoad(directory);
            if (workspace is null)
            {
                continue;
            }

            if (workspace.Project.IsSaved)
            {
                if (DateTime.Now - workspace.LastChanged > TimeSpan.FromDays(1))
                {
                    Discard(workspace);
                }

                continue;
            }

            result.Add(workspace);
        }

        return result.OrderByDescending(workspace => workspace.LastChanged).ToList();
    }

    public static EditorWorkspace? TryLoad(string directory)
    {
        try
        {
            var path = Path.Combine(directory, EditorWorkspace.ProjectFileName);
            if (!File.Exists(path))
            {
                return null;
            }

            var project = JsonSerializer.Deserialize(File.ReadAllText(path), StripWolfJsonContext.Default.ComicEditProject);
            if (project is null || project.SourceFiles.Count != project.SourceSizes.Count)
            {
                return null;
            }

            return new EditorWorkspace(directory, project);
        }
        catch (Exception ex)
        {
            Logger.Warning($"ComicEditorService: could not load the editor session {directory}: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// Removes an editor session, and the comic when it was downloaded only to be edited (from Komga)
    /// </summary>
    public void Discard(EditorWorkspace workspace, bool keepSource = false)
    {
        TryDeleteDirectory(workspace.DirectoryPath);
        if (!keepSource && IsEditorDownload(workspace.Project.SourcePath))
        {
            TryDeleteDirectory(Path.GetDirectoryName(workspace.Project.SourcePath)!);
        }
    }

    #endregion

    #region Save

    /// <summary>
    /// Saves the edited comic as a new CBZ. Unchanged pages are copied as they are when they fit, other pages are
    /// rendered and encoded. ComicInfo.xml gets the page list, the reviewed panels go into an ACBF document.
    /// </summary>
    /// <param name="workspace">The editor session</param>
    /// <param name="outputPath">The new CBZ, it can't be the original comic</param>
    /// <param name="options">Size, format and quality</param>
    /// <param name="progress">0-1</param>
    /// <param name="cancellationToken">Stops saving, the output is then not created</param>
    public async Task SaveAsync(EditorWorkspace workspace, string outputPath, EditorSaveOptions options, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        var fullOutputPath = Path.GetFullPath(outputPath);
        if (string.Equals(fullOutputPath, Path.GetFullPath(workspace.Project.SourcePath), StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("The original comic is never overwritten, choose another file");
        }

        if (workspace.Project.Pages.Count == 0)
        {
            throw new InvalidOperationException("The comic has no pages");
        }

        Directory.CreateDirectory(Path.GetDirectoryName(fullOutputPath)!);
        var temporaryPath = fullOutputPath + ".partial";
        try
        {
            await Task.Run(() => WriteCbz(workspace, temporaryPath, Path.GetFileNameWithoutExtension(fullOutputPath), options, progress, cancellationToken), cancellationToken);
            File.Move(temporaryPath, fullOutputPath, overwrite: true);
        }
        catch
        {
            try
            {
                File.Delete(temporaryPath);
            }
            catch (IOException)
            {
                // A left over .partial file is harmless
            }

            throw;
        }
    }

    private static void WriteCbz(EditorWorkspace workspace, string path, string name, EditorSaveOptions options, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        var project = workspace.Project;
        var editor = workspace.Editor;
        var pageInfos = new List<ComicPageInfo>();
        var acbfPages = new List<AcbfPage>();
        var anyReviewed = project.Pages.Any(page => page.PanelsReviewed);

        using (var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None))
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create))
        {
            for (int index = 0; index < project.Pages.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var page = project.Pages[index];
                var entryBaseName = (index + 1).ToString("D4", CultureInfo.InvariantCulture);
                var sourceFile = project.SourceFiles[page.Parts[0].SourceIndex];
                var pageSize = editor.PageSize(page);
                var savedSize = options.FitSize(pageSize);
                string entryName;
                long length;

                if (page.IsUnchanged && savedSize == pageSize && options.Format is EditorImageFormat.Keep)
                {
                    // Copied as it is, no quality is lost
                    entryName = entryBaseName + Path.GetExtension(sourceFile);
                    var entry = archive.CreateEntry(entryName, CompressionLevel.NoCompression);
                    using var source = File.OpenRead(workspace.SourceFilePath(page.Parts[0].SourceIndex));
                    using var target = entry.Open();
                    source.CopyTo(target);
                    length = source.Length;
                }
                else
                {
                    var format = PageRenderer.ResolveFormat(options.Format, sourceFile);
                    entryName = entryBaseName + PageRenderer.ExtensionOf(format);
                    using var image = PageRenderer.Render(editor, page, source => workspace.LoadSource(source), options.KeepsSize ? null : (options.MaxWidth!.Value, options.MaxHeight!.Value));
                    savedSize = (image.Width, image.Height);
                    var entry = archive.CreateEntry(entryName, CompressionLevel.NoCompression);
                    using var target = new CountingStream(entry.Open());
                    image.Save(target, PageRenderer.CreateEncoder(format, options.Quality));
                    length = target.Length;
                }

                pageInfos.Add(new ComicPageInfo
                {
                    Image = index,
                    Type = page.Type ?? (index == 0 ? ComicPageType.FrontCover : null),
                    DoublePage = page.Parts.Count > 1 || savedSize.Width > savedSize.Height,
                    ImageWidth = savedSize.Width,
                    ImageHeight = savedSize.Height,
                    ImageSize = length,
                    Bookmark = string.IsNullOrWhiteSpace(page.Bookmark) ? null : page.Bookmark
                });

                // The cover is always the first ACBF page, other pages only when their panels were checked: for the
                // pages without ACBF frames StripWolf detects the panels
                if (anyReviewed && (index == 0 || page.PanelsReviewed))
                {
                    var frames = page.PanelsReviewed
                        ? page.Panels.Select(panel => ToFrame(panel, savedSize)).ToList()
                        : [];
                    acbfPages.Add(new AcbfPage(entryName, frames));
                }

                progress?.Report((index + 1) / (double)(project.Pages.Count + 1));
            }

            var comicInfo = CloneComicInfo(project.ComicInfo);
            comicInfo.PageCount = project.Pages.Count;
            comicInfo.Pages = pageInfos;
            var infoEntry = archive.CreateEntry("ComicInfo.xml", CompressionLevel.Optimal);
            using (var infoStream = infoEntry.Open())
            {
                ComicInfoXmlService.Write(infoStream, comicInfo);
            }

            if (options.WriteAcbf && anyReviewed)
            {
                var acbfEntry = archive.CreateEntry(SafeFileName(name) + ".acbf", CompressionLevel.Optimal);
                using var acbfStream = acbfEntry.Open();
                AcbfService.Write(acbfStream, acbfPages, comicInfo.Title);
            }
        }

        progress?.Report(1);
    }

    private static AcbfFrame ToFrame(EditorPanel panel, (int Width, int Height) size) => panel.IsPolygon
        ? new AcbfFrame(panel.Polygon!.Select(point => new AcbfPoint(point.X * size.Width, point.Y * size.Height)).ToList())
        : AcbfService.FrameFromBox(panel.X, panel.Y, panel.Width, panel.Height, size.Width, size.Height);

    #endregion

    #region Reading metadata and panels

    private async Task<ComicInfo?> ReadComicInfoAsync(string comicPath)
    {
        try
        {
            if (_detailsService is not null && await _detailsService.GetInfoAsync(comicPath) is { } details)
            {
                // a comic of the library: its details as the app shows them, also what its file does not hold
                return details;
            }
            return ComicReaderService.GetComicFormat(comicPath) switch
            {
                ComicFormat.Pdf => await _pdfConverterService.ExtractComicInfoAsync(comicPath),
                ComicFormat.Epub => await _epubConverterService.ExtractComicInfoAsync(comicPath),
                _ => await _comicConverterService.ExtractComicInfoAsync(comicPath)
            };
        }
        catch (Exception ex)
        {
            Logger.Warning($"ComicEditorService: could not read the metadata of {Path.GetFileName(comicPath)}: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// Takes the page types and bookmarks of the ComicInfo page list (by page index)
    /// </summary>
    private static void ApplyPageInfo(ComicEditProject project)
    {
        foreach (var info in project.ComicInfo.Pages ?? [])
        {
            if (info.Image >= 0 && info.Image < project.Pages.Count)
            {
                var page = project.Pages[info.Image];
                page.Type = info.Type;
                page.Bookmark = info.Bookmark;
            }
        }
    }

    /// <summary>
    /// Takes the frames of an ACBF document in the comic as reviewed panels
    /// </summary>
    private static bool LoadAcbfPanels(ComicEditProject project)
    {
        try
        {
            var acbf = ComicPanelDataService.ReadAcbfFromArchive(project.SourcePath);
            if (acbf is null || !acbf.Value.Document.HasFrames)
            {
                return false;
            }

            var pages = AcbfService.MapPages(acbf.Value.Document, acbf.Value.EntryName, project.SourcePageNames);
            foreach (var (pageIndex, frames) in pages)
            {
                var (width, height) = project.SourceSizes[pageIndex].ToTuple();
                var page = project.Pages[pageIndex];
                page.Panels = frames
                    .Where(frame => frame.Points.Count >= 3)
                    .Select(frame => ToPanel(frame, width, height))
                    .Where(panel => panel.Width >= EditorGeometry.MinimumPanelSize && panel.Height >= EditorGeometry.MinimumPanelSize)
                    .ToList();
                page.PanelsReviewed = true;
            }

            return pages.Count > 0;
        }
        catch (Exception ex)
        {
            Logger.Warning($"ComicEditorService: could not read the ACBF frames of {Path.GetFileName(project.SourcePath)}: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// A frame as panel: a rectangle when it is one (4 points on its bounding box), otherwise a polygon
    /// </summary>
    internal static EditorPanel ToPanel(AcbfFrame frame, int width, int height)
    {
        var points = frame.Points
            .Select(point => new PanelPoint(Math.Clamp(point.X / width, 0, 1), Math.Clamp(point.Y / height, 0, 1)))
            .ToList();
        var panel = EditorPanel.FromPolygon(points);
        const double tolerance = 0.002;
        bool isRectangle = points.Count == 4 && points.All(point =>
            (Math.Abs(point.X - panel.X) < tolerance || Math.Abs(point.X - (panel.X + panel.Width)) < tolerance) &&
            (Math.Abs(point.Y - panel.Y) < tolerance || Math.Abs(point.Y - (panel.Y + panel.Height)) < tolerance));
        if (isRectangle)
        {
            panel.Polygon = null;
        }

        return panel;
    }

    /// <summary>
    /// Imports the labels of the panel bench ("&lt;comic&gt;.panels.json": pages with name, reviewed and panels x/y/w/h)
    /// </summary>
    internal static void LoadPanelLabels(ComicEditProject project, string labelPath)
    {
        if (!File.Exists(labelPath))
        {
            return;
        }

        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(labelPath));
            if (!document.RootElement.TryGetProperty("pages", out var pages) || pages.ValueKind != JsonValueKind.Array)
            {
                return;
            }

            var byName = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int index = 0; index < project.SourcePageNames.Count; index++)
            {
                byName.TryAdd(project.SourcePageNames[index], index);
            }

            foreach (var label in pages.EnumerateArray())
            {
                if (!label.TryGetProperty("name", out var nameElement) || nameElement.GetString() is not { } name ||
                    !byName.TryGetValue(name, out var pageIndex) || !label.TryGetProperty("panels", out var panels))
                {
                    continue;
                }

                var page = project.Pages[pageIndex];
                page.Panels = panels.EnumerateArray()
                    .Select(box => EditorPanel.FromRect(box.GetProperty("x").GetDouble(), box.GetProperty("y").GetDouble(),
                        box.GetProperty("w").GetDouble(), box.GetProperty("h").GetDouble()))
                    .ToList();
                page.PanelsReviewed = label.TryGetProperty("reviewed", out var reviewed) && reviewed.ValueKind == JsonValueKind.True;
            }
        }
        catch (Exception ex)
        {
            Logger.Warning($"ComicEditorService: could not read the panel labels {Path.GetFileName(labelPath)}: {ex.Message}");
        }
    }

    #endregion

    #region Helpers

    private static (string Extension, int Width, int Height) Identify(byte[] data, string pageName)
    {
        if (!ImageSize.TryRead(data, out int width, out int height, out string? mediaType))
        {
            throw new InvalidDataException($"The page {pageName} is not an image this editor can read");
        }

        var extension = mediaType switch
        {
            "image/jpeg" => ".jpg",
            "image/png" => ".png",
            "image/webp" => ".webp",
            "image/gif" => ".gif",
            "image/bmp" => ".bmp",
            "image/tiff" => ".tif",
            _ => Path.GetExtension(pageName).ToLowerInvariant()
        };
        return (string.IsNullOrEmpty(extension) ? ".img" : extension, width, height);
    }

    private static ComicInfo CloneComicInfo(ComicInfo comicInfo)
    {
        using var stream = new MemoryStream();
        ComicInfoXmlService.Write(stream, comicInfo);
        stream.Position = 0;
        return ComicInfoXmlService.Read(stream) ?? new ComicInfo();
    }

    private static string SafeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var safe = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
        return string.IsNullOrEmpty(safe) ? "comic" : safe;
    }

    private static void TryDeleteDirectory(string directory)
    {
        try
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
        catch (Exception ex)
        {
            Logger.Warning($"ComicEditorService: could not delete {directory}: {ex.Message}");
        }
    }

    /// <summary>
    /// Counts the bytes written to a (zip entry) stream, which has no length
    /// </summary>
    private sealed class CountingStream(Stream inner) : Stream
    {
        private long _length;

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => _length;
        public override long Position { get => _length; set => throw new NotSupportedException(); }
        public override void Flush() => inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count)
        {
            inner.Write(buffer, offset, count);
            _length += count;
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            inner.Write(buffer);
            _length += buffer.Length;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                inner.Dispose();
            }

            base.Dispose(disposing);
        }
    }

    #endregion
}
