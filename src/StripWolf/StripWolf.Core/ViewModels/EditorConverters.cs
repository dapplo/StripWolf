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

using Avalonia.Data.Converters;
using Avalonia.Media;

namespace StripWolf.Core.ViewModels;

/// <summary>
/// Small converters of the editor view
/// </summary>
public static class EditorConverters
{
    private static readonly IBrush Reviewed = new SolidColorBrush(Color.FromRgb(0x2E, 0x7D, 0x32));
    private static readonly IBrush NotReviewed = Brushes.Gray;

    /// <summary>Green when the panels of a page were checked, gray otherwise</summary>
    public static readonly IValueConverter ReviewedBrush =
        new FuncValueConverter<bool, IBrush>(reviewed => reviewed ? Reviewed : NotReviewed);

    public static readonly IValueConverter IsZero = new FuncValueConverter<double, bool>(value => value <= 0);

    public static readonly IValueConverter MultiLineHeight = new FuncValueConverter<bool, double>(multiLine => multiLine ? 90 : 0);
}
