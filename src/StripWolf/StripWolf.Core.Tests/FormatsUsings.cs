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

// The ACBF types and the ComicInfo Manga values of the shared NuGet package Dapplo.StripWolf.Formats. Aliases, not the namespace: the package's
// StripWolf.Formats.Metadata also has a ComicInfo, which would clash with the app's model.
global using AcbfDocument = StripWolf.Formats.Metadata.AcbfDocument;
global using AcbfFrame = StripWolf.Formats.Metadata.AcbfFrame;
global using AcbfPage = StripWolf.Formats.Metadata.AcbfPage;
global using AcbfPoint = StripWolf.Formats.Metadata.AcbfPoint;
global using Manga = StripWolf.Formats.Metadata.Manga;
