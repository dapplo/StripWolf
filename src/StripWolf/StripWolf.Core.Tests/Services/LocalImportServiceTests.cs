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
using StripWolf.Core.Models;
using StripWolf.Core.Services;
using Xunit;

namespace StripWolf.Core.Tests;

/// <summary>
/// The persistent local import queue: every file is stored before it's imported, so an interrupted import continues
/// after a restart, and all files stay in the list with their state.
/// </summary>
public sealed class LocalImportServiceTests
{
    private sealed class RecordingBackgroundWork : IBackgroundWorkService
    {
        public int Updates;
        public int Stops;
        public int LastTotal;

        public void Update(string title, string text, int done, int total)
        {
            Interlocked.Increment(ref Updates);
            LastTotal = total;
        }

        public void Stop() => Interlocked.Increment(ref Stops);
    }

    private sealed class InlineProgress(Action<double> apply) : IProgress<double>
    {
        public void Report(double value) => apply(value);
    }

    private static (LocalImportService Service, ImportQueueService Queue, RecordingBackgroundWork Work) Create(TestServiceHost host)
    {
        var queue = new ImportQueueService();
        var work = new RecordingBackgroundWork();
        var service = new LocalImportService(
            host.Library,
            new CloudLibraryService(host.Settings),
            host.Database,
            queue,
            host.Settings,
            work,
            () => (IStorageProvider?)null,
            action => { lock (queue) { action(); } },
            apply => new InlineProgress(apply));
        return (service, queue, work);
    }

    private static async Task WaitForQueueAsync(LocalImportService service, Func<Task> start)
    {
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        service.QueueFinished += (_, _) => finished.TrySetResult();
        await start();
        await finished.Task.WaitAsync(TimeSpan.FromSeconds(60));
    }

    [Fact]
    public async Task EnqueueLocalFiles_ImportsAllAndKeepsThemInTheList()
    {
        await using var host = await TestServiceHost.CreateAsync();
        var first = host.Temp.CopyFixture(TestFiles.CbzWithComicInfo, Path.Combine("external", "first.cbz"));
        var second = host.Temp.CopyFixture(TestFiles.CbzWithoutComicInfo, Path.Combine("external", "second.cbz"));
        var missing = host.Temp.Combine("external", "missing.cbz");
        var (service, queue, work) = Create(host);
        var imported = new List<Comic>();
        service.ComicImported += (_, comic) => { lock (imported) { imported.Add(comic); } };

        await WaitForQueueAsync(service, () => service.EnqueueLocalFilesAsync([first, missing, second]));

        Assert.Equal(2, imported.Count);
        Assert.Equal(3, queue.PendingImports.Count);
        // The failed file moves to the top of the list, the others keep their order
        Assert.Equal(["missing.cbz", "first.cbz", "second.cbz"], queue.PendingImports.Select(p => p.FileName));
        Assert.True(queue.PendingImports[0].IsFailed);
        Assert.False(string.IsNullOrEmpty(queue.PendingImports[0].ErrorMessage));
        Assert.True(queue.PendingImports[1].IsCompleted);
        Assert.True(queue.PendingImports[2].IsCompleted);
        Assert.Equal((3, 2, 1), service.GetCounts());
        Assert.True(work.Updates >= 3);
        Assert.Equal(3, work.LastTotal);
        Assert.True(work.Stops >= 1);

        var jobs = await host.Database.GetImportJobsAsync();
        Assert.Equal([ImportJobState.Completed, ImportJobState.Failed, ImportJobState.Completed], jobs.Select(job => job.State));
        Assert.Equal(imported.Select(c => c.Id).Order(), jobs.Where(job => job.ComicId is not null).Select(job => job.ComicId!.Value).Order());
    }

    [Fact]
    public async Task A_cbr_which_is_a_zip_is_imported()
    {
        // dapplo/StripWolf#143: "Rar signature not found" for a ZIP named .cbr
        await using var host = await TestServiceHost.CreateAsync();
        var path = host.Temp.CopyFixture(TestFiles.CbzWithoutComicInfo, Path.Combine("external", "actually a zip.cbr"));
        var (service, queue, _) = Create(host);

        await WaitForQueueAsync(service, () => service.EnqueueLocalFilesAsync([path]));

        var pending = queue.PendingImports.Single();
        Assert.True(pending.IsCompleted, pending.ErrorMessage);
    }

    [Fact]
    public async Task Failed_files_from_an_earlier_run_are_listed_first()
    {
        await using var host = await TestServiceHost.CreateAsync();
        await host.Database.AddImportJobsAsync(
        [
            new ImportJob { FileName = "a.cbz", SourcePath = "a.cbz", State = ImportJobState.Completed },
            new ImportJob { FileName = "b.cbr", SourcePath = "b.cbr", State = ImportJobState.Failed, ErrorMessage = "broken" },
            new ImportJob { FileName = "c.cbz", SourcePath = "c.cbz", State = ImportJobState.Completed },
            new ImportJob { FileName = "d.cbr", SourcePath = "d.cbr", State = ImportJobState.Failed, ErrorMessage = "broken" }
        ]);

        var (service, queue, _) = Create(host);
        await service.ResumeAsync();

        Assert.Equal(["b.cbr", "d.cbr", "a.cbz", "c.cbz"], queue.PendingImports.Select(p => p.FileName));
    }

    [Fact]
    public async Task Resume_ContinuesTheFilesWhichWereNotImported()
    {
        await using var host = await TestServiceHost.CreateAsync();
        var done = host.Temp.CopyFixture(TestFiles.CbzWithComicInfo, Path.Combine("external", "done.cbz"));
        var waiting = host.Temp.CopyFixture(TestFiles.CbzWithoutComicInfo, Path.Combine("external", "waiting.cbz"));
        // The state an app which was killed during the import left behind
        await host.Database.AddImportJobsAsync(
        [
            new ImportJob { FileName = "done.cbz", SourcePath = done, State = ImportJobState.Completed },
            new ImportJob { FileName = "waiting.cbz", SourcePath = waiting, State = ImportJobState.Queued }
        ]);

        var (service, queue, _) = Create(host);
        await WaitForQueueAsync(service, service.ResumeAsync);

        Assert.Equal(["done.cbz", "waiting.cbz"], queue.PendingImports.Select(p => p.FileName));
        Assert.All(queue.PendingImports, pending => Assert.True(pending.IsCompleted));
        Assert.NotNull(await host.Database.GetComicByFilePathAsync(waiting));
        // The completed one wasn't imported again
        Assert.Null(await host.Database.GetComicByFilePathAsync(done));
    }

    [Fact]
    public async Task RetryAndClearFinished()
    {
        await using var host = await TestServiceHost.CreateAsync();
        var path = host.Temp.Combine("external", "late.cbz");
        var (service, queue, _) = Create(host);

        await WaitForQueueAsync(service, () => service.EnqueueLocalFilesAsync([path]));
        Assert.True(queue.PendingImports.Single().IsFailed);

        // The file appears (e.g. the drive was connected again), a retry imports it
        host.Temp.CopyFixture(TestFiles.CbzWithComicInfo, Path.Combine("external", "late.cbz"));
        await WaitForQueueAsync(service, service.RetryFailedAsync);
        Assert.True(queue.PendingImports.Single().IsCompleted);

        await service.ClearFinishedAsync();
        Assert.Empty(queue.PendingImports);
        Assert.Empty(await host.Database.GetImportJobsAsync());
        Assert.Equal((0, 0, 0), service.GetCounts());
    }
}
