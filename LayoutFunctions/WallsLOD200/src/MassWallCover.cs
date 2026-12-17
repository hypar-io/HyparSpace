using Elements;
using Elements.Geometry;
using Newtonsoft.Json.Linq;

namespace WallsLOD200
{
    /// <summary>
    /// The walls of Hypar's conceptual masses as the web editor shows them (massWallCover.ts, Building.wallTop): a wall that
    /// reaches its mass's top rises past it by its parapet height, except where a mass of the same building rises past that top
    /// over it, and a wall shows on a story only where no other mass of its building on that story covers it.
    /// </summary>
    public class MassWallCover
    {
        /// <summary>
        /// The wall property with a parapet's height in meters. The editor writes it on some walls only; <see cref="SplitAtParapetCover"/>
        /// writes on each wall on a mass the height the wall rises past the mass's top, 0 where it rises past none, and removes it from
        /// the other walls.
        /// </summary>
        public const string ParapetHeightKey = "Parapet Height";

        /// <summary>The distance, in meters, within which two mass footprints count as touching (the editor's MASS_CONTACT_TOLERANCE).</summary>
        private const double MassContactTolerance = 0.01;

        /// <summary>The smallest overlap area, in square meters, that counts as contact between two mass footprints (the editor's MASS_CONTACT_AREA).</summary>
        private const double MassContactArea = 2 * MassContactTolerance * MassContactTolerance;

        private const double ClipperTolerance = 1e-8;

        /// <summary>
        /// How far apart two mass footprints can be and still be joined: the editor grows each by <see cref="MassContactTolerance"/>
        /// and shrinks them back (joinFootprintsInContact).
        /// </summary>
        private const double ContactDistance = 2 * MassContactTolerance;

        private readonly Dictionary<Guid, Mass> _masses = new();
        private readonly Dictionary<Guid, double> _elevations;
        private readonly List<string> _warnings;

        /// <summary>
        /// Reads the conceptual masses in the "Conceptual Mass" model, if there is one. <paramref name="levels"/> is every level, not one
        /// per elevation: a mass's `Level` may be either of two levels at the same elevation. A mass that doesn't read adds a warning.
        /// </summary>
        public MassWallCover(Dictionary<string, Model> inputModels, IEnumerable<Level> levels, List<string> warnings)
        {
            _warnings = warnings;
            _elevations = levels.ToDictionary(level => level.Id, level => level.Elevation);
            if (!inputModels.TryGetValue("Conceptual Mass", out var massModel))
            {
                return;
            }
            var resolver = new WorldTransformResolver(massModel);
            foreach (var element in massModel.Elements.Values
                .Where(element => WorldTransformResolver.GetDiscriminator(element) == WorldTransformResolver.ConceptualMassDiscriminator))
            {
                if (ReadMass(element, massModel, resolver) is Mass mass)
                {
                    _masses[mass.Id] = mass;
                }
            }
        }

        /// <summary>The height <see cref="SplitAtParapetCover"/> wrote on a wall, or 0.</summary>
        public static double ParapetHeight(StandardWall wall) => Number(Value(wall, ParapetHeightKey)) ?? 0;

        /// <summary>
        /// Each wall with its parapet height written to <see cref="ParapetHeightKey"/>. A wall on a mass that reaches the mass's top is
        /// split where masses of its building that rise past that top start and stop covering its centerline in plan; the pieces under
        /// them have no parapet. Walls must have their world transforms.
        /// </summary>
        public List<StandardWall> SplitAtParapetCover(List<StandardWall> walls)
        {
            var wallsByMass = walls.Where(wall => MassOf(wall) != null).ToLookup(wall => MassOf(wall)!.Id);
            var footprints = new Dictionary<Guid, Profile?>();
            var result = new List<StandardWall>();
            foreach (var wall in walls)
            {
                if (MassOf(wall) is not Mass mass || !ReachesTop(wall, mass))
                {
                    wall.AdditionalProperties.Remove(ParapetHeightKey);
                    result.Add(wall);
                    continue;
                }
                try
                {
                    var height = OwnOrSharedHeight(wall, wallsByMass[mass.Id].Where(other => ReachesTop(other, mass)));
                    var cover = height > 0 ? ParapetCover(wall, mass, wallsByMass, footprints) : new List<Profile>();
                    // A centerline along the edge of a covering wall's outline is under it: the parapet stops at that wall's outer face.
                    foreach (var (piece, covered) in SplitAt(wall, cover, null, coverIncludesEdges: true))
                    {
                        piece.AdditionalProperties[ParapetHeightKey] = covered ? 0 : height;
                        result.Add(piece);
                    }
                }
                catch (Exception e)
                {
                    // Without `Parapet Height`, the merged wall's Height is its story height.
                    wall.AdditionalProperties.Remove(ParapetHeightKey);
                    result.Add(wall);
                    _warnings.Add($"Wall {wall.Id} has no parapet: reading its parapet failed ({e.Message}).");
                }
            }
            return result;
        }

        /// <summary>
        /// Each wall less what the editor doesn't show of a mass's walls: a removed wall, which it stores with no thickness, and the
        /// stretches where another mass of its building that spans the wall's story covers it in plan (Building.outsideWallOutlines),
        /// such as the walls on a face two masses share and a wall inside another mass. A stretch is covered where the outside of its
        /// mass's edge, <see cref="ContactDistance"/> out from the wall's inner face, is inside another mass: so the edge is inside the
        /// masses together, as the editor joins footprints closer than that. A face flush with another mass's face is on their outside,
        /// so its wall stays. Run on walls split by level.
        /// </summary>
        public List<StandardWall> RemoveHiddenWalls(IEnumerable<StandardWall> walls)
        {
            var result = new List<StandardWall>();
            foreach (var wall in walls)
            {
                if (MassOf(wall) is not Mass mass)
                {
                    result.Add(wall);
                    continue;
                }
                if (wall.Thickness < Vector3.EPSILON)
                {
                    continue;
                }
                if (mass.BuildingId == null)
                {
                    result.Add(wall);
                    continue;
                }
                var bottom = LevelElevation(wall) ?? wall.Transform.Origin.Z;
                var top = bottom + wall.Height;
                try
                {
                    var bounds = PlanBounds(wall.CenterLine.TransformedLine(wall.Transform), wall.Thickness + ContactDistance);
                    var cover = _masses.Values
                        .Where(other => other != mass && other.BuildingId == mass.BuildingId)
                        // The editor's spansStory.
                        .Where(other => other.Base <= bottom + Vector3.EPSILON && other.Top >= top - Vector3.EPSILON)
                        .Where(other => Overlaps(other.Bounds, bounds))
                        .Select(other => other.Footprint)
                        .ToList();
                    result.AddRange(SplitAt(wall, cover, mass.Footprint).Where(piece => !piece.covered).Select(piece => piece.wall));
                }
                catch (Exception e)
                {
                    result.Add(wall);
                    _warnings.Add($"Wall {wall.Id} is exported whole: finding the masses that cover it failed ({e.Message}).");
                }
            }
            return result;
        }

        private Mass? MassOf(StandardWall wall) =>
            WorldTransformResolver.GetParentId(wall) is Guid id && _masses.TryGetValue(id, out var mass) ? mass : null;

        private double? LevelElevation(StandardWall wall) =>
            Guid.TryParse(Value(wall, "Level")?.ToString(), out var level) && _elevations.TryGetValue(level, out var elevation)
                ? elevation
                : null;

        /// <summary>Whether a wall's top is its mass's top: it has no `Top Level`, or the mass's. A wall that stops below the mass's top has no parapet.</summary>
        private static bool ReachesTop(StandardWall wall, Mass mass)
        {
            var topLevel = Text(wall, "Top Level");
            return topLevel == null || topLevel == mass.TopLevelId;
        }

        /// <summary>
        /// The wall's own parapet height, or else the most common one among the walls of its mass that reach the top, the highest of those
        /// tied, or else 0 (the editor's Wall.parapetHeight).
        /// </summary>
        private static double OwnOrSharedHeight(StandardWall wall, IEnumerable<StandardWall> sharers)
        {
            if (Number(Value(wall, ParapetHeightKey)) is double own)
            {
                return own;
            }
            var shared = sharers
                .Select(other => Number(Value(other, ParapetHeightKey)))
                .OfType<double>()
                .GroupBy(value => value)
                .OrderByDescending(group => group.Count())
                .ThenByDescending(group => group.Key)
                .FirstOrDefault();
            return shared?.Key ?? 0;
        }

        /// <summary>
        /// The plan outlines a wall's parapet stops under (the editor's Building.wallTop cover): each mass of the wall's building that
        /// stands on or rises past its mass's top and overlaps its mass, the wall, or one of the wall's neighbors beside it on that
        /// mass (its walls that have thickness), with those walls. A taller mass beside a lower one only touches it, but its walls
        /// overlap the lower mass's wall at their shared corner, so the lower parapet stops at the taller wall's outer face.
        /// </summary>
        private List<Profile> ParapetCover(StandardWall wall, Mass mass, ILookup<Guid, StandardWall> wallsByMass, Dictionary<Guid, Profile?> footprints)
        {
            if (mass.BuildingId == null)
            {
                return new List<Profile>();
            }
            var wallFootprint = FootprintOf(wall, footprints);
            var wallBounds = PlanBounds(wall.CenterLine.TransformedLine(wall.Transform), wall.Thickness);
            return _masses.Values
                .Where(other => other != mass && other.BuildingId == mass.BuildingId)
                // The editor's risesPast.
                .Where(other => other.Base < mass.Top + Vector3.EPSILON && other.Top > mass.Top + Vector3.EPSILON)
                .Select(other => (other, walls: wallsByMass[other.Id]
                    .Where(otherWall => otherWall.Thickness > Vector3.EPSILON)
                    .Select(otherWall => FootprintOf(otherWall, footprints))
                    .OfType<Profile>()
                    .ToList()))
                .Where(pair => (Overlaps(mass.Bounds, pair.other.Bounds) && Overlap(mass.Footprint, pair.other.Footprint))
                    || (wallFootprint != null && Overlaps(wallBounds, Expanded(pair.other.Bounds, 2 * wall.Thickness))
                        && pair.walls.Prepend(pair.other.Footprint).Any(outline => Overlap(wallFootprint, outline))))
                .SelectMany(pair => pair.walls.Prepend(pair.other.Footprint))
                .ToList();
        }

        /// <summary>A wall's <see cref="Footprint"/>, read once per wall into <paramref name="footprints"/>.</summary>
        private static Profile? FootprintOf(StandardWall wall, Dictionary<Guid, Profile?> footprints)
        {
            if (!footprints.TryGetValue(wall.Id, out var footprint))
            {
                footprints[wall.Id] = footprint = Footprint(wall);
            }
            return footprint;
        }

        /// <summary>
        /// The wall split where a line along it goes in and out of <paramref name="cover"/> in plan, each piece with whether the cover
        /// covers it; the wall itself when the cover doesn't split it. The line is the wall's centerline, or, with
        /// <paramref name="massFootprint"/>, the line <see cref="ContactDistance"/> outside the wall's face toward that footprint, which
        /// is the editor's wall BaseLine on the mass's edge.
        /// </summary>
        private static List<(StandardWall wall, bool covered)> SplitAt(StandardWall wall, List<Profile> cover, Profile? massFootprint, bool coverIncludesEdges = false)
        {
            if (cover.Count == 0)
            {
                return [(wall, false)];
            }
            var world = wall.CenterLine.TransformedLine(wall.Transform);
            var start = new Vector3(world.Start.X, world.Start.Y);
            var end = new Vector3(world.End.X, world.End.Y);
            if (massFootprint != null)
            {
                var direction = (end - start).Unitized();
                var normal = new Vector3(-direction.Y, direction.X);
                var middle = (start + end) / 2;
                var toward = massFootprint.Contains(middle + normal * wall.Thickness) ? normal
                    : massFootprint.Contains(middle - normal * wall.Thickness) ? normal.Negate()
                    : new Vector3();
                start += toward * (wall.Thickness / 2 - ContactDistance);
                end += toward * (wall.Thickness / 2 - ContactDistance);
            }
            var plan = new Line(start, end);
            var cuts = new SortedSet<double> { 0, 1 };
            foreach (var edge in cover.SelectMany(profile => profile.Segments()))
            {
                if (plan.Intersects(edge, out var point, includeEnds: true))
                {
                    cuts.Add(point.DistanceTo(start) / plan.Length());
                }
            }
            // A cover edge along the line doesn't cross it; its corners on the line are cuts too.
            foreach (var corner in cover.SelectMany(profile => profile.Perimeter.Vertices))
            {
                if (corner.DistanceTo(plan) < Vector3.EPSILON)
                {
                    cuts.Add(corner.DistanceTo(start) / plan.Length());
                }
            }
            var pieces = new List<(double from, double to, bool covered)>();
            foreach (var (from, to) in cuts.Zip(cuts.Skip(1)))
            {
                if ((to - from) * plan.Length() < Vector3.EPSILON)
                {
                    continue;
                }
                var middle = start + (end - start) * ((from + to) / 2);
                var covered = cover.Any(profile => profile.Contains(middle) || (coverIncludesEdges && OnEdge(profile, middle)));
                if (pieces.Count > 0 && pieces[^1].covered == covered)
                {
                    pieces[^1] = (pieces[^1].from, to, covered);
                }
                else
                {
                    pieces.Add((from, to, covered));
                }
            }
            if (pieces.Count == 1)
            {
                return [(wall, pieces[0].covered)];
            }
            var local = wall.CenterLine;
            return pieces.Select(piece => (new StandardWall(
                new Line(local.Start + (local.End - local.Start) * piece.from, local.Start + (local.End - local.Start) * piece.to),
                wall.Thickness,
                wall.Height,
                wall.Material,
                wall.Transform,
                wallsVersion: wall.WallsVersion)
            {
                AdditionalProperties = new Dictionary<string, object>(wall.AdditionalProperties),
            }, piece.covered)).ToList();
        }

        private static bool OnEdge(Profile profile, Vector3 point) =>
            profile.Perimeter.Contains(point, out var containment) || containment == Containment.CoincidesAtEdge;

        private static bool Overlap(Profile a, Profile b) =>
            Profile.Intersection([a], [b], ClipperTolerance).Sum(profile => profile.Area()) > MassContactArea;

        /// <summary>A wall's `Boundary`, its outline in its own frame, in world plan; null without one. Older walls store it as a profile.</summary>
        private static Profile? Footprint(StandardWall wall)
        {
            var token = Property(wall, "Boundary");
            var boundary = ReadPolygon(token) ?? ReadPolygon(token?["Perimeter"]);
            return boundary == null ? null : new Profile(Flatten(boundary, wall.Transform));
        }

        /// <summary>A conceptual mass: its building, top level, footprint in world plan, and base and top elevations.</summary>
        private record Mass(Guid Id, Guid? BuildingId, string? TopLevelId, Profile Footprint, double Base, double Top)
        {
            /// <summary>The plan bounds of <see cref="Footprint"/>.</summary>
            public BBox3 Bounds { get; } = new(Footprint.Perimeter.Vertices);
        }

        /// <summary>The plan bounds of a wall's centerline grown by its thickness, which hold its faces.</summary>
        private static BBox3 PlanBounds(Line line, double thickness) => Expanded(new BBox3(new[] { line.Start, line.End }), thickness);

        private static BBox3 Expanded(BBox3 bounds, double margin) =>
            new(new Vector3(bounds.Min.X - margin, bounds.Min.Y - margin), new Vector3(bounds.Max.X + margin, bounds.Max.Y + margin));

        private static bool Overlaps(BBox3 a, BBox3 b) =>
            a.Min.X <= b.Max.X && b.Min.X <= a.Max.X && a.Min.Y <= b.Max.Y && b.Min.Y <= a.Max.Y;

        /// <summary>
        /// A mass's footprint in world plan and its base and top elevations (the editor's getBaseLevelElevation, 0 without a level, and
        /// getTopElevation, the base plus `Height`); null, with a warning, when its `Boundary`, inline or the id of a Profile in the model,
        /// doesn't read.
        /// </summary>
        private Mass? ReadMass(Element element, Model model, WorldTransformResolver resolver)
        {
            try
            {
                var boundary = Property(element, "Boundary");
                var referenced = Guid.TryParse(Text(element, "Boundary"), out var profileId) && model.Elements.TryGetValue(profileId, out var found)
                    ? found as Profile
                    : null;
                var perimeter = referenced?.Perimeter ?? ReadPolygon(boundary?["Perimeter"]);
                if (perimeter == null)
                {
                    _warnings.Add($"Mass {element.Id} doesn't stop parapets or hide walls, and its walls have no parapet: it has no readable Boundary.");
                    return null;
                }
                var world = resolver.GetWorldTransform(element);
                var holes = referenced != null
                    ? referenced.Voids ?? new List<Polygon>()
                    : (boundary?["Voids"] as JArray)?.Select(ReadPolygon).OfType<Polygon>().ToList() ?? new List<Polygon>();
                var baseElevation = Guid.TryParse(Text(element, "Level"), out var level) && _elevations.TryGetValue(level, out var elevation) ? elevation : 0;
                return new Mass(
                    element.Id,
                    WorldTransformResolver.GetParentId(element),
                    Text(element, "Top Level"),
                    new Profile(Flatten(perimeter, world), holes.Select(hole => Flatten(hole, world)).ToList()),
                    baseElevation,
                    baseElevation + (Number(Value(element, "Height")) ?? 0));
            }
            catch (Exception e)
            {
                _warnings.Add($"Mass {element.Id} doesn't stop parapets or hide walls, and its walls have no parapet: reading it failed ({e.Message}).");
                return null;
            }
        }

        private static Polygon Flatten(Polygon polygon, Transform transform) =>
            new(polygon.Vertices.Select(vertex => transform.OfPoint(vertex)).Select(point => new Vector3(point.X, point.Y)).ToList());

        private static Polygon? ReadPolygon(JToken? token) => token?["Vertices"] is JArray ? token.ToObject<Polygon>() : null;

        private static object? Value(Element element, string name) =>
            element.AdditionalProperties.TryGetValue(name, out var value) ? value : null;

        private static JToken? Property(Element element, string name) =>
            element.AdditionalProperties.TryGetValue(name, out var value) && value != null ? JToken.FromObject(value) : null;

        /// <summary>A string property as stored, or null.</summary>
        private static string? Text(Element element, string name) => Value(element, name) switch
        {
            string text => text,
            JValue { Value: string text } => text,
            _ => null,
        };

        private static double? Number(object? value) => value switch
        {
            double number => number,
            JValue { Type: JTokenType.Float or JTokenType.Integer } token => (double)token,
            IConvertible convertible and not string => convertible.ToDouble(null),
            _ => null,
        };
    }
}
