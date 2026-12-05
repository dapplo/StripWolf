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

namespace StripWolf.PanelBench;

public readonly record struct Match(int ExpectedIndex, int DetectedIndex, double Iou);

/// <summary>
/// The comparison of the detected panels of one page with the expected panels.
/// </summary>
public sealed record PageScore(string Comic, string Page, int Expected, int Detected, IReadOnlyList<Match> Matches)
{
    /// <summary>IoU a detected panel needs to count as found.</summary>
    public const double MatchIou = 0.5;


    public int Found => Matches.Count;

    public double MeanIou => Matches.Count == 0 ? 0 : Matches.Average(match => match.Iou);

    /// <summary>
    /// All panels found and nothing extra. What counts is the number and order of the panels, a few pixels more or less
    /// around a panel don't matter, so a match (IoU of at least <see cref="MatchIou"/>) is enough.
    /// </summary>
    public bool IsCorrect => Expected == Detected && Found == Expected;

    /// <summary>
    /// Usable for reading: every expected panel found, either alone or together with neighbouring panels in one
    /// detected box (the union of the neighbours matches it), and nothing extra. Correct pages are usable too.
    /// </summary>
    public bool IsUsable { get; init; }

    /// <summary>Correct and also in the expected reading order.</summary>
    public bool IsCorrectInOrder => IsCorrect &&
        Matches.OrderBy(match => match.DetectedIndex).Select(match => match.ExpectedIndex).SequenceEqual(Enumerable.Range(0, Expected));
}

public static class Scoring
{
    /// <summary>
    /// Greedy one to one matching of the panels with the highest IoU first.
    /// </summary>
    public static List<Match> MatchPanels(IReadOnlyList<Box> expected, IReadOnlyList<Box> detected, double minIou)
    {
        var pairs = new List<Match>();
        for (int e = 0; e < expected.Count; e++)
        {
            for (int d = 0; d < detected.Count; d++)
            {
                double iou = expected[e].IntersectionOverUnion(detected[d]);
                if (iou >= minIou)
                {
                    pairs.Add(new Match(e, d, iou));
                }
            }
        }

        var usedExpected = new HashSet<int>();
        var usedDetected = new HashSet<int>();
        var matches = new List<Match>();
        foreach (var pair in pairs.OrderByDescending(pair => pair.Iou))
        {
            if (usedExpected.Contains(pair.ExpectedIndex) || usedDetected.Contains(pair.DetectedIndex))
            {
                continue;
            }

            usedExpected.Add(pair.ExpectedIndex);
            usedDetected.Add(pair.DetectedIndex);
            matches.Add(pair);
        }

        return matches;
    }

    public static PageScore ScorePage(string comic, string page, IReadOnlyList<Box> expected, IReadOnlyList<Box> detected)
    {
        var score = new PageScore(comic, page, expected.Count, detected.Count, MatchPanels(expected, detected, PageScore.MatchIou));
        return score with { IsUsable = score.IsCorrect || IsMergedNeighbours(expected, detected) };
    }

    /// <summary>
    /// Every expected panel lies mostly inside one detected box, the panels of each detected box together match it
    /// (IoU of their union box at least <see cref="PageScore.MatchIou"/>) and no other panel lies inside that union: the
    /// only errors are neighbouring panels detected as one. A single box for a page of several panels doesn't count.
    /// </summary>
    public static bool IsMergedNeighbours(IReadOnlyList<Box> expected, IReadOnlyList<Box> detected)
    {
        if (expected.Count < 2 || detected.Count < 2)
        {
            return false;
        }

        var groups = detected.Select(_ => new List<int>()).ToList();
        for (int e = 0; e < expected.Count; e++)
        {
            int best = Enumerable.Range(0, detected.Count).MaxBy(d => Intersection(expected[e], detected[d]));
            if (Intersection(expected[e], detected[best]) < 0.5 * expected[e].Area)
            {
                return false;
            }

            groups[best].Add(e);
        }

        for (int d = 0; d < detected.Count; d++)
        {
            if (groups[d].Count == 0)
            {
                return false;
            }

            var members = groups[d].Select(e => expected[e]).ToList();
            double x0 = members.Min(box => box.X), y0 = members.Min(box => box.Y);
            var union = new Box(x0, y0, members.Max(box => box.X + box.W) - x0, members.Max(box => box.Y + box.H) - y0);
            if (union.IntersectionOverUnion(detected[d]) < PageScore.MatchIou)
            {
                return false;
            }

            if (Enumerable.Range(0, expected.Count).Any(e => !groups[d].Contains(e) && Intersection(expected[e], union) > 0.5 * expected[e].Area))
            {
                return false;
            }
        }

        return true;
    }

    private static double Intersection(Box a, Box b) =>
        Math.Max(0, Math.Min(a.X + a.W, b.X + b.W) - Math.Max(a.X, b.X)) * Math.Max(0, Math.Min(a.Y + a.H, b.Y + b.H) - Math.Max(a.Y, b.Y));

    /// <summary>
    /// Whether two detection results of (variants of) the same page are practically the same.
    /// </summary>
    public static bool IsSameResult(IReadOnlyList<Box> first, IReadOnlyList<Box> second, double minIou = 0.85)
    {
        if (first.Count != second.Count)
        {
            return false;
        }

        return MatchPanels(first, second, minIou).Count == first.Count;
    }
}
