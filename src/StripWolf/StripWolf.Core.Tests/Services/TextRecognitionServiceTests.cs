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
using System.Net;
using System.Security.Cryptography;
using System.Text;
using StripWolf.Core.TextRecognition;
using StripWolf.Formats.Images;
using StripWolf.Formats.Ocr;
using Xunit;

namespace StripWolf.Core.Tests;

/// <summary>The optional text recognition: downloaded, checked, and deleted again. Nothing goes over the network.</summary>
public sealed class TextRecognitionServiceTests
{
    private const string System = "test-x64";

    /// <summary>Text recognition that reads one fixed line on every page</summary>
    internal sealed class FakeRecognizer : ITextRecognizer
    {
        public string? Problem { get; init; }
        public string Text { get; init; } = "";
        public string? Prepared { get; private set; }
        public int PagesRead { get; private set; }
        public bool IsSupported => true;

        public string? Prepare(string library)
        {
            Prepared = library;
            return Problem;
        }

        public int DetectionSide { get; private set; }

        public ITextReader Load(string detectionModel, string recognitionModel, int threads, int detectionSide)
        {
            DetectionSide = detectionSide;
            return new Reader(this);
        }

        private sealed class Reader(FakeRecognizer owner) : ITextReader
        {
            public List<TextLine> Read(LuminanceImage page, out PageTextTimes times, CancellationToken cancellationToken = default)
            {
                owner.PagesRead++;
                times = default;
                return owner.Text.Length == 0 ? [] : [new TextLine(new TextBox(100, 100, 600, 130, 0.99f), owner.Text, 0.99f)];
            }

            public void Dispose()
            {
            }
        }
    }

    /// <summary>A small download, and the server that has it</summary>
    internal sealed class FakeDownload : HttpMessageHandler
    {
        private static readonly (string Name, byte[] Content)[] Contents =
            [("engine.so", new byte[5000]), ("detection.onnx", "detection"u8.ToArray()), ("recognition.onnx", "recognition"u8.ToArray()), ("LICENSE.txt", "license"u8.ToArray())];

        public byte[] Zip { get; set; } = CreateZip(Contents);
        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;
        public List<Uri> Requests { get; } = [];

        public static TextRecognitionDownload Spec(string tag = "text-1")
        {
            var files = Contents.Select(file => new TextRecognitionFile(file.Name, file.Content.Length, Convert.ToHexStringLower(SHA256.HashData(file.Content)))).ToList();
            return new TextRecognitionDownload(tag, "1.0", files[1], files[2], [files[3]],
                new Dictionary<string, TextRecognitionSystem> { [System] = new(files[0]) });
        }

        public static byte[] ZipWith(string name, byte[] content) => CreateZip([.. Contents.Where(file => file.Name != name), (name, content)]);

        private static byte[] CreateZip(IEnumerable<(string Name, byte[] Content)> files)
        {
            using var output = new MemoryStream();
            using (var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
            {
                foreach (var (name, content) in files)
                {
                    using var entry = archive.CreateEntry(name).Open();
                    entry.Write(content);
                }
            }
            return output.ToArray();
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!);
            return Task.FromResult(new HttpResponseMessage(Status) { Content = new ByteArrayContent(Zip) });
        }
    }

    internal static TextRecognitionService Create(ITextRecognizer recognizer, FakeDownload download, string folder, string tag = "text-1") =>
        new(recognizer, FakeDownload.Spec(tag), System, folder, download);

    private static List<string> FilesIn(string folder) =>
        Directory.Exists(folder) ? [.. Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Select(file => Path.GetRelativePath(folder, file).Replace('\\', '/')).Order(StringComparer.Ordinal)] : [];

    [Fact]
    public async Task SwitchingOn_DownloadsOnce_SwitchingOffDeletesEverything()
    {
        using var temp = new TempDirectory();
        var download = new FakeDownload();
        var recognizer = new FakeRecognizer();
        using var service = Create(recognizer, download, temp.DirectoryPath);

        Assert.True(await service.ApplyAsync(true));

        Assert.Equal(TextRecognitionState.Ready, service.State);
        Assert.Equal(1, service.Progress);
        Assert.Equal("https://github.com/dapplo/StripWolf/releases/download/text-1/StripWolf-TextRecognition-test-x64.zip", Assert.Single(download.Requests).ToString());
        string[] expected = ["text-recognition/text-1/LICENSE.txt", "text-recognition/text-1/detection.onnx", "text-recognition/text-1/engine.so", "text-recognition/text-1/recognition.onnx"];
        Assert.Equal(expected, FilesIn(temp.DirectoryPath));
        Assert.Equal(Path.Combine(temp.DirectoryPath, "text-recognition", "text-1", "engine.so"), recognizer.Prepared);

        // the next start of the app finds it installed
        using var nextStart = Create(recognizer, download, temp.DirectoryPath);
        Assert.True(await nextStart.ApplyAsync(true));
        Assert.Single(download.Requests);

        Assert.False(await nextStart.ApplyAsync(false));
        Assert.Equal(TextRecognitionState.NotInstalled, nextStart.State);
        Assert.Empty(FilesIn(temp.DirectoryPath));
    }

    [Fact]
    public async Task AnotherFileThanExpected_IsNeverInstalled()
    {
        using var temp = new TempDirectory();
        var recognizer = new FakeRecognizer();
        // the right size, one byte changed
        var changed = new byte[5000];
        changed[4000] = 1;
        using var service = Create(recognizer, new FakeDownload { Zip = FakeDownload.ZipWith("engine.so", changed) }, temp.DirectoryPath);

        Assert.False(await service.ApplyAsync(true));

        Assert.Equal(TextRecognitionState.DownloadFailed, service.State);
        Assert.Null(recognizer.Prepared);
        Assert.Empty(FilesIn(temp.DirectoryPath));
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, false)]
    [InlineData(HttpStatusCode.OK, true)]
    public async Task FailedDownload_CanBeTriedAgain(HttpStatusCode status, bool brokenZip)
    {
        using var temp = new TempDirectory();
        var download = new FakeDownload { Status = status };
        var good = download.Zip;
        download.Zip = brokenZip ? Encoding.ASCII.GetBytes("not a zip") : good;
        using var service = Create(new FakeRecognizer(), download, temp.DirectoryPath);

        Assert.False(await service.ApplyAsync(true));
        Assert.Equal(TextRecognitionState.DownloadFailed, service.State);

        (download.Status, download.Zip) = (HttpStatusCode.OK, good);
        Assert.True(await service.ApplyAsync(true));
    }

    [Fact]
    public async Task NewDownload_ReplacesTheOldOne()
    {
        using var temp = new TempDirectory();
        var download = new FakeDownload();
        using (var old = Create(new FakeRecognizer(), download, temp.DirectoryPath))
        {
            await old.ApplyAsync(true);
        }
        using var service = Create(new FakeRecognizer(), download, temp.DirectoryPath, "text-2");

        Assert.True(await service.ApplyAsync(true));

        Assert.All(FilesIn(temp.DirectoryPath), file => Assert.StartsWith("text-recognition/text-2/", file));
    }

    [Fact]
    public async Task LibraryThatDoesNotLoad_SaysWhy()
    {
        using var temp = new TempDirectory();
        using var service = Create(new FakeRecognizer { Problem = "missing MSVCP140.dll" }, new FakeDownload(), temp.DirectoryPath);

        Assert.False(await service.ApplyAsync(true));

        Assert.Equal(TextRecognitionState.DoesNotRun, service.State);
        Assert.Equal("missing MSVCP140.dll", service.Problem);
    }

    [Fact]
    public async Task PhonesHaveNone()
    {
        using var temp = new TempDirectory();
        var download = new FakeDownload();
        using var service = Create(new UnsupportedTextRecognizer(), download, temp.DirectoryPath);

        Assert.False(service.IsSupported);
        Assert.False(await service.ApplyAsync(true));
        Assert.Empty(download.Requests);
    }

    [Fact]
    public void TheDownloadOfThisVersion_CoversTheReleasedSystems()
    {
        var download = TextRecognitionDownload.Current;

        // ONNX Runtime has no version for Intel Macs
        Assert.Equal(["linux-x64", "osx-arm64", "win-x64"], download.Systems.Keys.Order(StringComparer.Ordinal));
        foreach (var system in download.Systems.Keys)
        {
            Assert.All(download.Files(system), file =>
            {
                Assert.Equal(64, file.Sha256.Length);
                Assert.True(file.Size > 0);
                Assert.Equal(file.Name, Path.GetFileName(file.Name));
            });
        }
        // a tag of its own: "v…" are versions of the app
        Assert.DoesNotMatch("^v[0-9]", download.Tag);
    }
}
