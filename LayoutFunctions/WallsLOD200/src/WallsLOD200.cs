using Elements;
using Elements.Geometry;

namespace WallsLOD200
{
    public static partial class WallsLOD200
    {
        /// <summary>
        /// The WallsLOD200 function.
        /// </summary>
        /// <param name="model">The input model.</param>
        /// <param name="input">The arguments to the execution.</param>
        /// <returns>A WallsLOD200Outputs instance containing computed results and the model with any new elements.</returns>
        public static WallsLOD200Outputs Execute(Dictionary<string, Model> inputModels, WallsLOD200Inputs input)
        {
            Random random = new Random(21);
            var output = new WallsLOD200Outputs();

            var unitSystem = "metric";

            if (inputModels.TryGetValue("Project Settings", out var settingsModel))
            {
                var unitSystemObject = settingsModel.Elements.FirstOrDefault(e => e.Value.AdditionalProperties["discriminator"].ToString() == "Elements.ProjectSettings");

                if (unitSystemObject.Key != Guid.Empty &&
                    unitSystemObject.Value.AdditionalProperties.TryGetValue("UnitSystem", out var unitSystemValue) &&
                    unitSystemValue.ToString() != null)
                {
                    unitSystem = unitSystemValue.ToString() ?? "metric";
                }
            }

            if (!inputModels.TryGetValue("Walls", out var wallsModel))
            {
                return output;
            }
            var allWalls = wallsModel.AllElementsOfType<StandardWall>().ToList();

            BakeWorldTransforms(allWalls, inputModels);

            // if the unit system is metric, convert all 0.13335 thick walls to 0.135
            // if the unit system is imperial, convert all 0.135 thick walls to 0.13335
            allWalls
                .Where(w => (unitSystem.Equals("metric") && w.Thickness == 0.13335) ||
                            (unitSystem.Equals("imperial") && w.Thickness == 0.135))
                .ToList()
                .ForEach(w => w.Thickness = unitSystem.Equals("metric") ? 0.135 : 0.13335);

            var allLevels = new List<Level>();
            if (inputModels.TryGetValue("Levels", out var levelsModel))
            {
                allLevels = levelsModel.AllElementsOfType<Level>().ToList();
            }
            var levels = allLevels.DistinctBy((x) => x.Elevation).ToList();

            var massWallCover = new MassWallCover(inputModels, allLevels, output.Warnings);
            allWalls = massWallCover.SplitAtParapetCover(allWalls);
            allWalls = massWallCover.RemoveCoveredStretches(SplitWallsByLevels(allWalls, levels, random));

            var wallsByLevel = allWalls.GroupBy(w => w.AdditionalProperties["Level"] ?? w.Transform.Origin.Z);

            var newWallsByLevel = wallsByLevel.SelectMany((wallsOnLevel) =>
            {
                var level = levels.FirstOrDefault(l => l.Id.ToString() == wallsOnLevel.Key.ToString()) ?? new Level(0, 3, null);
                var levelHeight = ComputeLevelHeight(level, levels);

                var idx = new OverlapIndex<StandardWall>(-0.001, wallsOnLevel.Max(w => w.Thickness));
                foreach (var wall in wallsOnLevel)
                {
                    try
                    {
                        // We sometimes get exceptions in TransformedLine if the transform is bad,
                        var transformedLine = wall.CenterLine.TransformedLine(wall.Transform);
                        // A wall's top piece rises past its story by its parapet (see SplitWallsByLevels).
                        idx.AddItem(wall, transformedLine, wall.Thickness, (levelHeight ?? 3) + MassWallCover.ParapetHeight(wall));
                    }
                    catch (Exception e)
                    {
                        // TODO: Handle the exception if needed
                        var msg = $"Error adding wall to index: {e.Message}";
                        output.Warnings.Add(msg);
                    }
                }

                var groups = idx.GetOverlapGroups();

                var mergedWalls = groups.SelectMany((g) =>
                {
                    return g.FatLines.Select((wall) =>
                    {
                        var wallVersion = g.Items[0].WallsVersion;
                        var mergedWall = new StandardWall(wall.Centerline,
                                                          wall.Thickness,
                                                          wall.Height,
                                                          random.NextMaterial(),
                                                          new Transform().Moved(0, 0, level.Elevation),
                                                          wallsVersion: wallVersion);
                        mergedWall.AdditionalProperties["Level"] = level.Id.ToString();
                        return mergedWall;
                    });
                });

                return mergedWalls;
            });

            output.Model.AddElements(newWallsByLevel);

            return output;
        }

        private static double? ComputeLevelHeight(Level level, List<Level> levels)
        {
            var sortedLevels = levels.OrderBy(level => level.Elevation).ToList();
            var wallLevelIndex = sortedLevels.FindIndex(l => l.Id == level.Id);
            if (wallLevelIndex == -1)
            {
                return null;
            }
            var wallLevel = sortedLevels[wallLevelIndex];
            var levelAboveIndex = wallLevelIndex + 1;
            if (levelAboveIndex >= sortedLevels.Count)
            {
                return null;
            }
            var levelAbove = sortedLevels[levelAboveIndex];
            return levelAbove.Elevation - wallLevel.Elevation;
        }

        public static List<StandardWall> SplitWallsByLevels(IEnumerable<StandardWall> walls, List<Level> levels, Random random)
        {
            List<Level> sortedLevels = levels.OrderBy(level => level.Elevation).ToList();
            var newWalls = new List<StandardWall>();

            foreach (var wall in walls)
            {
                // If there is only one level, no splitting is required
                if (sortedLevels.Count == 1)
                {
                    newWalls.Add(wall);
                    continue;
                }

                if (!(wall.AdditionalProperties.TryGetValue("Level", out var levelIdObj) && Guid.TryParse(levelIdObj.ToString(), out var levelId)))
                {
                    // If we can't get the walls level then we can't reasonably split the wall by other levels
                    newWalls.Add(wall);
                    continue;
                }

                var wallLevel = sortedLevels.FirstOrDefault(level => level.Id == levelId);
                if (wallLevel == null)
                {
                    // If we can't find the walls level
                    newWalls.Add(wall);
                    continue;
                }
                var wallLevelHeight = ComputeLevelHeight(wallLevel, sortedLevels);
                if (wallLevelHeight == null)
                {
                    newWalls.Add(wall);
                    continue;
                }

                if (wall.Height < wallLevelHeight)
                {
                    // if the wall is shorter than the level height then it doesn't need to split
                    newWalls.Add(wall);
                    continue;
                }

                double remainingHeight = wall.Height;
                // Only the top piece rises past the wall's top into its parapet.
                StandardWall? topPiece = null;

                for (int i = sortedLevels.IndexOf(wallLevel); i < sortedLevels.Count - 1; i++)
                {
                    if (remainingHeight <= 0 + Elements.Geometry.Vector3.EPSILON) break;

                    double segmentHeight = sortedLevels[i + 1].Elevation - sortedLevels[i].Elevation;

                    if (segmentHeight > remainingHeight)
                    {
                        segmentHeight = remainingHeight;
                    }

                    var newWall = new StandardWall(
                        wall.CenterLine,
                        wall.Thickness,
                        segmentHeight,
                        random.NextMaterial(),
                        wall.Transform.Moved(0, 0, sortedLevels[i].Elevation - wallLevel.Elevation),
                        wallsVersion: wall.WallsVersion)
                    {
                        AdditionalProperties = new Dictionary<string, object>(wall.AdditionalProperties)
                    };

                    newWall.AdditionalProperties["Level"] = sortedLevels[i].Id.ToString();
                    newWall.AdditionalProperties.Remove(MassWallCover.ParapetHeightKey);
                    newWalls.Add(newWall);
                    topPiece = newWall;

                    remainingHeight -= segmentHeight;
                }
                if (topPiece != null && wall.AdditionalProperties.TryGetValue(MassWallCover.ParapetHeightKey, out var parapetHeight))
                {
                    topPiece.AdditionalProperties[MassWallCover.ParapetHeightKey] = parapetHeight;
                }
            }

            return newWalls;
        }

        // A wall's Parent is a space or a mass, and a mass is relative to its building group.
        // Walls is searched too, so a parent filed alongside the walls still resolves.
        private static readonly string[] ParentModelNames = ["Walls", "Space Planning Zones", "Conceptual Mass"];

        /// <summary>
        /// Replace each wall's stored Transform with its world transform, walking the
        /// Parent chain. Walls the editor stores in world space are left as they are.
        /// </summary>
        private static void BakeWorldTransforms(List<StandardWall> walls, Dictionary<string, Model> inputModels)
        {
            var parentModels = ParentModelNames
                .Select(name => inputModels.TryGetValue(name, out var model) ? model : null)
                .OfType<Model>()
                .ToList();
            var resolver = new WorldTransformResolver(id => parentModels
                .Select(m => m.Elements.TryGetValue(id, out var element) ? element : null)
                .FirstOrDefault(element => element != null));

            // Resolve every wall before writing any back: the resolver caches what it has read.
            var worlds = walls.Select(resolver.GetWorldTransform).ToList();
            for (var i = 0; i < walls.Count; i++)
            {
                walls[i].Transform = worlds[i];
            }
        }
    }
}