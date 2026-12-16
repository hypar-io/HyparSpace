using Elements;
using Elements.Geometry;
using Newtonsoft.Json.Linq;

namespace WallsLOD200.Tests;

public class ParapetTests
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
            Wall(mass, (0, 10), (10, 10), height: 6),
        };

        var output = Run(walls, Mass(mass, (0, 0), (10, 10), L0, L2, 6));

        // Each 6 m wall splits into a 3 m piece on L0 and a 3 m + 1 m piece on L1.
        Assert.Equal(new[] { 3.0, 3.0, 4.0, 4.0 }, output.Select(w => w.Height).OrderBy(h => h));
    }

    [Fact]
    public void WallStoppingBelowItsMassesTop_HasNoParapet()
    {
        var mass = Guid.NewGuid();
        var wall = Wall(mass, (0, 0), (10, 0), height: 3, parapet: 1);
        wall.AdditionalProperties["Top Level"] = L1.ToString();

        var output = Run([wall], Mass(mass, (0, 0), (10, 10), L0, L2, 6));

        Assert.Equal(3.0, Assert.Single(output).Height);
    }

    [Fact]
    public void PodiumParapet_StopsUnderTheTowerOnIt()
    {
        var podium = Guid.NewGuid();
        var tower = Guid.NewGuid();
        // The tower's wall on the shared face covers the podium wall's centerline; the tower's footprint alone only touches it.
        var towerWall = Wall(tower, (0, 0), (5, 0), height: 3);
        towerWall.AdditionalProperties["Level"] = L1.ToString();
        towerWall.AdditionalProperties["Boundary"] = JObject.FromObject(Polygon.Rectangle(new Vector3(0, -0.1), new Vector3(5, 0.1)));
        var walls = new[] { Wall(podium, (0, 0), (10, 0), height: 3, parapet: 1), towerWall };

        var output = Run(walls,
            Mass(podium, (0, 0), (10, 10), L0, L1, 3),
            Mass(tower, (0, 0), (5, 10), L1, L2, 3));

        var pieces = output.Where(w => w.Transform.Origin.Z < 1).Select(w => (w.CenterLine.TransformedLine(w.Transform), w.Height)).ToList();
        Assert.Equal(2, pieces.Count);
        Assert.Contains(pieces, p => p.Height == 3 && Spans(p.Item1, 0, 5));
        Assert.Contains(pieces, p => p.Height == 4 && Spans(p.Item1, 5, 10));
    }

    [Fact]
    public void WallsWithoutConceptualMass_KeepTheirStoryHeight()
    {
        var output = Run([Wall(Guid.NewGuid(), (0, 0), (10, 0), height: 3, parapet: 1)]);

        Assert.Equal(3.0, Assert.Single(output).Height);
    }

    private static bool Spans(Line line, double fromX, double toX) =>
        Math.Abs(Math.Min(line.Start.X, line.End.X) - fromX) < 1e-6 && Math.Abs(Math.Max(line.Start.X, line.End.X) - toX) < 1e-6;

    private static StandardWall Wall(Guid mass, (double X, double Y) start, (double X, double Y) end, double height, double? parapet = null)
    {
        var wall = new StandardWall(new Line(new Vector3(start.X, start.Y), new Vector3(end.X, end.Y)), 0.2, height, wallsVersion: "4");
        wall.AdditionalProperties["Parent"] = mass.ToString();
        wall.AdditionalProperties["Level"] = L0.ToString();
        if (parapet.HasValue)
        {
            wall.AdditionalProperties[Parapets.ParapetHeightKey] = parapet.Value;
        }
        return wall;
    }

    private static JObject Mass(Guid id, (double X, double Y) min, (double X, double Y) max, Guid level, Guid topLevel, double height)
    {
        var corners = new[] { (min.X, min.Y), (max.X, min.Y), (max.X, max.Y), (min.X, max.Y) };
        return new JObject
        {
            ["discriminator"] = "Elements.ConceptualMass",
            ["Id"] = id.ToString(),
            ["Name"] = "Mass",
            ["Transform"] = JObject.FromObject(new Transform()),
            ["Parent"] = BuildingId.ToString(),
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

    private static List<StandardWall> Run(StandardWall[] walls, params JObject[] masses)
    {
        var wallModel = new Model();
        wallModel.AddElements(walls);
        var levels = new Model();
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
            var building = new JObject
            {
                ["discriminator"] = "Elements.Building",
                ["Id"] = BuildingId.ToString(),
                ["Name"] = "Building",
                ["Transform"] = JObject.FromObject(new Transform()),
            };
            var json = new JObject
            {
                ["Transform"] = JObject.FromObject(new Transform()),
                ["Elements"] = new JObject(masses.Append(building).Select(e => new JProperty((string)e["Id"]!, e))),
            };
            models["Conceptual Mass"] = Model.FromJson(json.ToString());
        }

        var output = WallsLOD200.Execute(models, new WallsLOD200Inputs(new Dictionary<string, string>(), "", "", ""));
        return output.Model.AllElementsOfType<StandardWall>().ToList();
    }
}
