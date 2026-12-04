using Elements;
using Elements.Geometry;

namespace WallsLOD200.Tests;

public class JoinVerticalStacksTest
{
    private static StandardWall Wall(double x0, double x1, int level, double thickness = 0.135) =>
        new(new Line((x0, 0, 0), (x1, 0, 0)), thickness, 3, null, new Transform().Moved(0, 0, level * 3.0));

    [Fact]
    public void StackChangesAlongWall_SplitsAtLevel()
    {
        // L1 and L2 run 0-10 m, L3 runs 0-6 m, L4 runs 2-6 m (the design doc's example).
        var walls = new[] { Wall(0, 10, 0), Wall(10, 0, 1), Wall(0, 6, 2), Wall(2, 6, 3) };

        var result = WallsLOD200.JoinVerticalStacks(walls)
            .Select(w => (w.Transform.Origin.Z, w.Height, w.CenterLine.Length()))
            .OrderBy(t => t.Z).ToList();

        Assert.Equal([(0.0, 6.0, 10.0), (6.0, 3.0, 6.0), (9.0, 3.0, 4.0)], result);
    }

    [Fact]
    public void DifferentThickness_DoesNotJoin()
    {
        var result = WallsLOD200.JoinVerticalStacks([Wall(0, 10, 0), Wall(0, 10, 1, 0.2)]);
        Assert.Equal(2, result.Count);
    }

    [Fact]
    public void GapBetweenLevels_DoesNotJoin()
    {
        var result = WallsLOD200.JoinVerticalStacks([Wall(0, 10, 0), Wall(0, 10, 2)]);
        Assert.Equal(2, result.Count);
    }

    private static readonly List<Level> Levels = Enumerable.Range(0, 5).Select(i => new Level(i * 3.0, 3, null)).ToList();

    /// <summary>A wall drawn on one level, from (x0, y) to (x1, y).</summary>
    private static StandardWall OnLevel(double x0, double x1, double y, int level, double height = 3, double thickness = 0.135)
    {
        // wallsVersion lets the constructor accept thickness 0, the way Hypar stores a removed wall.
        var w = new StandardWall(new Line((x0, y, 0), (x1, y, 0)), thickness, height, null,
                                 new Transform().Moved(0, 0, Levels[level].Elevation), wallsVersion: "4");
        w.AdditionalProperties["Level"] = Levels[level].Id.ToString();
        return w;
    }

    /// <summary>Run the whole function on these walls and five 3 m levels; read back (Y, Z, height, length, thickness).</summary>
    private static List<(double Y, double Z, double H, double L, double T)> Execute(params StandardWall[] wallsIn)
    {
        var walls = new Model();
        walls.AddElements(wallsIn);
        var levelModel = new Model();
        levelModel.AddElements(Levels);
        var models = new Dictionary<string, Model>
        {
            ["Walls"] = Model.FromJson(walls.ToJson()),
            ["Levels"] = Model.FromJson(levelModel.ToJson()),
        };
        var output = WallsLOD200.Execute(models, new WallsLOD200Inputs(new Dictionary<string, string>(), "", "", ""));
        return output.Model.AllElementsOfType<StandardWall>()
            .Select(w => (Math.Round(w.CenterLine.Start.Y, 6), w.Transform.Origin.Z, Math.Round(w.Height, 6), Math.Round(w.CenterLine.Length(), 6), Math.Round(w.Thickness, 6)))
            .OrderBy(t => t.Item1).ThenBy(t => t.Item2).ToList();
    }

    [Fact]
    public void Execute_JoinsStacksAcrossRealLevels()
    {
        var result = Execute(
            OnLevel(0, 10, 0, 0, height: 6),   // one tall wall drawn on L1, split at L2 by the function
            OnLevel(0, 10, 0, 1),              // overlaps the tall wall's L2 piece, merged per level
            OnLevel(0, 6, 0, 2),               // shorter on L3
            OnLevel(2, 6, 0, 3),               // shorter again on L4
            OnLevel(0, 10, 5, 0),              // thickness changes between L1 and L2
            OnLevel(0, 10, 5, 1, thickness: 0.2));

        Assert.Equal([(0.0, 0.0, 6.0, 10.0, 0.135), (0.0, 6.0, 3.0, 6.0, 0.135), (0.0, 9.0, 3.0, 4.0, 0.135),
                      (5.0, 0.0, 3.0, 10.0, 0.135), (5.0, 3.0, 3.0, 10.0, 0.2)], result);
    }

    [Fact]
    public void Execute_SpaceWallInsideABuildingWall_MergesAway()
    {
        // A four-story building wall, and a thinner space wall standing inside its band on L2.
        var result = Execute(
            OnLevel(0, 10, 0, 0, height: 12, thickness: 0.3),
            OnLevel(2, 4, 0.05, 1, thickness: 0.1));

        Assert.Equal([(0.0, 0.0, 12.0, 10.0, 0.3)], result);
    }

    [Fact]
    public void Execute_FaceSharedByTwoMasses_BecomesOneWallPerStory()
    {
        // Two masses meet on y = 0; each draws a wall on its side of the shared face.
        // Mass A is four stories, mass B two.
        var result = Execute(
            OnLevel(0, 10, -0.15, 0, height: 12, thickness: 0.3),
            OnLevel(0, 10, 0.15, 0, height: 6, thickness: 0.3));

        Assert.Equal([(-0.15, 6.0, 6.0, 10.0, 0.3), (0.0, 0.0, 6.0, 10.0, 0.6)], result);
    }

    [Fact]
    public void Execute_RemovedWallOnEachLevel_StaysOnePerLevel()
    {
        // The same removed (thickness 0) wall on L1 and L2: Revit draws each as separation lines on its own level.
        var result = Execute(
            OnLevel(0, 10, 0, 0, thickness: 0),
            OnLevel(0, 10, 0, 1, thickness: 0));

        Assert.Equal([(0.0, 0.0, 3.0, 10.0, 0.0), (0.0, 3.0, 3.0, 10.0, 0.0)], result);
    }
}
