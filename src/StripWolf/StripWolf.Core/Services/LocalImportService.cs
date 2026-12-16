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

using Avalonia.Platform.Storage;
using Avalonia.Threading;
using StripWolf.Core.Data;
using StripWolf.Core.Models;
using StripWolf.Core.Resources;

namespace StripWolf.Core.Services;

/// <summary>
/// Imports local files (file picker, folder import, bookmarked folder scan) one after the other.
/// Every file is stored as an <see cref="ImportJob"/> before the import starts: an import which is interrupted (the app
/// is closed or killed by the OS) continues on the next start, nothing is lost. All files stay in the import list
/// (<see cref="ImportQueueService.PendingImports"/>) with their state until the user clears the finished ones.
/// While files are waiting, <see cref="IBackgroundWorkService"/> keeps the app running (Android foreground service).
/// </summary>
public sealed class LocalImportService
{
    private readonly LibraryService _libraryService;
    private readonly ICloudLibraryService _cloudLibraryService;
    private readonly DatabaseService _databaseService;
    private readonly ImportQueueService _importQueueService;
    private readonly SettingsService _settingsService;
    private readonly IBackgroundWorkService _backgroundWorkService;
    private readonly Func<IStorageProvider?> _storageProvider;
    private readonly Action<Action> _runOnUiThread;
    private readonly Func<Action<double>, IProgress<double>> _createProgress;

    private readonly Lock _lock = new();
    // In the order they were added, the worker takes the first queued one
    private readonly List<Entry> _entries = [];
    private readonly SemaphoreSlim _loadSemaphore = new(1, 1);
    private bool _isLoaded;
    private bool _isWorkerRunning;
    // Progress of the current run for the notification: "12 of 175" of this import, not of everything in the list
    private int _batchDone;
    private int _batchTotal;
    // Files of bookmarked folders, looked up once per worker run when queued jobs are resumed after a restart
    private Dictionary<string, Dictionary<string, IStorageFile>>? _folderFiles;

    private sealed record Entry(ImportJob Job, PendingImport Pending);

    public LocalImportService(
        LibraryService libraryService,
        ICloudLibraryService cloudLibraryService,
        DatabaseService databaseService,
        ImportQueueService importQueueService,
        SettingsService settingsService,
        IBackgroundWorkService backgroundWorkService)
        : this(libraryService, cloudLibraryService, databaseService, importQueueService, settingsService, backgroundWorkService,
            () => App.TopLevel?.StorageProvider, RunOnUiThread, apply => UiProgressThrottle.Create(apply, minIntervalMilliseconds: 125, minDelta: 0.02))
    {
    }

    /// <summary>
    /// For the tests: without a running Avalonia application the UI thread never runs posted work
    /// </summary>
    internal LocalImportService(
        LibraryService libraryService,
        ICloudLibraryService cloudLibraryService,
        DatabaseService databaseService,
        ImportQueueService importQueueService,
        SettingsService settingsService,
        IBackgroundWorkService backgroundWorkService,
        Func<IStorageProvider?> storageProvider,
        Action<Action> runOnUiThread,
        Func<Action<double>, IProgress<double>> createProgress)
    {
        _createProgress = createProgress;
        _libraryService = libraryService;
        _cloudLibraryService = cloudLibraryService;
        _databaseService = databaseService;
        _importQueueService = importQueueService;
        _settingsService = settingsService;
        _backgroundWorkService = backgroundWorkService;
        _storageProvider = storageProvider;
        _runOnUiThread = runOnUiThread;
    }

    /// <summary>
    /// A comic was imported (raised on a background thread)
    /// </summary>
    public event EventHandler<Comic>? ComicImported;

    /// <summary>
    /// The worker finished all queued files (raised on a background thread)
    /// </summary>
    public event EventHandler? QueueFinished;

    private static void RunOnUiThread(Action action)
    {
        if (Dispatcher.UIThread.CheckAccess())
        {
            action();
        }
        else
        {
            Dispatcher.UIThread.Post(action);
        }
    }

    /// <summary>
    /// Shows the stored jobs of earlier runs and continues the ones which didn't finish
    /// </summary>
    public async Task ResumeAsync()
    {
        await EnsureLoadedAsync();
        StartWorker();
    }

    private async Task EnsureLoadedAsync()
    {
        if (_isLoaded)
        {
            return;
        }

        await _loadSemaphore.WaitAsync();
        try
        {
            if (_isLoaded)
            {
                return;
            }

            List<ImportJob> jobs;
            try
            {
                jobs = await _databaseService.GetImportJobsAsync();
            }
            catch (Exception ex)
            {
                Logger.Error("[LocalImportService] Failed to load the stored imports", ex);
                jobs = [];
            }

            var entries = jobs.Select(job => new Entry(job, CreatePendingImport(job))).ToList();
            lock (_lock)
            {
                _entries.InsertRange(0, entries);
            }
            await ShowAsync(entries);
            _isLoaded = true;
        }
        finally
        {
            _loadSemaphore.Release();
        }
    }

    /// <summary>
    /// Local files (desktop file picker, local folder import, files opened with the app)
    /// </summary>
    public Task EnqueueLocalFilesAsync(IEnumerable<string> filePaths, string? importRootDirectory = null,
        string? seriesNameFallback = null, bool suppressAutomaticDirectoryFallback = false)
    {
        return EnqueueAsync(filePaths.Select(filePath => (new ImportJob
        {
            FileName = GetDisplayName(filePath, importRootDirectory),
            SourcePath = filePath,
            ImportRootDirectory = importRootDirectory,
            SeriesNameFallback = seriesNameFallback,
            SuppressAutomaticDirectoryFallback = suppressAutomaticDirectoryFallback
        }, (IStorageFile?)null)).ToList());
    }

    /// <summary>
    /// Files from the system file picker which have no local path (Android content URIs). They are bookmarked, so
    /// they can be opened again when the import continues after a restart.
    /// </summary>
    public async Task EnqueueStorageFilesAsync(IEnumerable<IStorageFile> files)
    {
        var items = new List<(ImportJob, IStorageFile?)>();
        foreach (var file in files)
        {
            var localPath = file.TryGetLocalPath();
            items.Add((new ImportJob
            {
                FileName = file.Name,
                SourcePath = localPath ?? file.Path.ToString(),
                FileBookmark = localPath is null ? await TrySaveBookmarkAsync(file) : null
            }, localPath is null ? file : null));
        }

        await EnqueueAsync(items);
    }

    /// <summary>
    /// Files of a bookmarked folder (folder import, scan of the bookmarked folders)
    /// </summary>
    /// <param name="folderBookmark">The bookmark as stored in the settings, empty if the folder couldn't be bookmarked</param>
    /// <param name="files">The files with their path relative to the folder</param>
    /// <param name="seriesNameFallback">The series of comics without ComicInfo series</param>
    public Task EnqueueFolderFilesAsync(string folderBookmark, IEnumerable<ComicStorageFile> files, string? seriesNameFallback)
    {
        return EnqueueAsync(files.Select(file => (new ImportJob
        {
            FileName = file.RelativePath,
            SourcePath = file.File.TryGetLocalPath() ?? file.File.Path.ToString(),
            FolderBookmark = string.IsNullOrEmpty(folderBookmark) ? null : folderBookmark,
            RelativePath = file.RelativePath,
            SeriesNameFallback = seriesNameFallback,
            SuppressAutomaticDirectoryFallback = true
        }, (IStorageFile?)file.File)).ToList());
    }

    /// <summary>
    /// If the file of the bookmarked folder is in the import list already (waiting, imported or failed)
    /// </summary>
    public async Task<bool> ContainsFolderFileAsync(string folderBookmark, string relativePath)
    {
        await EnsureLoadedAsync();
        lock (_lock)
        {
            return _entries.Any(entry => entry.Job.FolderBookmark == folderBookmark &&
                                         string.Equals(entry.Job.RelativePath, relativePath, StringComparison.Ordinal));
        }
    }

    private async Task EnqueueAsync(IReadOnlyList<(ImportJob Job, IStorageFile? File)> items)
    {
        if (items.Count == 0)
        {
            return;
        }

        await EnsureLoadedAsync();
        var jobs = items.Select(item => item.Job).ToList();
        try
        {
            await _databaseService.AddImportJobsAsync(jobs);
        }
        catch (Exception ex)
        {
            // Still import them in this session, they just won't continue after a restart
            Logger.Error("[LocalImportService] Failed to store the imports", ex);
        }

        var entries = items.Select(item =>
        {
            var pending = CreatePendingImport(item.Job);
            pending.StorageFile = item.File;
            return new Entry(item.Job, pending);
        }).ToList();

        lock (_lock)
        {
            _entries.AddRange(entries);
        }
        await ShowAsync(entries);
        StartWorker(entries.Count);
    }

    private Task ShowAsync(IReadOnlyList<Entry> entries)
    {
        return entries.Count == 0
            ? Task.CompletedTask
            : InvokeOnUiThreadAsync(() =>
            {
                foreach (var entry in entries)
                {
                    var list = _importQueueService.PendingImports;
                    if (entry.Pending.IsFailed)
                    {
                        // Failed files stay at the top, so they are seen at a glance in a long import
                        list.Insert(CountLeadingFailed(list), entry.Pending);
                    }
                    else
                    {
                        list.Add(entry.Pending);
                    }
                }
            });
    }

    /// <summary>
    /// Moves a file whose import just failed up to the failed files at the top of the list (after the ones already there).
    /// </summary>
    private void MoveFailedToTop(PendingImport pending)
    {
        var list = _importQueueService.PendingImports;
        var index = list.IndexOf(pending);
        var failedAtTop = CountLeadingFailed(list);
        if (index > failedAtTop)
        {
            list.Move(index, failedAtTop);
        }
    }

    private static int CountLeadingFailed(IList<PendingImport> list)
    {
        var count = 0;
        while (count < list.Count && list[count].IsFailed)
        {
            count++;
        }
        return count;
    }

    private Task InvokeOnUiThreadAsync(Action action)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _runOnUiThread(() =>
        {
            try
            {
                action();
                completion.SetResult();
            }
            catch (Exception ex)
            {
                completion.SetException(ex);
            }
        });
        return completion.Task;
    }

    private static PendingImport CreatePendingImport(ImportJob job)
    {
        var pending = new PendingImport
        {
            JobId = job.Id == 0 ? null : job.Id,
            FileName = job.FileName,
            FilePath = job.LocalCopyPath ?? job.SourcePath
        };
        ApplyState(pending, job);
        return pending;
    }

    private static void ApplyState(PendingImport pending, ImportJob job)
    {
        pending.JobId = job.Id == 0 ? null : job.Id;
        pending.IsProcessing = false;
        pending.IsCompleted = job.State == ImportJobState.Completed;
        pending.IsFailed = job.State == ImportJobState.Failed;
        pending.ErrorMessage = job.State == ImportJobState.Failed ? job.ErrorMessage : null;
        pending.Progress = job.State == ImportJobState.Completed ? 1 : 0;
        pending.Status = job.State switch
        {
            ImportJobState.Completed => Loc.Instance.Completed,
            ImportJobState.Failed => Loc.Instance.Failed,
            _ => Loc.Instance.Waiting
        };
    }

    /// <summary>
    /// Imports the failed files again
    /// </summary>
    public async Task RetryFailedAsync()
    {
        await EnsureLoadedAsync();
        List<Entry> failed;
        lock (_lock)
        {
            failed = _entries.Where(entry => entry.Job.State == ImportJobState.Failed).ToList();
        }
        await RetryAsync(failed);
    }

    public async Task RetryAsync(PendingImport pending)
    {
        await EnsureLoadedAsync();
        Entry? entry;
        lock (_lock)
        {
            entry = _entries.FirstOrDefault(e => ReferenceEquals(e.Pending, pending));
        }
        if (entry is { Job.State: ImportJobState.Failed })
        {
            await RetryAsync([entry]);
        }
    }

    private async Task RetryAsync(IReadOnlyList<Entry> entries)
    {
        if (entries.Count == 0)
        {
            return;
        }

        foreach (var entry in entries)
        {
            entry.Job.State = ImportJobState.Queued;
            entry.Job.ErrorMessage = null;
            await SaveAsync(entry.Job);
        }
        await InvokeOnUiThreadAsync(() =>
        {
            foreach (var entry in entries)
            {
                ApplyState(entry.Pending, entry.Job);
            }
        });
        StartWorker(entries.Count);
    }

    /// <summary>
    /// Removes a finished (imported or failed) file from the list
    /// </summary>
    public async Task RemoveAsync(PendingImport pending)
    {
        await EnsureLoadedAsync();
        Entry? entry;
        lock (_lock)
        {
            entry = _entries.FirstOrDefault(e => ReferenceEquals(e.Pending, pending));
            if (entry is null || entry.Job.State == ImportJobState.Queued)
            {
                return;
            }
            _entries.Remove(entry);
        }
        await RemoveEntriesAsync([entry]);
    }

    /// <summary>
    /// Removes all imported and failed files from the list, the waiting ones stay
    /// </summary>
    public async Task ClearFinishedAsync()
    {
        await EnsureLoadedAsync();
        List<Entry> finished;
        lock (_lock)
        {
            finished = _entries.Where(entry => entry.Job.State != ImportJobState.Queued).ToList();
            foreach (var entry in finished)
            {
                _entries.Remove(entry);
            }
        }
        await RemoveEntriesAsync(finished);
    }

    private async Task RemoveEntriesAsync(IReadOnlyList<Entry> entries)
    {
        if (entries.Count == 0)
        {
            return;
        }

        try
        {
            await _databaseService.DeleteImportJobsAsync(entries.Where(e => e.Job.Id != 0).Select(e => e.Job.Id).ToList());
        }
        catch (Exception ex)
        {
            Logger.Error("[LocalImportService] Failed to remove imports", ex);
        }

        await InvokeOnUiThreadAsync(() =>
        {
            foreach (var entry in entries)
            {
                _importQueueService.PendingImports.Remove(entry.Pending);
            }
        });
    }

    /// <summary>
    /// The counts for the summary: all files in the list, the imported and the failed ones
    /// </summary>
    public (int Total, int Completed, int Failed) GetCounts()
    {
        lock (_lock)
        {
            return (_entries.Count,
                _entries.Count(entry => entry.Job.State == ImportJobState.Completed),
                _entries.Count(entry => entry.Job.State == ImportJobState.Failed));
        }
    }

    private void StartWorker(int added = 0)
    {
        lock (_lock)
        {
            if (_isWorkerRunning)
            {
                _batchTotal += added;
                return;
            }

            var queued = _entries.Count(entry => entry.Job.State == ImportJobState.Queued);
            if (queued == 0)
            {
                return;
            }
            _isWorkerRunning = true;
            _batchDone = 0;
            _batchTotal = queued;
        }

        _ = Task.Run(RunWorkerAsync);
    }

    private async Task RunWorkerAsync()
    {
        // One library refresh at the end instead of one per file, the view model shows each comic as it's imported
        var deferredLibraryChanged = _libraryService.DeferLibraryChanged();
        try
        {
            while (true)
            {
                Entry? next;
                int done;
                int total;
                lock (_lock)
                {
                    next = _entries.FirstOrDefault(entry => entry.Job.State == ImportJobState.Queued);
                    if (next is null)
                    {
                        // Under the lock: an enqueue from now on starts a new worker
                        _isWorkerRunning = false;
                        _folderFiles = null;
                        _backgroundWorkService.Stop();
                        break;
                    }
                    done = _batchDone;
                    total = Math.Max(_batchTotal, _batchDone + 1);
                }

                _backgroundWorkService.Update(Loc.Instance.ImportNotificationTitle,
                    $"{string.Format(Loc.Instance.ImportSummary, done, total)} · {next.Job.FileName}", done, total);
                await ImportAsync(next);
            }
        }
        catch (Exception ex)
        {
            // ImportAsync handles the errors of a file, this is a bug: don't leave the worker flag set
            Logger.Error("[LocalImportService] The import worker stopped", ex);
            lock (_lock)
            {
                _isWorkerRunning = false;
                _backgroundWorkService.Stop();
            }
        }
        finally
        {
            deferredLibraryChanged.Dispose();
        }

        QueueFinished?.Invoke(this, EventArgs.Empty);
    }

    private async Task ImportAsync(Entry entry)
    {
        var job = entry.Job;
        var pending = entry.Pending;
        await InvokeOnUiThreadAsync(() =>
        {
            pending.IsProcessing = true;
            pending.IsFailed = false;
            pending.ErrorMessage = null;
            pending.Progress = 0.05;
            pending.Status = Loc.Instance.StreamingFile;
        });

        try
        {
            var filePath = await GetLocalFileAsync(entry);
            _runOnUiThread(() => pending.FilePath = filePath);

            var format = ComicReaderService.GetComicFormat(filePath);
            var isLazyEpubImport = format == ComicFormat.Epub &&
                                   _settingsService.LoadSettings().UnsupportedFormatHandlingMode == UnsupportedFormatHandlingMode.ConvertWhileReading;
            _runOnUiThread(() => pending.Status = format switch
            {
                ComicFormat.Epub when isLazyEpubImport => "Analyzing EPUB...",
                ComicFormat.Pdf => "Converting PDF...",
                ComicFormat.Epub => "Converting EPUB...",
                _ => "Importing..."
            });

            var progress = _createProgress(p =>
            {
                pending.Progress = 0.2 + p * 0.8;
                pending.Status = isLazyEpubImport
                    ? p switch
                    {
                        < 0.7 => $"Preparing EPUB... {p:P0}",
                        < 0.95 => $"Copying EPUB... {p:P0}",
                        _ => $"Finalizing EPUB... {p:P0}"
                    }
                    : $"Converting... {p:P0}";
            });

            var seriesNameFallback = job.SuppressAutomaticDirectoryFallback
                ? job.SeriesNameFallback
                : job.SeriesNameFallback ?? LibraryService.GetDirectorySeriesNameFallback(filePath, job.ImportRootDirectory ?? string.Empty);
            var comic = await _libraryService.ImportLocalComicAsync(filePath, progress, seriesNameFallback);

            if (job.FolderBookmark is not null && job.RelativePath is not null)
            {
                try
                {
                    await MarkFolderFileImportedAsync(job, pending.StorageFile);
                }
                catch (Exception ex)
                {
                    // The comic is imported, at worst the next scan of the folder imports it a second time
                    Logger.Error($"[LocalImportService] Failed to remember '{job.RelativePath}' as imported", ex);
                }
            }

            job.State = ImportJobState.Completed;
            job.ErrorMessage = null;
            job.ComicId = comic.Id;
            await SaveAsync(job);
            ComicImported?.Invoke(this, comic);
        }
        catch (Exception ex)
        {
            Logger.Error($"[LocalImportService] Import of '{job.FileName}' failed", ex);
            job.State = ImportJobState.Failed;
            job.ErrorMessage = ex.Message;
            await SaveAsync(job);
        }

        lock (_lock)
        {
            _batchDone++;
        }
        await InvokeOnUiThreadAsync(() =>
        {
            ApplyState(pending, job);
            if (pending.IsFailed)
            {
                MoveFailedToTop(pending);
            }
        });
    }

    private async Task SaveAsync(ImportJob job)
    {
        if (job.Id == 0)
        {
            return;
        }

        try
        {
            await _databaseService.UpdateImportJobAsync(job);
        }
        catch (Exception ex)
        {
            Logger.Error("[LocalImportService] Failed to store the import state", ex);
        }
    }

    private async Task MarkFolderFileImportedAsync(ImportJob job, IStorageFile? file)
    {
        long? size = null;
        DateTimeOffset? modified = null;
        if (file is not null)
        {
            try
            {
                var properties = await file.GetBasicPropertiesAsync();
                size = properties.Size is { } fileSize ? (long)fileSize : null;
                modified = properties.DateModified;
            }
            catch (Exception ex)
            {
                // Size and date are informational only
                Logger.Warning($"[LocalImportService] Failed to read properties of '{job.RelativePath}': {ex.Message}");
            }
        }

        // Remembered, so the scan of the bookmarked folders doesn't import it again (also not after it's deleted)
        await _databaseService.MarkBookmarkedFileImportedAsync(CloudLibraryService.GetBookmarkKey(job.FolderBookmark!), job.RelativePath!, size, modified);
    }

    /// <summary>
    /// The local file to import: the source itself when it's a local file, else a copy in the comics directory
    /// </summary>
    private async Task<string> GetLocalFileAsync(Entry entry)
    {
        var job = entry.Job;
        if (job.LocalCopyPath is not null && File.Exists(job.LocalCopyPath))
        {
            return job.LocalCopyPath;
        }

        // A local file is imported in place (a folder import copies, like the scan of bookmarked folders always did)
        if (job.FolderBookmark is null && entry.Pending.StorageFile is null && job.FileBookmark is null && File.Exists(job.SourcePath))
        {
            return job.SourcePath;
        }

        var file = entry.Pending.StorageFile ?? await OpenStorageFileAsync(job);
        if (file is null)
        {
            if (File.Exists(job.SourcePath))
            {
                return job.SourcePath;
            }
            throw new FileNotFoundException(Loc.Instance.ImportSourceUnavailable, job.SourcePath);
        }

        var copiedPath = await _cloudLibraryService.CopyToLocalDirectoryAsync(file, _libraryService.ComicsDirectory);
        if (string.IsNullOrEmpty(copiedPath) || !File.Exists(copiedPath))
        {
            throw new IOException($"Failed to copy '{file.Name}' to the library, is there enough free storage?");
        }

        // Not copied again when the import continues after a restart
        job.LocalCopyPath = copiedPath;
        await SaveAsync(job);
        return copiedPath;
    }

    private async Task<IStorageFile?> OpenStorageFileAsync(ImportJob job)
    {
        var storageProvider = _storageProvider();
        if (storageProvider is null)
        {
            return null;
        }

        try
        {
            if (job.FileBookmark is not null && await storageProvider.OpenFileBookmarkAsync(job.FileBookmark) is { } bookmarkedFile)
            {
                return bookmarkedFile;
            }

            if (job.FolderBookmark is not null && job.RelativePath is not null)
            {
                var folderFiles = await GetFolderFilesAsync(storageProvider, job.FolderBookmark);
                if (folderFiles is not null && folderFiles.TryGetValue(job.RelativePath, out var folderFile))
                {
                    return folderFile;
                }
            }

            if (Uri.TryCreate(job.SourcePath, UriKind.Absolute, out var uri) && !uri.IsFile)
            {
                return await storageProvider.TryGetFileFromPathAsync(uri);
            }
        }
        catch (Exception ex)
        {
            Logger.Warning($"[LocalImportService] Failed to open '{job.FileName}' again: {ex.Message}");
        }

        return null;
    }

    private async Task<Dictionary<string, IStorageFile>?> GetFolderFilesAsync(IStorageProvider storageProvider, string folderBookmark)
    {
        _folderFiles ??= new Dictionary<string, Dictionary<string, IStorageFile>>(StringComparer.Ordinal);
        if (_folderFiles.TryGetValue(folderBookmark, out var files))
        {
            return files;
        }

        var folder = (await _cloudLibraryService.GetBookmarkedFoldersAsync(storageProvider))
            .FirstOrDefault(bookmarked => bookmarked.Bookmark == folderBookmark);
        if (folder is null)
        {
            return null;
        }

        files = new Dictionary<string, IStorageFile>(StringComparer.Ordinal);
        await foreach (var file in _cloudLibraryService.EnumerateComicFilesWithRelativePathAsync(folder.Folder))
        {
            files.TryAdd(file.RelativePath, file.File);
        }
        _folderFiles[folderBookmark] = files;
        return files;
    }

    private static async Task<string?> TrySaveBookmarkAsync(IStorageFile file)
    {
        if (!file.CanBookmark)
        {
            return null;
        }

        try
        {
            return await file.SaveBookmarkAsync();
        }
        catch (Exception ex)
        {
            // The import still works in this session, it just can't continue after a restart
            Logger.Warning($"[LocalImportService] Failed to bookmark '{file.Name}': {ex.Message}");
            return null;
        }
    }

    private static string GetDisplayName(string filePath, string? importRootDirectory)
    {
        if (string.IsNullOrWhiteSpace(importRootDirectory))
        {
            return Path.GetFileName(filePath);
        }

        var relativePath = Path.GetRelativePath(importRootDirectory, filePath);
        return string.IsNullOrWhiteSpace(relativePath) || relativePath == "." || relativePath.StartsWith("..", StringComparison.Ordinal)
            ? Path.GetFileName(filePath)
            : relativePath;
    }
}
