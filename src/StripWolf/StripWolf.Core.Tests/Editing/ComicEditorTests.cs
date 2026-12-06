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

using StripWolf.Core.Editing;
using Xunit;

namespace StripWolf.Core.Tests;

/// <summary>
/// The page and panel operations of the comic editor, without any images: only sizes and normalized coordinates.
/// </summary>
public sealed class ComicEditorTests
{
    private const double Tolerance = 1e-9;

    private static ComicEditor CreateEditor(bool rightToLeft = false, params (int Width, int Height)[] sizes)
    {
        if (sizes.Length == 0)
        {
            sizes = [(100, 200), (100, 200), (100, 200)];
        }

        var project = new ComicEditProject { RightToLeft = rightToLeft };
        for (int i = 0; i < sizes.Length; i++)
        {
            project.SourcePageNames.Add($"p{i}.jpg");
            project.SourceFiles.Add($"{i + 1:D4}.jpg");
            project.SourceSizes.Add(new PixelSize(sizes[i].Width, sizes[i].Height));
            project.Pages.Add(EditorPage.FromSource(i));
        }

        return new ComicEditor(project);
    }

    private static void AssertPanel(EditorPanel panel, double x, double y, double width, double height)
    {
        Assert.Equal(x, panel.X, Tolerance);
        Assert.Equal(y, panel.Y, Tolerance);
        Assert.Equal(width, panel.Width, Tolerance);
        Assert.Equal(height, panel.Height, Tolerance);
    }

    [Theory]
    [InlineData(90, 0.75, 0.0)]
    [InlineData(180, 0.75, 0.75)]
    [InlineData(270, 0.0, 0.75)]
    [InlineData(-90, 0.0, 0.75)]
    [InlineData(360, 0.0, 0.0)]
    public void Rotate_TopLeftCorner_EndsUpInTheRotatedCorner(int degrees, double x, double y)
    {
        var rect = EditorGeometry.Rotate(new NormalizedRect(0, 0, 0.25, 0.25), degrees);

        Assert.Equal(x, rect.X, Tolerance);
        Assert.Equal(y, rect.Y, Tolerance);
        Assert.Equal(0.25, rect.Width, Tolerance);
    }

    [Fact]
    public void Rotate_Page_TurnsSizeAndPanelsAndCanBeUndone()
    {
        var editor = CreateEditor();
        editor.SetPanels(0, [EditorPanel.FromRect(0, 0, 0.5, 0.25)], reviewed: true);

        editor.Rotate(0, 90);

        Assert.Equal((200, 100), editor.PageSize(editor.Pages[0]));
        Assert.Equal(90, editor.Pages[0].Parts[0].Rotation);
        AssertPanel(editor.Pages[0].Panels[0], 0.75, 0, 0.25, 0.5);

        Assert.True(editor.Undo());
        Assert.Equal(0, editor.Pages[0].Parts[0].Rotation);
        AssertPanel(editor.Pages[0].Panels[0], 0, 0, 0.5, 0.25);

        Assert.True(editor.Redo());
        Assert.Equal(90, editor.Pages[0].Parts[0].Rotation);
    }

    [Fact]
    public void Rotate_FourTimes_IsTheOriginalPage()
    {
        var editor = CreateEditor();
        editor.SetPanels(0, [EditorPanel.FromPolygon([new(0.1, 0.1), new(0.6, 0.2), new(0.3, 0.7)])], reviewed: true);
        editor.SetCrop(0, new NormalizedRect(0.1, 0.2, 0.8, 0.6));
        var before = editor.Pages[0].Panels[0].Polygon!.ToList();

        for (int i = 0; i < 4; i++)
        {
            editor.Rotate(0, 90);
        }

        var crop = editor.Pages[0].Parts[0].Crop!;
        Assert.Equal(0.1, crop.X, Tolerance);
        Assert.Equal(0.2, crop.Y, Tolerance);
        Assert.Equal(0.8, crop.Width, Tolerance);
        Assert.Equal(0.6, crop.Height, Tolerance);
        var after = editor.Pages[0].Panels[0].Polygon!;
        for (int i = 0; i < before.Count; i++)
        {
            Assert.Equal(before[i].X, after[i].X, Tolerance);
            Assert.Equal(before[i].Y, after[i].Y, Tolerance);
        }
    }

    [Fact]
    public void SetCrop_MovesAndClipsPanels()
    {
        var editor = CreateEditor();
        editor.SetPanels(0, [EditorPanel.FromRect(0, 0, 0.5, 0.5), EditorPanel.FromRect(0.5, 0.5, 0.5, 0.5)], reviewed: true);

        editor.SetCrop(0, new NormalizedRect(0, 0, 0.5, 0.5));

        Assert.Equal((50, 100), editor.PageSize(editor.Pages[0]));
        var panel = Assert.Single(editor.Pages[0].Panels);
        AssertPanel(panel, 0, 0, 1, 1);
    }

    [Fact]
    public void Combine_TwoPages_IsOnePageWithBothPanelsAndSplitRestoresThem()
    {
        var editor = CreateEditor();
        editor.SetPanels(0, [EditorPanel.FromRect(0, 0, 1, 0.5)], reviewed: true);
        editor.SetPanels(1, [EditorPanel.FromRect(0, 0.5, 1, 0.5)], reviewed: true);

        Assert.True(editor.CanCombine(0));
        editor.Combine(0);

        Assert.Equal(2, editor.Pages.Count);
        var combined = editor.Pages[0];
        Assert.Equal([0, 1], combined.Parts.Select(part => part.SourceIndex));
        Assert.Equal((200, 200), editor.PageSize(combined));
        Assert.True(combined.PanelsReviewed);
        AssertPanel(combined.Panels[0], 0, 0, 0.5, 0.5);
        AssertPanel(combined.Panels[1], 0.5, 0.5, 0.5, 0.5);
        Assert.False(editor.CanCombine(0));

        editor.Split(0);

        Assert.Equal(3, editor.Pages.Count);
        Assert.Equal(0, editor.Pages[0].Parts.Single().SourceIndex);
        Assert.Equal(1, editor.Pages[1].Parts.Single().SourceIndex);
        AssertPanel(editor.Pages[0].Panels.Single(), 0, 0, 1, 0.5);
        AssertPanel(editor.Pages[1].Panels.Single(), 0, 0.5, 1, 0.5);
    }

    [Fact]
    public void Combine_RightToLeft_PutsTheFirstPageOnTheRight()
    {
        var editor = CreateEditor(rightToLeft: true);

        editor.Combine(0);

        Assert.Equal([1, 0], editor.Pages[0].Parts.Select(part => part.SourceIndex));
        editor.Split(0);
        Assert.Equal(0, editor.Pages[0].Parts.Single().SourceIndex);
        Assert.Equal(1, editor.Pages[1].Parts.Single().SourceIndex);
    }

    [Fact]
    public void Combine_PagesOfDifferentHeight_ScalesToTheTallest()
    {
        var editor = CreateEditor(false, (100, 200), (50, 100));

        editor.Combine(0);

        Assert.Equal((200, 200), editor.PageSize(editor.Pages[0]));
    }

    [Fact]
    public void Split_SinglePage_CropsTwoHalvesInReadingOrder()
    {
        var editor = CreateEditor(false, (400, 300));
        editor.SetPanels(0, [EditorPanel.FromRect(0, 0, 0.5, 1), EditorPanel.FromRect(0.5, 0, 0.5, 1)], reviewed: true);

        editor.Split(0, 0.5);

        Assert.Equal(2, editor.Pages.Count);
        Assert.Equal(new NormalizedRect(0, 0, 0.5, 1), editor.Pages[0].Parts[0].Crop);
        Assert.Equal(new NormalizedRect(0.5, 0, 0.5, 1), editor.Pages[1].Parts[0].Crop);
        Assert.Equal((200, 300), editor.PageSize(editor.Pages[1]));
        AssertPanel(editor.Pages[0].Panels.Single(), 0, 0, 1, 1);
        AssertPanel(editor.Pages[1].Panels.Single(), 0, 0, 1, 1);
    }

    [Fact]
    public void DeleteAndMove_ChangeThePageOrder()
    {
        var editor = CreateEditor();

        editor.Move(0, 2);
        Assert.Equal([1, 2, 0], editor.Pages.Select(page => page.Parts[0].SourceIndex));

        editor.Delete([0, 2]);
        Assert.Equal([2], editor.Pages.Select(page => page.Parts[0].SourceIndex));

        editor.Undo();
        editor.Undo();
        Assert.Equal([0, 1, 2], editor.Pages.Select(page => page.Parts[0].SourceIndex));
    }

    [Fact]
    public void PanelOperations_InsertMoveSplitMergeRemove()
    {
        var editor = CreateEditor();
        editor.InsertPanel(0, EditorPanel.FromRect(0, 0.5, 1, 0.5));
        editor.InsertPanel(0, EditorPanel.FromRect(0, 0, 1, 0.5), at: 0);
        Assert.True(editor.Pages[0].PanelsReviewed);
        AssertPanel(editor.Pages[0].Panels[0], 0, 0, 1, 0.5);

        editor.MovePanel(0, 0, 1);
        AssertPanel(editor.Pages[0].Panels[1], 0, 0, 1, 0.5);

        editor.SplitPanel(0, 1, 0.5, vertical: true);
        Assert.Equal(3, editor.Pages[0].Panels.Count);
        AssertPanel(editor.Pages[0].Panels[1], 0, 0, 0.5, 0.5);
        AssertPanel(editor.Pages[0].Panels[2], 0.5, 0, 0.5, 0.5);

        editor.MergePanels(0, 1, 2);
        Assert.Equal(2, editor.Pages[0].Panels.Count);
        AssertPanel(editor.Pages[0].Panels[1], 0, 0, 1, 0.5);

        editor.RemovePanel(0, 0);
        AssertPanel(editor.Pages[0].Panels.Single(), 0, 0, 1, 0.5);
    }

    [Fact]
    public void SortRows_ReadsRowByRow()
    {
        var a = EditorPanel.FromRect(0, 0, 0.5, 0.5);
        var b = EditorPanel.FromRect(0.5, 0, 0.5, 0.4);
        var c = EditorPanel.FromRect(0, 0.6, 1, 0.4);

        Assert.Equal([a, b, c], ComicEditor.SortRows([c, b, a], rightToLeft: false));
        Assert.Equal([b, a, c], ComicEditor.SortRows([c, a, b], rightToLeft: true));
    }

    [Theory]
    [InlineData(4000, 6000, 1600, 2400)] // portrait page, portrait screen 1600x2400 (width limits)
    [InlineData(6000, 4000, 2400, 1600)] // a spread uses the screen sideways
    [InlineData(1000, 1500, 1000, 1500)] // never enlarged
    public void FitSize_ReducesToTheScreen(int width, int height, int expectedWidth, int expectedHeight)
    {
        var options = new EditorSaveOptions { MaxWidth = 1600, MaxHeight = 2400 };

        Assert.Equal((expectedWidth, expectedHeight), options.FitSize((width, height)));
    }

    [Fact]
    public void ScreenPresets_IncludeTheTestDevices()
    {
        Assert.Contains(ScreenPreset.KnownScreens, preset => preset is { Name: "OnePlus Pad 3", Width: 2400, Height: 3392 });
        Assert.Contains(ScreenPreset.KnownScreens, preset => preset is { Width: 2064, Height: 2752 });
        Assert.All(ScreenPreset.KnownScreens, preset => Assert.True(preset.Width < preset.Height));
    }
}
