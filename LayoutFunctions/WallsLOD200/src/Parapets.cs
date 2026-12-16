using Elements;
using Elements.Geometry;
using Newtonsoft.Json.Linq;

namespace WallsLOD200
{
    /// <summary>
    /// The parapets of the walls on Hypar's conceptual masses, as the web editor draws them (Wall.parapetHeight,
    /// Building.wallTop): a wall that reaches its mass's top rises past it by its parapet height, except where a mass
    /// of the same building rises past that top over it.
    /// </summary>
    public static class Parapets
    {
        /// <summary>
        /// The wall property with a parapet's height in meters. The editor writes it on some walls only; <see cref="SplitAtCover"/>
        /// writes on each wall on a mass the height the wall rises past the mass's top, 0 where it rises past none, and removes it from the other walls.
        /// </summary>
        public const string ParapetHeightKey = "Parapet Height";

        /// <summary>The smallest overlap area, in square meters, that counts as contact between two mass footprints (the editor's MASS_CONTACT_AREA).</summary>
        private const double MassContactArea = 2 * 0.01 * 0.01;

        private const double ClipperTolerance = 1e-8;

        /// <summary>The height <see cref="SplitAtCover"/> wrote on a wall, or 0.</summary>
        public static double Height(StandardWall wall) =>
            wall.AdditionalProperties.TryGetValue(ParapetHeightKey, out var value) && Number(value) is double height ? height : 0;

        /// <summary>
        /// Each wall with its parapet height written to <see cref="ParapetHeightKey"/>. A wall on a mass that reaches the mass's top is
        /// split where masses of its building rising past that top start and stop covering its centerline in plan; the pieces under
        /// them have no parapet. Walls must have their world transforms.
        /// </summary>
        public static List<StandardWall> SplitAtCover(List<StandardWall> walls, Dictionary<string, Model> inputModels, List<Level> levels, List<string> warnings)
        {
            if (!inputModels.TryGetValue("Conceptual Mass", out var massModel))
            {
                walls.ForEach(wall => wall.AdditionalProperties.Remove(ParapetHeightKey));
                return walls;
            }
            var elevations = levels.DistinctBy(level => level.Id).ToDictionary(level => level.Id, level => level.Elevation);
            var resolver = new WorldTransformResolver(massModel);
            var masses = massModel.Elements.Values
                .Where(element => WorldTransformResolver.GetDiscriminator(element) == WorldTransformResolver.ConceptualMassDiscriminator)
                .Select(element => ReadMass(element, massModel, resolver, elevations, warnings))
                .OfType<Mass>()
                .ToDictionary(mass => mass.Element.Id);
            var wallsByMass = walls
                .Select(wall => (wall, massId: WorldTransformResolver.GetParentId(wall)))
                .Where(pair => pair.massId is Guid id && masses.ContainsKey(id))
                .ToLookup(pair => pair.massId!.Value, pair => pair.wall);

            var result = new List<StandardWall>();
            foreach (var wall in walls)
            {
                var massId = WorldTransformResolver.GetParentId(wall);
                if (massId is not Guid id || !masses.TryGetValue(id, out var mass) || !ReachesTop(wall, mass))
                {
                    wall.AdditionalProperties.Remove(ParapetHeightKey);
                    result.Add(wall);
                    continue;
                }
                try
                {
                    var height = OwnOrSharedHeight(wall, wallsByMass[id].Where(other => ReachesTop(other, mass)));
                    var cover = height > 0 ? Cover(wall, mass, masses.Values, wallsByMass) : new List<Profile>();
                    result.AddRange(SplitAt(wall, cover, height));
                }
                catch (Exception e)
                {
                    // The wall keeps its story height, as a wall with no parapet.
                    wall.AdditionalProperties.Remove(ParapetHeightKey);
                    result.Add(wall);
                    warnings.Add($"Wall {wall.Id} has no parapet: reading its parapet failed ({e.Message}).");
                }
            }
            return result;
        }

        /// <summary>Whether a wall's top is its mass's top: it has no `Top Level`, or the mass's. A wall that stops below the mass's top has no parapet.</summary>
        private static bool ReachesTop(StandardWall wall, Mass mass)
        {
            var topLevel = Id(Property(wall, "Top Level"));
            return topLevel == null || topLevel == mass.TopLevelId;
        }

        /// <summary>
        /// The wall's own parapet height, or else the most common one among the walls of its mass that reach the top, the highest of those
        /// tied, or else 0 (the editor's Wall.parapetHeight).
        /// </summary>
        private static double OwnOrSharedHeight(StandardWall wall, IEnumerable<StandardWall> sharers)
        {
            if (Number(Property(wall, ParapetHeightKey)) is double own)
            {
                return own;
            }
            var shared = sharers
                .Select(other => Number(Property(other, ParapetHeightKey)))
                .OfType<double>()
                .GroupBy(value => value)
                .OrderByDescending(group => group.Count())
                .ThenByDescending(group => group.Key)
                .FirstOrDefault();
            return shared?.Key ?? 0;
        }

        /// <summary>
        /// The plan outlines a wall's parapet stops under, each mass of the wall's building that overlaps its mass or the wall, with
        /// that mass's walls that have thickness:
        /// <list type="bullet">
        /// <item>one that stands on or rises past its mass's top (the editor's Building.wallTop cover);</item>
        /// <item>one beside it on its top story, where the editor shows none of the wall (Building.outsideWallOutlines), so raises no parapet from it.</item>
        /// </list>
        /// </summary>
        private static List<Profile> Cover(StandardWall wall, Mass mass, IEnumerable<Mass> masses, ILookup<Guid, StandardWall> wallsByMass)
        {
            if (mass.BuildingId == null)
            {
                return new List<Profile>();
            }
            var wallFootprint = Footprint(wall);
            return masses
                .Where(other => other != mass && other.BuildingId == mass.BuildingId)
                .Where(other => other.Base < mass.Top + Vector3.EPSILON && other.Top > mass.Top - Vector3.EPSILON)
                .Where(other => Overlap(mass.Footprint, other.Footprint) || (wallFootprint != null && Overlap(wallFootprint, other.Footprint)))
                .SelectMany(other => wallsByMass[other.Element.Id]
                    .Where(otherWall => otherWall.Thickness > Vector3.EPSILON)
                    .Select(Footprint)
                    .OfType<Profile>()
                    .Prepend(other.Footprint))
                .ToList();
        }

        /// <summary>
        /// The wall split where its centerline goes in and out of <paramref name="cover"/> in plan, each piece with its parapet height:
        /// <paramref name="height"/> outside the cover, 0 under it.
        /// </summary>
        private static IEnumerable<StandardWall> SplitAt(StandardWall wall, List<Profile> cover, double height)
        {
            var world = wall.CenterLine.TransformedLine(wall.Transform);
            var start = new Vector3(world.Start.X, world.Start.Y);
            var end = new Vector3(world.End.X, world.End.Y);
            var plan = new Line(start, end);
            var cuts = new SortedSet<double> { 0, 1 };
            foreach (var edge in cover.SelectMany(profile => profile.Segments()))
            {
                var flat = new Line(new Vector3(edge.Start.X, edge.Start.Y), new Vector3(edge.End.X, edge.End.Y));
                if (plan.Intersects(flat, out var point, includeEnds: true))
                {
                    cuts.Add(point.DistanceTo(start) / plan.Length());
                }
            }
            var pieces = new List<(double from, double to, double height)>();
            foreach (var (from, to) in cuts.Zip(cuts.Skip(1)))
            {
                if ((to - from) * plan.Length() < Vector3.EPSILON)
                {
                    continue;
                }
                var middle = start + (end - start) * ((from + to) / 2);
                var pieceHeight = cover.Any(profile => Inside(profile, middle)) ? 0 : height;
                // The per-level merge (OverlapMergeGroup) leaves out a stretch shorter than the wall is thick, so a piece that short
                // takes the height of the piece before it, or the first piece the height of the piece after it.
                var tooShort = (to - from) * plan.Length() < wall.Thickness;
                if (pieces.Count > 0 && (pieces[^1].height == pieceHeight || tooShort))
                {
                    pieces[^1] = (pieces[^1].from, to, pieces[^1].height);
                }
                else
                {
                    pieces.Add((from, to, pieceHeight));
                }
            }
            if (pieces.Count > 1 && (pieces[0].to - pieces[0].from) * plan.Length() < wall.Thickness)
            {
                pieces[1] = (pieces[0].from, pieces[1].to, pieces[1].height);
                pieces.RemoveAt(0);
            }
            if (pieces.Count == 1)
            {
                wall.AdditionalProperties[ParapetHeightKey] = pieces[0].height;
                return [wall];
            }
            var local = wall.CenterLine;
            return pieces.Select(piece => new StandardWall(
                new Line(local.Start + (local.End - local.Start) * piece.from, local.Start + (local.End - local.Start) * piece.to),
                wall.Thickness,
                wall.Height,
                wall.Material,
                wall.Transform,
                wallsVersion: wall.WallsVersion)
            {
                AdditionalProperties = new Dictionary<string, object>(wall.AdditionalProperties) { [ParapetHeightKey] = piece.height },
            });
        }

        private static bool Inside(Profile profile, Vector3 point) =>
            profile.Perimeter.Contains(point, out var containment) && containment == Containment.Inside
            && (profile.Voids ?? new List<Polygon>()).All(hole => !hole.Contains(point));

        private static bool Overlap(Profile a, Profile b)
        {
            try
            {
                return Profile.Intersection([a], [b], ClipperTolerance).Sum(profile => profile.Area()) > MassContactArea;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>A wall's `Boundary`, its outline in its own frame, in world plan; null without one. Older walls store it as a profile.</summary>
        private static Profile? Footprint(StandardWall wall)
        {
            var token = Property(wall, "Boundary");
            var boundary = ReadPolygon(token) ?? ReadPolygon(token?["Perimeter"]);
            return boundary == null ? null : new Profile(Flatten(boundary, wall.Transform));
        }

        /// <summary>A conceptual mass: its building, top level, footprint in world plan, and base and top elevations.</summary>
        private record Mass(Element Element, Guid? BuildingId, string? TopLevelId, Profile Footprint, double Base, double Top);

        /// <summary>
        /// A mass's footprint in world plan and its base and top elevations (the editor's getBaseLevelElevation, 0 without a level, and
        /// getTopElevation, the base plus `Height`); null when its `Boundary`, inline or the id of a Profile in the model, doesn't read.
        /// </summary>
        private static Mass? ReadMass(Element element, Model model, WorldTransformResolver resolver, Dictionary<Guid, double> elevations, List<string> warnings)
        {
            try
            {
                return ReadMassOrThrow(element, model, resolver, elevations);
            }
            catch (Exception e)
            {
                warnings.Add($"Mass {element.Id} doesn't stop parapets, and its walls have none: reading it failed ({e.Message}).");
                return null;
            }
        }

        private static Mass? ReadMassOrThrow(Element element, Model model, WorldTransformResolver resolver, Dictionary<Guid, double> elevations)
        {
            var boundary = Property(element, "Boundary");
            var referenced = Id(boundary) is string profileId && Guid.TryParse(profileId, out var guid) && model.Elements.TryGetValue(guid, out var found)
                ? found as Profile
                : null;
            var perimeter = referenced?.Perimeter ?? ReadPolygon(boundary?["Perimeter"]);
            if (perimeter == null)
            {
                return null;
            }
            var world = resolver.GetWorldTransform(element);
            var holes = referenced != null
                ? referenced.Voids ?? new List<Polygon>()
                : (boundary?["Voids"] as JArray)?.Select(ReadPolygon).OfType<Polygon>().ToList() ?? new List<Polygon>();
            var voids = holes.Select(hole => Flatten(hole, world)).ToList();
            var levelId = Id(Property(element, "Level"));
            var baseElevation = levelId != null && Guid.TryParse(levelId, out var level) && elevations.TryGetValue(level, out var elevation) ? elevation : 0;
            return new Mass(
                element,
                WorldTransformResolver.GetParentId(element),
                Id(Property(element, "Top Level")),
                new Profile(Flatten(perimeter, world), voids),
                baseElevation,
                baseElevation + (Number(Property(element, "Height")) ?? 0));
        }

        private static Polygon Flatten(Polygon polygon, Transform transform) =>
            new(polygon.Vertices.Select(vertex => transform.OfPoint(vertex)).Select(point => new Vector3(point.X, point.Y)).ToList());

        private static Polygon? ReadPolygon(JToken? token)
        {
            if (token?["Vertices"] is not JArray vertices || vertices.Count < 3)
            {
                return null;
            }
            return new Polygon(vertices.Select(vertex => new Vector3((double)vertex["X"]!, (double)vertex["Y"]!, vertex["Z"] == null ? 0 : (double)vertex["Z"]!)).ToList());
        }

        private static JToken? Property(Element element, string name) =>
            element.AdditionalProperties.TryGetValue(name, out var value) && value != null ? JToken.FromObject(value) : null;

        private static double? Number(object? value) => value switch
        {
            double number => number,
            JValue { Type: JTokenType.Float or JTokenType.Integer } token => (double)token,
            IConvertible convertible and not string => convertible.ToDouble(null),
            _ => null,
        };

        /// <summary>An id in one form: a GUID's "D" format, or the string as stored when it isn't a GUID.</summary>
        private static string? Id(JToken? token) =>
            token is JValue { Value: string id } ? (Guid.TryParse(id, out var guid) ? guid.ToString() : id) : null;
    }
}
