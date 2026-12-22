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

using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace StripWolf.Core.TextRecognition;

/// <summary>A file of the text recognition: its name, size and SHA-256 hash</summary>
public sealed record TextRecognitionFile(string Name, long Size, string Sha256);

/// <summary>What only one system needs: ONNX Runtime's native library</summary>
public sealed record TextRecognitionSystem(TextRecognitionFile Library);

/// <summary>
/// What the optional text recognition consists of (<c>download.json</c>, compiled into the app and also what
/// <c>build/text-recognition/build.py</c> builds the downloads from): ONNX Runtime's native library and the two models. They are not
/// in the app, because they would nearly double its download.
/// </summary>
public sealed record TextRecognitionDownload(string Tag, string OnnxRuntime, TextRecognitionFile Detection, TextRecognitionFile Recognition,
    IReadOnlyList<TextRecognitionFile> Licenses, IReadOnlyDictionary<string, TextRecognitionSystem> Systems)
{
    /// <summary>The download this version of the app uses</summary>
    public static TextRecognitionDownload Current { get; } = Load();

    /// <summary>The name of this computer's system in <see cref="Systems"/>, like "win-x64"</summary>
    public static string CurrentSystem { get; } =
        (OperatingSystem.IsWindows() ? "win" : OperatingSystem.IsMacOS() ? "osx" : OperatingSystem.IsAndroid() ? "android" : OperatingSystem.IsLinux() ? "linux" : "other")
        + "-" + RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant();

    /// <summary>Every file of a system</summary>
    public IReadOnlyList<TextRecognitionFile> Files(string system) => [Systems[system].Library, Detection, Recognition, .. Licenses];

    /// <summary>Where the ZIP of a system is</summary>
    public string Url(string system) => $"https://github.com/dapplo/StripWolf/releases/download/{Tag}/StripWolf-TextRecognition-{system}.zip";

    private static TextRecognitionDownload Load()
    {
        using var stream = typeof(TextRecognitionDownload).Assembly.GetManifestResourceStream("StripWolf.TextRecognition.download.json")!;
        return JsonSerializer.Deserialize(stream, TextRecognitionJsonContext.Default.TextRecognitionDownload)!;
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(TextRecognitionDownload))]
internal sealed partial class TextRecognitionJsonContext : JsonSerializerContext;
