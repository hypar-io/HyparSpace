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

    [Fact]
    public void Execute_JoinsStacksAcrossRealLevels()
    {
        var levels = Enumerable.Range(0, 5).Select(i => new Level(i * 3.0, 3, null)).ToList();
        StandardWall OnLevel(double x0, double x1, double y, int level, double height = 3, double thickness = 0.135)
        {
            var w = new StandardWall(new Line((x0, y, 0), (x1, y, 0)), thickness, height, null,
                                     new Transform().Moved(0, 0, levels[level].Elevation));
            w.AdditionalProperties["Level"] = levels[level].Id.ToString();
            return w;
        }

        var walls = new Model();
        walls.AddElements(
            OnLevel(0, 10, 0, 0, height: 6),   // one tall wall drawn on L1, split at L2 by the function
            OnLevel(0, 10, 0, 1),              // overlaps the tall wall's L2 piece, merged per level
            OnLevel(0, 6, 0, 2),               // shorter on L3
            OnLevel(2, 6, 0, 3),               // shorter again on L4
            OnLevel(0, 10, 5, 0),              // thickness changes between L1 and L2
            OnLevel(0, 10, 5, 1, thickness: 0.2));
        var levelModel = new Model();
        levelModel.AddElements(levels);
        var models = new Dictionary<string, Model>
        {
            ["Walls"] = Model.FromJson(walls.ToJson()),
            ["Levels"] = Model.FromJson(levelModel.ToJson()),
        };

        var output = WallsLOD200.Execute(models, new WallsLOD200Inputs(new Dictionary<string, string>(), "", "", ""));

        var result = output.Model.AllElementsOfType<StandardWall>()
            .Select(w => (Y: w.CenterLine.Start.Y, Z: w.Transform.Origin.Z, H: Math.Round(w.Height, 6), L: Math.Round(w.CenterLine.Length(), 6)))
            .OrderBy(t => t.Y).ThenBy(t => t.Z).ToList();
        Assert.Equal([(0.0, 0.0, 6.0, 10.0), (0.0, 6.0, 3.0, 6.0), (0.0, 9.0, 3.0, 4.0),
                      (5.0, 0.0, 3.0, 10.0), (5.0, 3.0, 3.0, 10.0)], result);
    }
}
