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

using StripWolf.Formats.Ocr;

namespace StripWolf.Core.TextRecognition;

/// <summary>Runs the downloaded text recognition. Only the desktop app has one: phones and tablets read barcodes only.</summary>
public interface ITextRecognizer
{
    /// <summary>This build can run it, on a system there is a download for</summary>
    bool IsSupported { get; }

    /// <summary>Loads the native library; why it does not run here, null when it does</summary>
    string? Prepare(string library);

    /// <summary>Loads the models; dispose the reader to unload them</summary>
    /// <exception cref="InvalidDataException">A model could not be loaded.</exception>
    /// <param name="threads">The threads one page may use</param>
    /// <param name="detectionSide">The longer side of a page as the detection model sees it</param>
    ITextReader Load(string detectionModel, string recognitionModel, int threads, int detectionSide);
}

/// <summary>For the systems without text recognition</summary>
public sealed class UnsupportedTextRecognizer : ITextRecognizer
{
    public bool IsSupported => false;

    public string? Prepare(string library) => "not supported";

    public ITextReader Load(string detectionModel, string recognitionModel, int threads, int detectionSide) => throw new NotSupportedException();
}
