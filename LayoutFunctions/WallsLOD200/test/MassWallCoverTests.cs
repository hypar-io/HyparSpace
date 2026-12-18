using Elements;
using Elements.Geometry;
using Newtonsoft.Json.Linq;

namespace WallsLOD200.Tests;

public class MassWallCoverTests
{
    private static readonly Guid L0 = Guid.NewGuid(), L1 = Guid.NewGuid(), L2 = Guid.NewGuid();
    private static readonly Guid BuildingId = Guid.NewGuid();

    [Fact]
    public void WallWithoutItsOwnParapet_TakesItsMassesParapet_OnTheTopStoryOnly()
    {
        var mass = Guid.NewGuid();
        var walls = new[]
        {
            Wall(mass, (0, 0), (10, 0), height: 6, parapet: 1),
            Wall(mass, (10, 10), (0, 10), height: 6),
        };

        var output = Walls(Run(walls, Mass(mass, (0, 0), (10, 10), L0, L2, 6)));

        // Each 6 m wall splits into a 3 m piece on L0 and a 3 m + 1 m piece on L1.
        // With the vertical join (#119), the 3 m and 4 m pieces join into one 7 m wall.
        Assert.Equal(new[] { 7.0, 7.0 }, output.Select(w => w.Height).OrderBy(h => h));
    }

    [Fact]
    public void WallStoppingBelowItsMassesTop_HasNoParapet()
    {
        var mass = Guid.NewGuid();
        var wall = Wall(mass, (0, 0), (10, 0), height: 3, parapet: 1);
        wall.AdditionalProperties["Top Level"] = L1.ToString();

        var output = Walls(Run([wall], Mass(mass, (0, 0), (10, 10), L0, L2, 6)));

        Assert.Equal(3.0, Assert.Single(output).Height);
    }

    [Theory]
    // The tower flush with the podium's corner.
    [InlineData(0.0, false)]
    // The tower 0.15 m along the 0.2 m podium wall: the stretch before it is shorter than the wall is thick.
    [InlineData(0.15, false)]
    // The podium's top level is the first of two levels at 3 m, the one the per-level merge reads, and the tower mass stands on the other.
    [InlineData(0.0, true)]
    public void PodiumParapet_StopsUnderTheTowerOnIt(double towerStart, bool podiumTopSharesTheTowersElevation)
    {
        var podium = Guid.NewGuid();
        var tower = Guid.NewGuid();
        var sameElevationAsL1 = Guid.NewGuid();
        var walls = new[] { Wall(podium, (0, 0), (10, 0), height: 3, parapet: 1), Wall(tower, (towerStart, 0), (5, 0), height: 3, level: podiumTopSharesTheTowersElevation ? sameElevationAsL1 : L1) };

        var output = Walls(Run(walls, podiumTopSharesTheTowersElevation ? [new Level(3, 3, null, id: sameElevationAsL1)] : [],
            Mass(podium, (0, 0), (10, 10), L0, podiumTopSharesTheTowersElevation ? sameElevationAsL1 : L1, 3),
            Mass(tower, (towerStart, 0), (5, 10), L1, L2, 3)));

        var pieces = OnL0(output);
        Assert.Equal(2, pieces.Count);
        // With the vertical join (#119), the stretch under the tower joins the tower's wall above it where their lines match.
        Assert.Contains(pieces, p => (p.Height == 3 || p.Height == 6) && Spans(p.Line, 0, 5));
        Assert.Contains(pieces, p => p.Height == 4 && Spans(p.Line, 5, 10));
    }

    [Fact]
    public void FaceTwoMassesShare_HasNoWall()
    {
        var west = Guid.NewGuid();
        var east = Guid.NewGuid();
        var walls = new[]
        {
            Wall(west, (0, 0), (10, 0), height: 6),
            Wall(west, (10, 0), (10, 10), height: 6),
            Wall(east, (10, 10), (10, 0), height: 6),
            Wall(east, (10, 0), (20, 0), height: 6),
        };

        var output = Walls(Run(walls,
            Mass(west, (0, 0), (10, 10), L0, L2, 6),
            Mass(east, (10, 0), (20, 10), L0, L2, 6)));

        Assert.Empty(OnFace(output, 10));
        // The two south walls merge into one on each story, and the vertical join (#119) joins the stories.
        Assert.Single(output);
    }

    [Theory]
    // 5 mm apart: the editor joins footprints closer than 2 cm, so the faces are one shared face with no wall.
    [InlineData(0.005, 0)]
    // 5 cm apart: two faces, each with its wall. The two 0.2 m walls overlap in the gap, so the per-level merge makes them one.
    [InlineData(0.05, 1)]
    public void FacesOfTwoMassesOfABuilding_ShareOnlyWithinTheContactTolerance(double gap, int wallsOnTheFaces)
    {
        var west = Guid.NewGuid();
        var east = Guid.NewGuid();
        var walls = new[] { Wall(west, (10, 0), (10, 10), height: 3), Wall(east, (10 + gap, 10), (10 + gap, 0), height: 3) };

        var output = Walls(Run(walls,
            Mass(west, (0, 0), (10, 10), L0, L1, 3),
            Mass(east, (10 + gap, 0), (20, 10), L0, L1, 3)));

        Assert.Equal(wallsOnTheFaces, output.Count);
    }

    [Fact]
    public void FacesFlushAcrossTwoOverlappingMasses_KeepTheirWalls()
    {
        var west = Guid.NewGuid();
        var east = Guid.NewGuid();
        // The masses overlap from x = 8 to 10, and their south faces are flush along y = 0.
        var walls = new[] { Wall(west, (0, 0), (10, 0), height: 3), Wall(east, (8, 0), (18, 0), height: 3) };

        var output = Walls(Run(walls,
            Mass(west, (0, 0), (10, 10), L0, L1, 3),
            Mass(east, (8, 0), (18, 10), L0, L1, 3)));

        var south = Assert.Single(output);
        Assert.True(Spans(south.CenterLine.TransformedLine(south.Transform), 0, 18));
    }

    [Fact]
    public void FaceTwoMassesShare_HasAWallOnlyAboveTheLowerMass()
    {
        var tall = Guid.NewGuid();
        var low = Guid.NewGuid();
        var walls = new[] { Wall(tall, (10, 0), (10, 10), height: 6), Wall(low, (10, 10), (10, 0), height: 3) };

        var output = Walls(Run(walls,
            Mass(tall, (0, 0), (10, 10), L0, L2, 6),
            Mass(low, (10, 0), (20, 10), L0, L1, 3)));

        var face = Assert.Single(OnFace(output, 10));
        Assert.Equal(3, face.Transform.Origin.Z, 6);
    }

    [Fact]
    public void FaceMassesOfTwoBuildingsShare_HasTheirWallsMergedIntoOne()
    {
        var west = Guid.NewGuid();
        var east = Guid.NewGuid();
        var walls = new[] { Wall(west, (10, 0), (10, 10), height: 3), Wall(east, (10, 10), (10, 0), height: 3) };

        var output = Walls(Run(walls,
            Mass(west, (0, 0), (10, 10), L0, L1, 3),
            Mass(east, (10, 0), (20, 10), L0, L1, 3, building: Guid.NewGuid())));

        Assert.Single(OnFace(output, 10));
    }

    [Fact]
    public void WallInsideAnotherMassOfTheBuilding_IsRemoved()
    {
        var west = Guid.NewGuid();
        var east = Guid.NewGuid();
        // The masses overlap from x = 8 to 10.
        var walls = new[] { Wall(west, (10, 0), (10, 10), height: 3), Wall(east, (8, 10), (8, 0), height: 3) };

        var output = Walls(Run(walls,
            Mass(west, (0, 0), (10, 10), L0, L1, 3),
            Mass(east, (8, 0), (18, 10), L0, L1, 3)));

        Assert.Empty(output);
    }

    [Fact]
    public void RemovedBuildingWall_IsDropped_RemovedSpaceWallIsNot()
    {
        var mass = Guid.NewGuid();
        var removed = Wall(mass, (0, 0), (10, 0), height: 3);
        removed.Thickness = 0;
        var spaceWall = new StandardWall(new Line(new Vector3(0, 20), new Vector3(10, 20)), 0, 3, wallsVersion: "4");
        spaceWall.AdditionalProperties["Level"] = L0.ToString();

        var output = Walls(Run([removed, spaceWall], Mass(mass, (0, 0), (10, 10), L0, L1, 3)));

        var kept = Assert.Single(output);
        Assert.Equal(20, kept.CenterLine.TransformedLine(kept.Transform).Start.Y, 6);
    }

    [Fact]
    public void UnreadableCoverOutline_LeavesTheWallAtStoryHeightWithAWarning()
    {
        var podium = Guid.NewGuid();
        var tower = Guid.NewGuid();
        var towerWall = Wall(tower, (0, 0), (5, 0), height: 3, level: L1);
        towerWall.AdditionalProperties["Boundary"] = JObject.FromObject(new { Vertices = Enumerable.Repeat(new Vector3(1, 1), 3) });

        var run = Run([Wall(podium, (0, 0), (10, 0), height: 3, parapet: 1), towerWall],
            Mass(podium, (0, 0), (10, 10), L0, L1, 3),
            Mass(tower, (0, 0), (5, 10), L1, L2, 3));

        Assert.Equal(3.0, Assert.Single(OnL0(Walls(run))).Height);
        Assert.Contains(run.Warnings, warning => warning.Contains("has no parapet"));
    }

    [Fact]
    public void WallsWithoutConceptualMass_HaveTheirStoryHeight()
    {
        var output = Walls(Run([Wall(Guid.NewGuid(), (0, 0), (10, 0), height: 3, parapet: 1)]));

        Assert.Equal(3.0, Assert.Single(output).Height);
    }

    [Fact]
    public void LowerMassParapet_StopsAtTheOuterFaceOfTheTallerMassWallBesideIt()
    {
        var tall = Guid.NewGuid();
        var low = Guid.NewGuid();
        // Two stories from y = 0 to 10 and one story from 10 to 20, sharing y = 10. The editor runs each wall's ends past its
        // mass's corners, and the tall mass's wall on the shared face stands above the low roof from y = 10 to 10.2.
        var walls = new[]
        {
            Wall(tall, (10, 0), (10, 10), height: 6, pastCorners: true),
            Wall(tall, (10, 10), (0, 10), height: 6, pastCorners: true),
            Wall(low, (10, 10), (10, 20), height: 3, parapet: 1, pastCorners: true),
            Wall(low, (0, 10), (10, 10), height: 3, pastCorners: true),
        };

        var output = Walls(Run(walls, Mass(tall, (0, 0), (10, 10), L0, L2, 6), Mass(low, (0, 10), (10, 20), L0, L1, 3)));

        var parapet = Assert.Single(OnL0(output), piece => piece.Height == 4);
        Assert.Equal(10.2, Math.Min(parapet.Line.Start.Y, parapet.Line.End.Y), 6);
    }

    private static bool Spans(Line line, double fromX, double toX) =>
        Math.Abs(Math.Min(line.Start.X, line.End.X) - fromX) < 1e-6 && Math.Abs(Math.Max(line.Start.X, line.End.X) - toX) < 1e-6;

    /// <summary>The walls along x = <paramref name="x"/>, within 0.3 m.</summary>
    private static List<StandardWall> OnFace(List<StandardWall> walls, double x) => walls.Where(w =>
    {
        var line = w.CenterLine.TransformedLine(w.Transform);
        return Math.Abs(line.Start.X - line.End.X) < 1e-6 && Math.Abs(line.Start.X - x) < 0.3;
    }).ToList();

    private static List<(Line Line, double Height)> OnL0(List<StandardWall> walls) =>
        walls.Where(w => w.Transform.Origin.Z < 1).Select(w => (w.CenterLine.TransformedLine(w.Transform), w.Height)).ToList();

    /// <summary>
    /// A wall on its mass's edge from <paramref name="start"/> to <paramref name="end"/>, the mass on its left, placed as the editor
    /// places a building wall: its inner face on the edge, so it stands outside the mass, with that outline as its `Boundary`.
    /// </summary>
    private static StandardWall Wall(Guid mass, (double X, double Y) start, (double X, double Y) end, double height, double? parapet = null, Guid? level = null, bool pastCorners = false)
    {
        const double thickness = 0.2;
        var a = new Vector3(start.X, start.Y);
        var b = new Vector3(end.X, end.Y);
        var direction = (b - a).Unitized();
        if (pastCorners)
        {
            a -= direction * (thickness / 2);
            b += direction * (thickness / 2);
        }
        var outward = new Vector3(direction.Y, -direction.X);
        var wall = new StandardWall(new Line(a + outward * (thickness / 2), b + outward * (thickness / 2)), thickness, height, wallsVersion: "4");
        wall.AdditionalProperties["Parent"] = mass.ToString();
        wall.AdditionalProperties["Level"] = (level ?? L0).ToString();
        wall.AdditionalProperties["Boundary"] = JObject.FromObject(new Polygon(a, b, b + outward * thickness, a + outward * thickness));
        if (parapet.HasValue)
        {
            wall.AdditionalProperties[MassWallCover.ParapetHeightKey] = parapet.Value;
        }
        return wall;
    }

    private static JObject Mass(Guid id, (double X, double Y) min, (double X, double Y) max, Guid level, Guid topLevel, double height, Guid? building = null)
    {
        var corners = new[] { (min.X, min.Y), (max.X, min.Y), (max.X, max.Y), (min.X, max.Y) };
        return new JObject
        {
            ["discriminator"] = "Elements.ConceptualMass",
            ["Id"] = id.ToString(),
            ["Name"] = "Mass",
            ["Transform"] = JObject.FromObject(new Transform()),
            ["Parent"] = (building ?? BuildingId).ToString(),
            ["Level"] = level.ToString(),
            ["Top Level"] = topLevel.ToString(),
            ["Height"] = height,
            ["Boundary"] = new JObject
            {
                ["Perimeter"] = new JObject { ["Vertices"] = new JArray(corners.Select(c => new JObject { ["X"] = c.Item1, ["Y"] = c.Item2, ["Z"] = 0 })) },
                ["Voids"] = new JArray(),
            },
        };
    }

    private static List<StandardWall> Walls(WallsLOD200Outputs output) => output.Model.AllElementsOfType<StandardWall>().ToList();

    private static WallsLOD200Outputs Run(StandardWall[] walls, params JObject[] masses) => Run(walls, [], masses);

    /// <summary>Runs the function on <paramref name="walls"/>, levels L0, L1 and L2 3 m apart after <paramref name="extraLevels"/>, and <paramref name="masses"/> in one building.</summary>
    private static WallsLOD200Outputs Run(StandardWall[] walls, Level[] extraLevels, params JObject[] masses)
    {
        var wallModel = new Model();
        wallModel.AddElements(walls);
        var levels = new Model();
        levels.AddElements(extraLevels);
        levels.AddElement(new Level(0, 3, null, id: L0));
        levels.AddElement(new Level(3, 3, null, id: L1));
        levels.AddElement(new Level(6, 3, null, id: L2));
        var models = new Dictionary<string, Model>
        {
            ["Walls"] = Model.FromJson(wallModel.ToJson()),
            ["Levels"] = Model.FromJson(levels.ToJson()),
        };
        if (masses.Length > 0)
        {
            var buildings = masses.Select(mass => (string)mass["Parent"]!).Distinct().Select(id => new JObject
            {
                ["discriminator"] = "Elements.Building",
                ["Id"] = id,
                ["Name"] = "Building",
                ["Transform"] = JObject.FromObject(new Transform()),
            });
            var json = new JObject
            {
                ["Transform"] = JObject.FromObject(new Transform()),
                ["Elements"] = new JObject(masses.Concat(buildings).Select(e => new JProperty((string)e["Id"]!, e))),
            };
            models["Conceptual Mass"] = Model.FromJson(json.ToString());
        }

        return WallsLOD200.Execute(models, new WallsLOD200Inputs(new Dictionary<string, string>(), "", "", ""));
    }
}
