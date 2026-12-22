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
using System.Security.Cryptography;
using StripWolf.Core.Services;
using StripWolf.Formats.Ocr;

namespace StripWolf.Core.TextRecognition;

/// <summary>What the text recognition is doing, for the settings</summary>
public enum TextRecognitionState
{
    /// <summary>Not downloaded</summary>
    NotInstalled,

    Downloading,

    /// <summary>Downloaded and running on this computer</summary>
    Ready,

    /// <summary>The download failed or was not the expected one: nothing is installed</summary>
    DownloadFailed,

    /// <summary>Downloaded, but it does not run on this computer (<see cref="TextRecognitionService.Problem"/>)</summary>
    DoesNotRun
}

/// <summary>
/// The optional text recognition of the desktop app: downloaded when the user switches it on
/// (<see cref="Models.AppSettings.ReadImprintPages"/>), deleted when they switch it off. Every file is checked against the hash in
/// <see cref="TextRecognitionDownload"/> before anything is installed, so nothing but the files this version of the app was built for
/// is ever loaded.
/// </summary>
public sealed class TextRecognitionService : IDisposable
{
    private readonly ITextRecognizer _recognizer;
    private readonly TextRecognitionDownload _download;
    private readonly string _system;
    private readonly string _root;
    private readonly HttpClient _http;
    private readonly SemaphoreSlim _change = new(1, 1);
    private CancellationTokenSource? _downloading;

    /// <summary><see cref="State"/> or <see cref="Progress"/> changed (on any thread)</summary>
    public event EventHandler? Changed;

    public TextRecognitionService(ITextRecognizer recognizer)
        : this(recognizer, TextRecognitionDownload.Current, TextRecognitionDownload.CurrentSystem, AppPaths.DefaultAppDataDirectory, new HttpClientHandler())
    {
    }

    /// <summary>With another download, folder and connection (the tests)</summary>
    internal TextRecognitionService(ITextRecognizer recognizer, TextRecognitionDownload download, string system, string appDataDirectory, HttpMessageHandler handler)
    {
        _recognizer = recognizer;
        _download = download;
        _system = system;
        _root = Path.Combine(appDataDirectory, "text-recognition");
        _http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("StripWolf");
    }

    /// <summary>This build of the app has it, and there is a download for this system</summary>
    public bool IsSupported => _recognizer.IsSupported && _download.Systems.ContainsKey(_system);

    public TextRecognitionState State { get; private set; }

    /// <summary>How much of the download has arrived, 0 to 1</summary>
    public double Progress { get; private set; }

    /// <summary>Why it does not run here</summary>
    public string? Problem { get; private set; }

    /// <summary>What it takes on the disk, in bytes</summary>
    public long InstalledSize => IsSupported ? _download.Files(_system).Sum(file => file.Size) : 0;

    // a folder per download: a new version of the app may need another one, and the loaded library of the old one cannot be replaced
    private string Folder => Path.Combine(_root, _download.Tag);

    private bool IsInstalled => _download.Files(_system).All(file => new FileInfo(Path.Combine(Folder, file.Name)) is { Exists: true } info && info.Length == file.Size);

    /// <summary>
    /// Brings the text recognition in line with the setting: downloads what is missing, or deletes everything. True when it is ready.
    /// Called when the app starts and when the setting changes; switching off stops a running download.
    /// </summary>
    public async Task<bool> ApplyAsync(bool enabled)
    {
        if (!IsSupported)
        {
            return false;
        }
        if (!enabled)
        {
            _downloading?.Cancel();
        }
        await _change.WaitAsync();
        try
        {
            if (!enabled)
            {
                Delete(_root);
                Set(TextRecognitionState.NotInstalled);
                return false;
            }
            if (!IsInstalled)
            {
                using var cancellation = _downloading = new CancellationTokenSource();
                try
                {
                    await InstallAsync(cancellation.Token);
                }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
                {
                    Set(TextRecognitionState.NotInstalled);
                    return false;
                }
                catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or UnauthorizedAccessException or OperationCanceledException)
                {
                    Logger.Warning($"The text recognition could not be downloaded: {ex.Message}");
                    Set(TextRecognitionState.DownloadFailed);
                    return false;
                }
                finally
                {
                    _downloading = null;
                }
            }
            DeleteOldDownloads();
            Problem = await Task.Run(() => _recognizer.Prepare(Path.Combine(Folder, _download.Systems[_system].Library.Name)));
            if (Problem is not null)
            {
                Logger.Warning($"The text recognition does not run here: {Problem}");
            }
            Set(Problem is null ? TextRecognitionState.Ready : TextRecognitionState.DoesNotRun);
            return Problem is null;
        }
        finally
        {
            _change.Release();
        }
    }

    /// <summary>Loads the models (<see cref="TextRecognitionState.Ready"/> only); dispose the reader to unload them</summary>
    /// <exception cref="InvalidDataException">A model could not be loaded.</exception>
    // by default at most a quarter of the processors: the search runs in the background while someone reads
    public ITextReader Load() => Load(Math.Clamp(Environment.ProcessorCount / 4, 1, 4), ITextReader.MaxDetectionSide);

    /// <summary>As <see cref="Load()"/>, for a search with limits of its own</summary>
    /// <param name="threads">The threads one page may use</param>
    /// <param name="detectionSide">The longer side of a page as the detection model sees it</param>
    /// <exception cref="InvalidDataException">A model could not be loaded.</exception>
    public ITextReader Load(int threads, int detectionSide) =>
        _recognizer.Load(Path.Combine(Folder, _download.Detection.Name), Path.Combine(Folder, _download.Recognition.Name), threads, detectionSide);

    private async Task InstallAsync(CancellationToken cancellationToken)
    {
        Progress = 0;
        Set(TextRecognitionState.Downloading);
        var files = _download.Files(_system);
        var incoming = Path.Combine(_root, "incoming");
        Delete(incoming);
        Directory.CreateDirectory(incoming);
        try
        {
            var archivePath = Path.Combine(incoming, "download.zip");
            // compressed it is never larger than its files
            await DownloadAsync(_download.Url(_system), archivePath, files.Sum(file => file.Size), cancellationToken);
            var unpacked = Directory.CreateDirectory(Path.Combine(incoming, "files")).FullName;
            await using (var archive = await ZipFile.OpenReadAsync(archivePath, cancellationToken))
            {
                foreach (var file in files)
                {
                    await ExtractAsync(archive, file, unpacked, cancellationToken);
                }
            }
            Delete(Folder);
            Directory.Move(unpacked, Folder);
        }
        finally
        {
            Delete(incoming);
        }
    }

    private async Task DownloadAsync(string url, string path, long maxSize, CancellationToken cancellationToken)
    {
        using var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();
        var size = response.Content.Headers.ContentLength;
        await using var source = await response.Content.ReadAsStreamAsync(cancellationToken);
        await using var target = File.Create(path);
        var buffer = new byte[81920];
        long done = 0;
        while (true)
        {
            // a connection that stands still for a minute is given up
            using var stalled = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            stalled.CancelAfter(TimeSpan.FromMinutes(1));
            var read = await source.ReadAsync(buffer, stalled.Token);
            if (read == 0)
            {
                return;
            }
            done += read;
            if (done > maxSize)
            {
                throw new InvalidDataException("The download is larger than expected");
            }
            await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
            if (size > 0 && (double)done / size.Value is var progress && (progress - Progress >= 0.01 || done == size))
            {
                Progress = Math.Min(1, progress);
                Changed?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    /// <summary>Unpacks one expected file and checks its size and hash; the archive's other entries and their paths are ignored</summary>
    private static async Task ExtractAsync(ZipArchive archive, TextRecognitionFile file, string folder, CancellationToken cancellationToken)
    {
        if (archive.GetEntry(file.Name) is not { } entry || entry.Length != file.Size)
        {
            throw new InvalidDataException($"The download has no {file.Name} of the expected size");
        }
        var path = Path.Combine(folder, file.Name);
        await using (var source = await entry.OpenAsync(cancellationToken))
        await using (var target = File.Create(path))
        {
            await source.CopyToAsync(target, cancellationToken);
        }
        await using var written = File.OpenRead(path);
        var hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(written, cancellationToken));
        if (hash != file.Sha256)
        {
            throw new InvalidDataException($"{file.Name} of the download is not the expected file");
        }
    }

    private void DeleteOldDownloads()
    {
        foreach (var folder in Directory.EnumerateDirectories(_root).Where(folder => folder != Folder).ToList())
        {
            Delete(folder);
        }
    }

    private static void Delete(string folder)
    {
        try
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Windows keeps a loaded library locked until the app ends: the next start deletes the rest
            Logger.Info($"{folder} is still in use, deleted at the next start: {ex.Message}");
        }
    }

    private void Set(TextRecognitionState state)
    {
        State = state;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        _http.Dispose();
        _change.Dispose();
    }
}
