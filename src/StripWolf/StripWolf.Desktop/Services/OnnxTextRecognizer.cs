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

using System;
using StripWolf.Core.TextRecognition;
using StripWolf.Formats.Ocr;
using StripWolf.Ocr;

namespace StripWolf.Core.Services;

/// <summary>
/// The text recognition StripWolf Server uses (the package Dapplo.StripWolf.Ocr) with the downloaded ONNX Runtime: the app itself
/// contains only the managed part
/// </summary>
public sealed class OnnxTextRecognizer : ITextRecognizer
{
    public bool IsSupported => true;

    public string? Prepare(string library)
    {
        try
        {
            OnnxRuntimeLibrary.UseFile(library);
        }
        catch (InvalidOperationException ex)
        {
            return ex.Message;
        }
        return OnnxRuntimeLibrary.Problem();
    }

    // at most half of the processor: the search runs in the background while someone reads
    public ITextReader Load(string detectionModel, string recognitionModel) =>
        new PageTextReader(detectionModel, recognitionModel, Math.Clamp(Environment.ProcessorCount / 4, 1, 4));
}
