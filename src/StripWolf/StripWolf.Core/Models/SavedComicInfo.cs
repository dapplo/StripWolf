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

using SQLite;

namespace StripWolf.Core.Models;

/// <summary>
/// The details the user saved for a comic whose file can't take them (a CBR, CB7, CBT, PDF or EPUB): the complete ComicInfo.xml, which
/// for a CBZ is written into the file itself. It is then used in place of the file's own (<see cref="StripWolf.Core.Services.ComicDetails"/>).
/// </summary>
public class SavedComicInfo
{
    [PrimaryKey]
    public int ComicId { get; set; }

    public string Xml { get; set; } = string.Empty;
}
