using Elements.Geometry;

namespace WallsLOD200.Tests;

public class OverlapIndexTest
{
    /* ------------------------------------------------------------------ */
    /* 1 ▸ collinear, same direction – must group                         */
    /* ------------------------------------------------------------------ */
    [Fact]
    public void CollinearSegmentsOverlap_AreGrouped()
    {
        var idx = new OverlapIndex<int>();

        idx.AddItem(1,
            new Line(new Vector3(0, 0, 0), new Vector3(1, 1, 0)), 0.10);
        idx.AddItem(2,
            new Line(new Vector3(0.5, 0.5, 0), new Vector3(2, 2, 0)), 0.10);

        var groups = idx.GetOverlapGroups();

        Assert.Single(groups);                  // 1 group
        Assert.Equal([1, 2], groups[0].Items);
    }

    /* ------------------------------------------------------------------ */
    /* 2 ▸ antiparallel but collinear – must still group                   */
    /* ------------------------------------------------------------------ */
    [Fact]
    public void AntiParallelSegmentsOverlap_AreGrouped()
    {
        var idx = new OverlapIndex<string>();

        idx.AddItem("A", new Line((0, 0, 0), (1, 0, 0)), 0.05);
        idx.AddItem("B", new Line((2, 0, 0), (1, 0, 0)), 0.05); // reversed

        var g = idx.GetOverlapGroups().Select(g => g.Items).ToList();

        Assert.Single(g);
        Assert.Contains("A", g[0]);
        Assert.Contains("B", g[0]);
    }

    /* ------------------------------------------------------------------ */
    /* 3 ▸ variable thickness bridges gap in offset                       */
    /* ------------------------------------------------------------------ */
    [Fact]
    public void ThickAndThinSegments_StillGroupWhenStripsOverlap()
    {
        var idx = new OverlapIndex<int>();

        idx.AddItem(1, new Line((0, 0, 0), (1, 0, 0)), 0.20);   // y = 0
        idx.AddItem(2, new Line((0, 0.25, 0), (1, 0.25, 0)), 0.60); // y = 0.25

        var g = idx.GetOverlapGroups();

        Assert.Single(g);
        Assert.Equal([1, 2], g[0].Items);
    }

    /* ------------------------------------------------------------------ */
    /* 4 ▸ same infinite line but disjoint intervals – two singletons     */
    /* ------------------------------------------------------------------ */
    [Fact]
    public void DisjointIntervals_ReturnSeparateSingletonGroups()
    {
        var idx = new OverlapIndex<int>();

        idx.AddItem(1, new Line((0, 0, 0), (1, 0, 0)), 0.10);
        idx.AddItem(2, new Line((5, 0, 0), (6, 0, 0)), 0.10);

        var groups = idx.GetOverlapGroups().Select(g => g.Items).ToList();

        Assert.Equal(2, groups.Count);                    // one per segment
        Assert.Contains(groups, g => g.Count == 1 && g[0] == 1);
        Assert.Contains(groups, g => g.Count == 1 && g[0] == 2);
    }

    /* ------------------------------------------------------------------ */
    /* 5 ▸ real-world data set                                           */
    /* ------------------------------------------------------------------ */
    [Fact]
    public void VariableThicknessOverlaps_AreGroupedCorrectly()
    {
        var lines = new[] {
            new Line((-11.551756, -0.472737, 0), (-7.760806, -0.472737, 0)), // 0
            new Line((-7.760806, -0.472737, 0), (-7.760806,  3.318213, 0)), // 1
            new Line((-7.760806,  3.318213, 0), (-11.551756, 3.318213, 0)), // 2
            new Line((-11.551756, 3.318213, 0), (-11.551756,-0.472737, 0)), // 3
            new Line((-7.598881, -0.472737, 0), (-3.646006, -0.472737, 0)), // 4
            new Line((-3.646006, -0.472737, 0), (-3.646006,  3.318213, 0)), // 5
            new Line((-3.646006,  3.318213, 0), (-7.598881,  3.318213, 0)), // 6
            new Line((-7.598881,  3.318213, 0), (-7.598881, -0.472737, 0))  // 7 ★ thicker
        };

        var thickness = new[] { 0.13335, 0.13335, 0.13335, 0.13335,
                                0.13335, 0.13335, 0.13335, 0.4572 };

        var idx = new OverlapIndex<Line>();
        for (int i = 0; i < lines.Length; i++)
            idx.AddItem(lines[i], lines[i], thickness[i]);

        var groups = idx.GetOverlapGroups();

        // 8 segments → 1 merged pair (1 & 7) + 6 singletons
        Assert.Equal(7, groups.Count);

        // find the pair-group
        var pair = groups.Select(g => g.Items).Single(g => g.Count == 2 &&
                                      g.Contains(lines[1]) &&
                                      g.Contains(lines[7]));
        Assert.NotNull(pair);
    }

    [Fact]
    public void VariableThicknessOverlaps_SplitCorrectly()
    {
        var inputFatLines = new[] {
            (new Line((0,0), (2,2)), 0.1),
            (new Line((1,1), (3,3)), 0.3),
            (new Line((3,3), (5,5)), 0.3),
            (new Line((7,7), (9,9)), 0.1),
        };

        // Diagonal but looks like this:
        // 0  1  2  3  4  5  6  7  8  9
        //    ------+------
        // =======              =======
        //    ------+------
        //
        // So we want two merge groups,
        // and the first merge group should have two fat lines:
        // 0-1 at 0.1, and 1-5 at 0.3.


        var idx = new OverlapIndex<Line>();
        foreach (var (line, thickness) in inputFatLines)
        {
            idx.AddItem(line, line, thickness);
        }

        var groups = idx.GetOverlapGroups();
        Assert.Equal(2, groups.Count);
        // One of the groups is a single line
        var groupsSorted = groups.OrderBy((g) => g.Items.Count);
        var singleGroup = groupsSorted.First();
        Assert.Single(singleGroup.Items);
        // The other is the other three lines
        var pairGroup = groupsSorted.Skip(1).First();
        Assert.Equal(3, pairGroup.Items.Count);
        // There should be two resulting fat lines from the group merged from 3 input lines
        var fatLines = pairGroup.FatLines;
        Assert.Equal(2, fatLines.Count);
        var fatlinesOrdered = fatLines.OrderBy((l) => l.Thickness);
        // One is from (0,0) to (1,1) with thickness 0.1
        var fatline1 = fatlinesOrdered.First();
        Assert.Equal(0.1, fatline1.Thickness);

        Assert.True(new Line((0, 0), (1, 1)).Equals(fatline1.Centerline));
        // The other is from (1,1) to (5,5) with thickness 0.3
        var fatline2 = fatlinesOrdered.Last();
        Assert.Equal(0.3, fatline2.Thickness);
        Assert.True(new Line((1, 1), (5, 5)).Equals(fatline2.Centerline));
    }

    [Fact]
    public void SlightAngleTolerance_StillGroups()
    {
        var lines = new Line[] {
        new((-4.287484, 4.802104, 0), (-4.287634, 5.929903, 0)),
        new((-4.287484, 2.138953, 0), (-4.287484, 4.802104, 0)),
        new((-4.287543, -1.651997, 0), (-4.287484, -0.524196, 0)),
        new((-4.287484, -0.524194, 0), (-4.287484, 2.138953, 0))
    };

        var idx = new OverlapIndex<Line>(0.001, 0.335);
        foreach (var line in lines)
        {
            idx.AddItem(line, line, 0.335);
        }

        var groups = idx.GetOverlapGroups();
        Assert.Single(groups);

    }

    [Fact]
    public void OverlapIndex_DoesNotMergeFatLinesSeparatedByGap()
    {
        var inputFatLines = new (Line line, double thickness)[]
            {
                // Fatlines that touch edge to edge
                (new Line((-1,1), (-1, 5)), 2),
                (new Line((1,1), (1, 5)), 2),

                // Fatlines with a 1 unit gap between their edges
                (new Line((-1,-5), (-1, 0)), 1),
                (new Line((1,-5), (1, 0)), 1),
            };

        var idx = new OverlapIndex<Line>();
        foreach (var (line, thickness) in inputFatLines)
        {
            idx.AddItem(line, line, thickness);
        }

        var groups = idx.GetOverlapGroups();
        Assert.Equal(3, groups.Count);
    }

    [Fact]
    public void OverlapIndex_DoesNotMergeFatLinesOnMinorOverlap()
    {
        var inputFatLines = new (Line line, double thickness)[]
            {
                // Fatlines that just barely overlap on edge
                (new Line((0,0), (0, 5)), .1),
                (new Line((0.08,-5), (0.08, 0)), .1),
            };

        var idx = new OverlapIndex<Line>();
        foreach (var (line, thickness) in inputFatLines)
        {
            idx.AddItem(line, line, thickness);
        }

        var groups = idx.GetOverlapGroups();
        Assert.Equal(2, groups.Count);
    }

    [Fact]
    public void Absorbs_Thin_OverlapSegments()
    {
        var inputWalls = new Elements.StandardWall[]
        {
            new Elements.StandardWall(new Line((1.100000, 1.112500, 0.000000), (1.100000, 2.262500, 0.000000)), 0.200000, 3.048000, null, wallsVersion: "3"),
            new Elements.StandardWall(new Line((1.100000, 2.287500, 0.000000), (1.100000, 3.350000, 0.000000)), 0.200000, 3.048000, null, wallsVersion: "3"),
            new Elements.StandardWall(new Line((1.137500, 3.350000, 0.000000), (1.137500, -0.000000, 0.000000)), 0.125000, 3.048000, null, wallsVersion: "3"),
            new Elements.StandardWall(new Line((1.100000, 1.087500, 0.000000), (0.000000, 1.087500, 0.000000)), 0.175000, 3.048000, null, wallsVersion: "3"),
            new Elements.StandardWall(new Line((1.100000, 2.262500, 0.000000), (0.000000, 2.262500, 0.000000)), 0.175000, 3.048000, null, wallsVersion: "3"),
            new Elements.StandardWall(new Line((0.000000, 1.112500, 0.000000), (1.100000, 1.112500, 0.000000)), 0.125000, 3.048000, null, wallsVersion: "3"),
            new Elements.StandardWall(new Line((1.100000, -0.000000, 0.000000), (1.100000, 1.087500, 0.000000)), 0.200000, 3.048000, null, wallsVersion: "3"),
            new Elements.StandardWall(new Line((0.000000, 2.287500, 0.000000), (1.100000, 2.287500, 0.000000)), 0.125000, 3.048000, null, wallsVersion: "3"),
        };

        var idx = new OverlapIndex<Elements.StandardWall>();
        foreach (var wall in inputWalls)
        {
            var transformedLine = wall.CenterLine.TransformedLine(wall.Transform);
            idx.AddItem(wall, transformedLine, wall.Thickness);
        }

        var groups = idx.GetOverlapGroups();
        Assert.Equal(3, groups.Count);
        var total = groups.Sum(g => g.FatLines.Count);
        Assert.Equal(3, groups.Sum(g => g.FatLines.Count));

        var lines = new (Line line, double thickness)[] {
           (new((0,0), (1,0)), 0.2),
           (new ((0.5, 0), (1.5, 0)), 0.05),
           (new ((1.01, 0), (2, 0)), 0.2),
        };

        var idxLines = new OverlapIndex<Line>();
        foreach (var (line, thickness) in lines)
        {
            idxLines.AddItem(line, line, thickness);
        }

        var lineGroups = idxLines.GetOverlapGroups();
        Assert.Single(lineGroups);
        var group = lineGroups.First();
        Assert.Single(group.FatLines);
    }

    [Fact]
    public void OverlappingSegmentsOfDifferentHeights_SplitWhereTheGreaterHeightStarts()
    {
        var idx = new OverlapIndex<int>();
        idx.AddItem(1, new Line((0, 0, 0), (2, 0, 0)), 0.2, 3);
        idx.AddItem(2, new Line((1, 0, 0), (3, 0, 0)), 0.2, 4);

        var fatLines = Assert.Single(idx.GetOverlapGroups()).FatLines.OrderBy(l => l.Height).ToList();

        Assert.Equal(2, fatLines.Count);
        Assert.Equal(3, fatLines[0].Height);
        Assert.Equal(1, fatLines[0].Centerline.Length(), 6);
        Assert.Equal(4, fatLines[1].Height);
        Assert.Equal(2, fatLines[1].Centerline.Length(), 6);
    }

    [Fact]
    public void SliceShorterThanItIsThick_BetweenTwoHeights_LeavesNoGap()
    {
        // 0.15 m of item 1 alone, then item 2 (taller) from 0.15 on: the first slice is shorter than the 0.2 m thickness.
        var idx = new OverlapIndex<int>();
        idx.AddItem(1, new Line((0, 0, 0), (2, 0, 0)), 0.2, 3);
        idx.AddItem(2, new Line((0.15, 0, 0), (2, 0, 0)), 0.2, 4);

        var fatLine = Assert.Single(Assert.Single(idx.GetOverlapGroups()).FatLines);

        Assert.Equal(4, fatLine.Height);
        Assert.Equal(2, fatLine.Centerline.Length(), 6);
    }

    [Fact]
    public void SliceShorterThanItIsThick_InTheMiddle_StartsTheNextFatLine()
    {
        var idx = new OverlapIndex<int>();
        idx.AddItem(1, new Line((0, 0, 0), (1, 0, 0)), 0.2, 3);
        idx.AddItem(2, new Line((1, 0, 0), (1.1, 0, 0)), 0.2, 5);
        idx.AddItem(3, new Line((1.1, 0, 0), (2, 0, 0)), 0.2, 4);

        var fatLines = Assert.Single(idx.GetOverlapGroups()).FatLines.OrderBy(l => l.Height).ToList();

        Assert.Equal(2, fatLines.Count);
        Assert.Equal(1, fatLines[0].Centerline.Length(), 6);
        Assert.Equal(1, fatLines[1].Centerline.Length(), 6);
    }

    [Fact]
    public void SliceShorterThanItIsThick_AtTheEnd_EndsTheOpenFatLine()
    {
        // Item 2 (taller) ends 0.05 m before item 1 does: the last slice is shorter than the 0.2 m thickness.
        var idx = new OverlapIndex<int>();
        idx.AddItem(1, new Line((0, 0, 0), (2, 0, 0)), 0.2, 3);
        idx.AddItem(2, new Line((0, 0, 0), (1.95, 0, 0)), 0.2, 4);

        var fatLine = Assert.Single(Assert.Single(idx.GetOverlapGroups()).FatLines);

        Assert.Equal(2, fatLine.Centerline.Length(), 6);
    }
}
