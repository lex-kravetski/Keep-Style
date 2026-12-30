using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using HarmonyLib;
using UnityEngine;
using Unity.Mathematics;

namespace KeepStyle
{
    internal static class LotDoorAccessPatch
    {
        private const bool EnableDoorDecisionLogging = false;
        internal static bool LoggingEnabledForDiagnostics => EnableDoorDecisionLogging;
        private static Mesh setADoorPairMesh;
        private static Mesh setADoorPairG1Mesh;

        private sealed class ConstructionPlan
        {
            public readonly Dictionary<int, byte> rowOverrides = new Dictionary<int, byte>();
            public readonly Dictionary<int, byte> shapeOverrides = new Dictionary<int, byte>();
            public readonly Dictionary<int, byte> rotationOverrides = new Dictionary<int, byte>();
            public readonly Dictionary<int, int> setADoorSides = new Dictionary<int, int>();
            public readonly HashSet<int> loggedAppliedRowOverrides = new HashSet<int>();
            public Set style;
        }

        private sealed class SectionDoorInfo
        {
            public int sideMask;
            public bool requiresSyntheticDoor;
            public int syntheticSide = -1;
        }

        private sealed class DoorPropExclusion
        {
            public readonly Dictionary<long, List<DoorFrontPlacement>> placements = new Dictionary<long, List<DoorFrontPlacement>>();
        }

        private sealed class DoorFrontPlacement
        {
            public Vector3 position;
            public Quaternion rotation;
            public Vector3 wallPoint;
            public Vector3 towardWall;
        }

        private sealed class BoundaryEdge
        {
            public BlockData block;
            public int side;
        }

        private sealed class BuildingDecision
        {
            public int number;
            public readonly Dictionary<int, byte> sections = new Dictionary<int, byte>();
            public readonly Dictionary<int, string> sectionLabels = new Dictionary<int, string>();
        }

        private sealed class DecisionLog
        {
            public int lot;
            public string zone;
            public string rci;
            public string style;
            public readonly List<BuildingDecision> buildings = new List<BuildingDecision>();
        }

        private static readonly ConditionalWeakTable<LotUnit, ConstructionPlan> plans = new ConditionalWeakTable<LotUnit, ConstructionPlan>();
        private static readonly ConditionalWeakTable<LotUnit, DoorPropExclusion> doorPropExclusions = new ConditionalWeakTable<LotUnit, DoorPropExclusion>();

        [HarmonyPatch(typeof(LotBuilding), nameof(LotBuilding.ConstructBlockData))]
        private static class DoorFrontPropPlanPatch
        {
            private static void Postfix(LotBuilding __instance, LotUnit lu)
            {
                if (__instance == null || lu?.data?.blockData == null ||
                    (lu.data.state != LotState.Constructing && lu.data.state != LotState.Upgrading)) return;
                try { BuildDoorFrontPropExclusion(lu, __instance); }
                catch (Exception) { doorPropExclusions.Remove(lu); }
            }
        }

        [HarmonyPatch(typeof(PropsLibrary), nameof(PropsLibrary.GetRandom))]
        private static class DoorFrontGroundPropPatch
        {
            private static void Postfix(LotUnit lu, PropType spot, int2 seed, int availableSpace,
                ref int propSize, ref GameObject __result)
            {
                if (__result == null || lu == null ||
                    !doorPropExclusions.TryGetValue(lu, out DoorPropExclusion exclusion) ||
                    !exclusion.placements.TryGetValue(SeedKey(seed.x, seed.y), out List<DoorFrontPlacement> placements)) return;
                float cellSize = LotManager._ != null ? LotManager._.cellSize : 6f;
                if (!TryGetPrefabLocalBounds(__result, out Bounds bounds)) return;

                foreach (DoorFrontPlacement placement in placements)
                {
                    if (PropTooLargeOrCloseToWall(__result, bounds, placement, lu, cellSize))
                    {
                        propSize = 0;
                        __result = null;
                        return;
                    }
                }
            }
        }

        internal static void BeginLogSession()
        {
            BeginLogSession(EnableDoorDecisionLogging);
        }

        private static void BeginLogSession(bool enabled)
        {
            if (!enabled) return;
            try
            {
                string folder = KeepStyleMod.Instance?.DoorLogFolder;
                if (string.IsNullOrEmpty(folder)) return;
                Directory.CreateDirectory(folder);
                File.WriteAllText(Path.Combine(folder, "KeepStyle.log"), string.Empty);
            }
            catch (Exception) { }
        }

        internal static void WriteLog(string message)
        {
            WriteLog(message, EnableDoorDecisionLogging);
        }

        private static void WriteLog(string message, bool enabled)
        {
            if (!enabled) return;
            try
            {
                string folder = KeepStyleMod.Instance?.DoorLogFolder;
                if (string.IsNullOrEmpty(folder)) return;
                Directory.CreateDirectory(folder);
                if (string.IsNullOrEmpty(message))
                {
                    File.AppendAllText(Path.Combine(folder, "KeepStyle.log"), Environment.NewLine);
                    return;
                }
                File.AppendAllText(Path.Combine(folder, "KeepStyle.log"),
                    DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss.fff") + " " + message + Environment.NewLine);
            }
            catch (Exception) { }
        }

        [HarmonyPatch(typeof(LotBuilding), nameof(LotBuilding.ConstructBlockData))]
        private static class ConstructionStartPatch
        {
            [HarmonyPriority(Priority.Last)]
            private static bool Prefix(LotBuilding __instance, LotUnit lu)
            {
                if (lu?.data == null || (lu.data.state != LotState.Constructing && lu.data.state != LotState.Upgrading))
                {
                    if (lu != null) plans.Remove(lu);
                    return true;
                }
                if (KeepStyleMod.Instance?.settings?.fixEntrances != true)
                {
                    plans.Remove(lu);
                    return true;
                }

                // Copy the game's ConstructBlockData sequence. Keep Style's own
                // post-PickStyles hook is called explicitly because this prefix
                // skips the original method body and its transpiler.
                __instance.UpdateAllTileShapes(lu);
                bool changedTiles = false;
                for (int x = 0; x < lu.data.xSize; x++)
                for (int z = 0; z < lu.data.zSize; z++)
                {
                    LotTile tile = lu.data.grid[x, z];
                    if (!tile.exists || tile.type != 0) continue;
                    int level = tile.level;
                    while (level >= 0 && tile.shape[level] == 5) level--;
                    if (level == tile.level) continue;
                    changedTiles = true;
                    if (level < 0) lu.SetTileType(tile, TileType.Free, userSet: false, overrideUser: true, 0);
                    else lu.data.grid[x, z].level = (byte)level;
                }
                if (changedTiles) __instance.UpdateAllTileShapes(lu);
                if (lu.isHouse || lu.rci == RCI.S) __instance.SetBuildingEntrance(lu);
                __instance.PickStyles(lu, Utils.ToV2Int(lu.lotSpline.GetPoint(0).position));
                try { KeepStyleMod.Instance?.ApplyStyleAfterOriginalPick(lu); }
                catch (Exception) { }
                lu.data.blockData = __instance.BlockDataOf(lu);
                lu.data.SetOccupants(LotBuilding.CountInhabitedBlocks(lu, lu.estate, lu.data.floorsReal));

                try
                {
                    plans.Remove(lu);
                    ConstructionPlan plan = BuildPlan(lu, __instance);
                    ApplyRotationOverrides(__instance, lu, plan);
                    plans.Add(lu, plan);
                }
                catch (Exception)
                {
                    plans.Remove(lu);
                }
                return false;
            }
        }

        [HarmonyPatch(typeof(LotBuilding), nameof(LotBuilding.GetSubSet))]
        private static class ConstructionSectionPatch
        {
            [HarmonyPriority(Priority.First)]
            private static bool Prefix(LotBuilding __instance, LotUnit lu, int floorBLOCK, BlockData bd, ref byte __result)
            {
                if (__instance == null || lu?.data == null) return true;

                // Copy of the game's LotBuilding.GetSubSet selection logic.
                int roofFloorBLOCK = __instance.GetRoofFloorBLOCK(lu, lu.isHouse);
                LotTile tileAt = lu.GetTileAt(bd.x, bd.z);
                byte result = (byte)((floorBLOCK == 0)
                    ? lu.data.set[4]
                    : ((bd.roof > 0)
                        ? lu.data.set[1]
                        : ((floorBLOCK == roofFloorBLOCK - 1)
                            ? lu.data.set[2]
                            : ((lu.data.set[6] == 1 && floorBLOCK == Mathf.RoundToInt(roofFloorBLOCK / 2))
                                ? lu.data.set[5]
                                : ((lu.data.set[6] != 2 || !Utils.IsEven(floorBLOCK))
                                    ? lu.data.set[3]
                                    : lu.data.set[5])))));

                if (lu.isHouse)
                    result = !tileAt.buildingEntrance
                        ? (byte)Utils.ToV2Int(tileAt.position).GetDeterministicR(0, 4)
                        : HouseEntranceSection(tileAt.shape[tileAt.level], tileAt.rotation[tileAt.level], tileAt.position);
                if (lu.rci == RCI.S)
                    result = (byte)(floorBLOCK == 0
                        ? (!tileAt.buildingEntrance ? lu.data.set[4] : Set.ServiceEntranceSubSet)
                        : (bd.roof <= 0 ? lu.data.set[3] : lu.data.set[1]));

                if (floorBLOCK == 0 &&
                    (lu.data.state == LotState.Constructing || lu.data.state == LotState.Upgrading) &&
                    plans.TryGetValue(lu, out ConstructionPlan plan) &&
                    plan.rowOverrides.TryGetValue(Key(bd.x, bd.z), out byte overrideRow))
                {
                    byte gameRow = result;
                    result = overrideRow;
                    int key = Key(bd.x, bd.z);
                    if (plan.loggedAppliedRowOverrides.Add(key))
                        WriteLog("subset-override lot=" + lu.data.lotIndex + " cell=" + bd.x + "," + bd.z +
                            " floor=" + floorBLOCK + " gameRow=" + gameRow + " appliedRow=" + overrideRow +
                            " state=" + lu.data.state + " style=" + plan.style?.name);
                }

                __result = result;
                return false;
            }
        }

        [HarmonyPatch(typeof(VPIGCatalog), nameof(VPIGCatalog.Build))]
        private static class SetADoorCatalogPatch
        {
            private static void Prefix(Assets assets)
            {
                try { AddSetADoorMeshesToCatalogSources(assets); }
                catch (Exception) { }
            }
        }

        [HarmonyPatch(typeof(VPIGBuildingRecordBuilder), nameof(VPIGBuildingRecordBuilder.Build))]
        private static class SetADoorRecordPatch
        {
            private static void Postfix(LotUnit lu, VPIGCatalog catalog, ref VPIGLotRecord __result)
            {
                try { RemoveSetADoorsNotFacingOutside(lu, catalog, __result); }
                catch (Exception) { }
            }
        }

        private static void AddSetADoorMeshesToCatalogSources(Assets assets)
        {
            if (assets?.allBuildingSets == null) return;
            if (setADoorPairMesh == null) setADoorPairMesh = BuildSetADoorPairMesh(1.5f);
            if (setADoorPairG1Mesh == null) setADoorPairG1Mesh = BuildSetADoorPairMesh(1f);
            HashSet<GameObject> visited = new HashSet<GameObject>();
            foreach (BuildingSets family in assets.allBuildingSets)
            {
                if (family?.lod0Sets == null) continue;
                foreach (Set style in family.lod0Sets)
                {
                    if (!IsSetAStyle(style)) continue;
                    for (int subset = 0; subset < Set.SubSetCount; subset++)
                    {
                        GameObject[] prefabs = style.GetSubSetArray(subset);
                        if (prefabs == null) continue;
                        foreach (GameObject prefab in prefabs)
                        {
                            if (!IsSetACustomDoorTarget(prefab) || !visited.Add(prefab)) continue;
                            SGBlockExtras extras = prefab.GetComponent<SGBlockExtras>() ?? prefab.AddComponent<SGBlockExtras>();
                            Mesh doorMesh = string.Equals(prefab.name, "G1I", StringComparison.Ordinal)
                                ? setADoorPairG1Mesh : setADoorPairMesh;
                            Mesh[] oldDoors = extras.doors ?? Array.Empty<Mesh>();
                            bool alreadyAdded = Array.Exists(oldDoors, mesh => mesh == doorMesh);
                            if (alreadyAdded) continue;
                            Vector3[] oldHinges = extras.hinges ?? Array.Empty<Vector3>();
                            Mesh[] newDoors = new Mesh[oldDoors.Length + 1];
                            Vector3[] newHinges = new Vector3[oldDoors.Length + 1];
                            Array.Copy(oldDoors, newDoors, oldDoors.Length);
                            Array.Copy(oldHinges, newHinges, Math.Min(oldHinges.Length, oldDoors.Length));
                            newDoors[newDoors.Length - 1] = doorMesh;
                            extras.doors = newDoors;
                            extras.hinges = newHinges;
                        }
                    }
                }
            }
        }

        private static void RemoveSetADoorsNotFacingOutside(LotUnit lot, VPIGCatalog catalog, VPIGLotRecord record)
        {
            if (lot?.data?.blockData == null || catalog == null || record == null ||
                setADoorPairMesh == null || setADoorPairG1Mesh == null ||
                !catalog.TryGetGeometryId(setADoorPairMesh, out int doorGeometryId) ||
                !catalog.TryGetGeometryId(setADoorPairG1Mesh, out int g1DoorGeometryId)) return;

            HashSet<int> exteriorTargets = new HashSet<int>();
            BuildingSets family = Assets._ != null ? Assets._.GetBuildingSets(lot) : null;
            int styleIndex = lot.data.set != null && lot.data.set.Length > 0 ? lot.data.set[0] : -1;
            Set style = family?.lod0Sets != null && styleIndex >= 0 && styleIndex < family.lod0Sets.Length
                ? family.lod0Sets[styleIndex] : null;
            if (style != null)
            {
                LotBuilding building = LotManager.building ?? new LotBuilding();
                foreach (BlockData block in lot.data.blockData)
                {
                    if (block.floorBLOCK != 0) continue;
                    byte row = building.GetSubSet(lot, 0, block);
                    GameObject prefab = style.GetSubSetOrNull(row, block.shape);
                    SectionDoorInfo doorInfo = ResolveSectionDoorInfo(lot, style, block, row, prefab, null);
                    if (!doorInfo.requiresSyntheticDoor) continue;
                    int side = doorInfo.syntheticSide;
                    if (IsExteriorSide(lot, block, side)) exteriorTargets.Add(Key(block.x, block.z));
                }
            }

            List<(int doorIndex, int blockIndex)> remove = new List<(int, int)>();
            for (int i = 0; i < record.doors.Count; i++)
            {
                int blockIndex = record.doors[i];
                if (blockIndex < 0 || blockIndex >= record.blocks.Count ||
                    (record.blocks[blockIndex].lod0GeometryId != doorGeometryId &&
                     record.blocks[blockIndex].lod0GeometryId != g1DoorGeometryId)) continue;
                Vector3 position = record.blocks[blockIndex].objectToWorld.GetColumn(3);
                bool keep = false;
                foreach (int key in exteriorTargets)
                {
                    int x = (key >> 8) - 128;
                    int z = (key & 255) - 128;
                    Vector3 tilePosition = lot.GetTileAt(x, z).position;
                    Vector3 delta = tilePosition - position;
                    delta.y = 0f;
                    if (delta.sqrMagnitude <= 0.25f) { keep = true; break; }
                }
                if (!keep) remove.Add((i, blockIndex));
            }

            remove.Sort((a, b) => b.doorIndex.CompareTo(a.doorIndex));
            foreach ((int doorIndex, int blockIndex) in remove)
            {
                record.doors.RemoveAt(doorIndex);
                record.doorPoints.RemoveAt(doorIndex);
            }
            List<int> removeBlockIndices = new List<int>();
            foreach ((int _, int blockIndex) in remove) removeBlockIndices.Add(blockIndex);
            removeBlockIndices.Sort((a, b) => b.CompareTo(a));
            foreach (int blockIndex in removeBlockIndices)
            {
                record.blocks.RemoveAt(blockIndex);
                for (int i = 0; i < record.doors.Count; i++)
                    if (record.doors[i] > blockIndex) record.doors[i]--;
            }
        }

        private static bool IsExteriorSide(LotUnit lot, BlockData block, int side)
        {
            LotTile neighbor = Adjacent(lot, block, side);
            return !neighbor.exists || neighbor.type != (byte)TileType.Building;
        }

        private static Mesh BuildSetADoorPairMesh(float centerOffset)
        {
            Mesh single = BuildSetADoorMesh();
            float recess = single.bounds.size.z * 0.5f;
            Quaternion toPositiveX = Quaternion.FromToRotation(Vector3.forward, Vector3.right);
            CombineInstance[] parts = new CombineInstance[2];
            for (int doorIndex = 0; doorIndex < parts.Length; doorIndex++)
            {
                float signedOffset = doorIndex == 0 ? -centerOffset : centerOffset;
                parts[doorIndex] = new CombineInstance
                {
                    mesh = single,
                    subMeshIndex = 0,
                    transform = Matrix4x4.TRS(
                        toPositiveX * (Vector3.right * signedOffset + Vector3.forward * (3.6f - recess * 1.5f)),
                        toPositiveX,
                        new Vector3(0.7f, 1f, 1f))
                };
            }
            Mesh pair = new Mesh { name = "Keep Style SetA entrance pair +X" };
            pair.CombineMeshes(parts, mergeSubMeshes: true, useMatrices: true, hasLightmapData: false);
            UnityEngine.Object.Destroy(single);
            return pair;
        }

        private static Mesh BuildSetADoorMesh()
        {
            Rect frame = new Rect(0.62f, 0.008f, 0.02f, 0.006f);
            Rect steel = new Rect(0.562f, 0.028f, 0.006f, 0.006f);
            Rect glassLeft = new Rect(0.815f, 0.03f, 0.08f, 0.2f);
            Rect glassRight = new Rect(0.9f, 0.03f, 0.08f, 0.2f);
            List<Vector3> vertices = new List<Vector3>();
            List<Vector3> normals = new List<Vector3>();
            List<Vector2> uv = new List<Vector2>();
            List<int> triangles = new List<int>();
            Box(-1.05f, 1.05f, 0f, 2.6f, -1f, 0f, frame);
            Face(-0.93f, -0.05f, 0.25f, 2.46f, 0.005f, glassLeft);
            Face(0.05f, 0.93f, 0.25f, 2.46f, 0.005f, glassRight);
            Box(-1.05f, -0.93f, 0f, 2.6f, 0f, 0.07f, frame);
            Box(0.93f, 1.05f, 0f, 2.6f, 0f, 0.07f, frame);
            Box(-0.93f, 0.93f, 2.46f, 2.6f, 0f, 0.07f, frame);
            Box(-0.93f, 0.93f, 0f, 0.25f, 0f, 0.05f, frame);
            Box(-0.05f, 0.05f, 0.25f, 2.46f, 0f, 0.05f, frame);
            Box(-0.93f, 0.93f, 2.02f, 2.09f, 0f, 0.04f, frame);
            Box(-0.15f, -0.115f, 0.9f, 1.35f, 0.06f, 0.095f, steel);
            Box(0.115f, 0.15f, 0.9f, 1.35f, 0.06f, 0.095f, steel);
            Box(-1.25f, 1.25f, 2.6f, 2.72f, -1f, 0.85f, frame);
            Mesh mesh = new Mesh { name = "Keep Style SetA entrance" };
            mesh.SetVertices(vertices);
            mesh.SetNormals(normals);
            mesh.SetUVs(0, uv);
            mesh.SetTriangles(triangles, 0);
            mesh.RecalculateBounds();
            return mesh;

            void Box(float x0, float x1, float y0, float y1, float z0, float z1, Rect picture)
            {
                int start = vertices.Count;
                AddSetABox(vertices, normals, uv, triangles, x0, x1, y0, y1, z0 - z1, picture, picture);
                for (int i = start; i < vertices.Count; i++) vertices[i] += Vector3.forward * z1;
            }

            void Face(float x0, float x1, float y0, float y1, float z, Rect picture)
            {
                AddSetAQuad(vertices, normals, uv, triangles, new Vector3(x0, y0, z), new Vector3(x1, y0, z),
                    new Vector3(x1, y1, z), new Vector3(x0, y1, z), Vector3.forward, picture);
            }
        }

        private static void AddSetABox(List<Vector3> vertices, List<Vector3> normals, List<Vector2> uv,
            List<int> triangles, float x0, float x1, float y0, float y1, float z0, Rect front, Rect sides)
        {
            AddSetAQuad(vertices, normals, uv, triangles, new Vector3(x0, y0, 0f), new Vector3(x1, y0, 0f),
                new Vector3(x1, y1, 0f), new Vector3(x0, y1, 0f), Vector3.forward, front);
            AddSetAQuad(vertices, normals, uv, triangles, new Vector3(x1, y0, z0), new Vector3(x0, y0, z0),
                new Vector3(x0, y1, z0), new Vector3(x1, y1, z0), Vector3.back, sides);
            AddSetAQuad(vertices, normals, uv, triangles, new Vector3(x0, y0, z0), new Vector3(x0, y0, 0f),
                new Vector3(x0, y1, 0f), new Vector3(x0, y1, z0), Vector3.left, sides);
            AddSetAQuad(vertices, normals, uv, triangles, new Vector3(x1, y0, 0f), new Vector3(x1, y0, z0),
                new Vector3(x1, y1, z0), new Vector3(x1, y1, 0f), Vector3.right, sides);
            AddSetAQuad(vertices, normals, uv, triangles, new Vector3(x0, y1, 0f), new Vector3(x1, y1, 0f),
                new Vector3(x1, y1, z0), new Vector3(x0, y1, z0), Vector3.up, sides);
            AddSetAQuad(vertices, normals, uv, triangles, new Vector3(x0, y0, z0), new Vector3(x1, y0, z0),
                new Vector3(x1, y0, 0f), new Vector3(x0, y0, 0f), Vector3.down, sides);
        }

        private static void AddSetAQuad(List<Vector3> vertices, List<Vector3> normals, List<Vector2> uv,
            List<int> triangles, Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 normal, Rect texture)
        {
            int start = vertices.Count;
            vertices.Add(a); vertices.Add(b); vertices.Add(c); vertices.Add(d);
            for (int i = 0; i < 4; i++) normals.Add(normal);
            uv.Add(new Vector2(texture.xMin, texture.yMin));
            uv.Add(new Vector2(texture.xMax, texture.yMin));
            uv.Add(new Vector2(texture.xMax, texture.yMax));
            uv.Add(new Vector2(texture.xMin, texture.yMax));
            triangles.Add(start); triangles.Add(start + 1); triangles.Add(start + 2);
            triangles.Add(start); triangles.Add(start + 2); triangles.Add(start + 3);
        }

        private static byte HouseEntranceSection(int shape, int rotation, Vector3 position)
        {
            if (shape == 1)
                return rotation == 3 ? (byte)5 : (byte)4;
            return (byte)Utils.ToV2Int(position).GetDeterministicR(4, 6);
        }

        private static ConstructionPlan BuildPlan(LotUnit lot, LotBuilding building)
        {
            ConstructionPlan plan = new ConstructionPlan();
            BuildingSets family = Assets._.GetBuildingSets(lot);
            if (family?.lod0Sets == null || lot.data.set == null || lot.data.set.Length == 0) return plan;
            int styleIndex = lot.data.set[0];
            if (styleIndex < 0 || styleIndex >= family.lod0Sets.Length) return plan;
            Set style = family.lod0Sets[styleIndex];
            plan.style = style;
            List<List<BlockData>> components = GroundComponents(lot);
            HashSet<int> occupied = new HashSet<int>();
            foreach (List<BlockData> component in components)
                foreach (BlockData block in component) occupied.Add(Key(block.x, block.z));

            DecisionLog log = new DecisionLog
            {
                lot = lot.data.lotIndex,
                zone = lot.estate.ToString(),
                rci = lot.rci.ToString(),
                style = style.name
            };

            if (!IsBuiltInEntranceFixStyle(style) || KeepStyleMod.Instance?.settings?.fixEntrances != true)
                return plan;
            WriteLog(string.Empty);
            WriteLog("plan-start lot=" + log.lot + " zone=" + log.zone + " rci=" + log.rci +
                " style=" + log.style);
            int componentNumber = 0;
            foreach (List<BlockData> component in components)
            {
                BuildingDecision decision = new BuildingDecision { number = ++componentNumber };
                log.buildings.Add(decision);
                List<BoundaryEdge> boundary = Boundary(component, occupied);

                foreach (BlockData block in component)
                {
                    byte current = building.GetSubSet(lot, 0, block);
                    GameObject prefab = style.GetSubSetOrNull(current, block.shape);
                    StoreSectionLabel(lot, decision, style, block, current, plan);
                    if (ResolveSectionDoorInfo(lot, style, block, current, prefab, plan).sideMask == 0) continue;

                    int beforeCost = CountForbiddenExits(lot, style, block, prefab, current, boundary, plan, out int beforeExits);
                    ChooseBestSection(lot, style, block, current, boundary, plan,
                        out int chosenRow, out byte chosenShape, out byte chosenRotation);
                    BlockData chosenBlock = block;
                    chosenBlock.shape = chosenShape;
                    chosenBlock.rotationY = chosenRotation;
                    GameObject chosenPrefab = style.GetSubSetOrNull(chosenRow, chosenShape);
                    int afterCost = chosenRow >= 0
                        ? CountForbiddenExits(lot, style, chosenBlock, chosenPrefab, chosenRow, boundary, plan, out _)
                        : int.MaxValue;
                    if (chosenRow >= 0 && chosenRow != current)
                    {
                        plan.rowOverrides[Key(block.x, block.z)] = (byte)chosenRow;
                    }
                    if (chosenShape != block.shape)
                        plan.shapeOverrides[Key(block.x, block.z)] = chosenShape;
                    if (chosenRotation != block.rotationY)
                        plan.rotationOverrides[Key(block.x, block.z)] = chosenRotation;
                    if (chosenRow != current || chosenShape != block.shape || chosenRotation != block.rotationY)
                        StoreSectionLabel(lot, decision, style, chosenBlock, (byte)chosenRow, plan);
                    int labelKey = Key(block.x, block.z);
                    if (decision.sectionLabels.TryGetValue(labelKey, out string sectionLabel))
                        decision.sectionLabels[labelKey] = sectionLabel + " choice=" + current + "->" + chosenRow +
                            " shape=" + (Shape)block.shape + "->" + (Shape)chosenShape +
                            " rot=" + DataConverter.ByteToRotation(block.rotationY).ToString("0") + "->" +
                            DataConverter.ByteToRotation(chosenRotation).ToString("0") +
                            " forbiddenCost=" + beforeCost + "->" + afterCost + " exits=" + beforeExits +
                            (beforeCost > 0 ? " candidates=[" + CandidateOrientationSummary(lot, style, block, boundary, plan) + "]" : "");
                }

                foreach (BlockData block in component)
                {
                    int key = Key(block.x, block.z);
                    BlockData effectiveBlock = block;
                    if (plan.shapeOverrides.TryGetValue(key, out byte shaped)) effectiveBlock.shape = shaped;
                    if (plan.rotationOverrides.TryGetValue(key, out byte rotated)) effectiveBlock.rotationY = rotated;
                    int row = plan.rowOverrides.TryGetValue(key, out byte planned)
                        ? planned : building.GetSubSet(lot, 0, block);
                    GameObject prefab = style.GetSubSetOrNull(row, effectiveBlock.shape);
                    SectionDoorInfo doorInfo = ResolveSectionDoorInfo(lot, style, effectiveBlock, row, prefab, plan);
                    if (!doorInfo.requiresSyntheticDoor) continue;
                    BoundaryEdge selectedEdge = boundary.Find(edge => SameCell(edge.block, block) &&
                        edge.side == doorInfo.syntheticSide);
                    if (selectedEdge == null) continue;
                    plan.setADoorSides[key] = doorInfo.syntheticSide;
                    StoreSectionLabel(lot, decision, style, effectiveBlock, (byte)row, plan);
                }

                if (HasEntrance(lot, style, component, plan, building)) continue;
                List<BoundaryEdge> ordered = OrderFromRoad(lot, component, boundary);
                BoundaryEdge chosen = ordered.Find(edge => CanPlaceEntrance(lot, style, edge.block, edge.side, occupied));
                if (chosen == null)
                {
                    chosen = ordered.Find(edge => EntranceRow(lot, edge.block, style) >= 0);
                }
                if (chosen == null) continue;

                int entryRow = EntranceRow(lot, chosen.block, style);
                plan.rowOverrides[Key(chosen.block.x, chosen.block.z)] = (byte)entryRow;
                StoreSectionLabel(lot, decision, style, chosen.block, (byte)entryRow, plan);
                foreach (BlockData block in component)
                {
                    int key = Key(block.x, block.z);
                    BlockData effectiveBlock = block;
                    if (plan.shapeOverrides.TryGetValue(key, out byte shaped)) effectiveBlock.shape = shaped;
                    if (plan.rotationOverrides.TryGetValue(key, out byte rotated)) effectiveBlock.rotationY = rotated;
                    int row = plan.rowOverrides.TryGetValue(key, out byte planned)
                        ? planned : building.GetSubSet(lot, 0, block);
                    StoreSectionLabel(lot, decision, style, effectiveBlock, (byte)row, plan);
                }
            }
            Flush(log);
            return plan;
        }

        private static void ApplyRotationOverrides(LotBuilding building, LotUnit lot, ConstructionPlan plan)
        {
            if (building == null || lot?.data?.blockData == null || plan == null ||
                (plan.rotationOverrides.Count == 0 && plan.shapeOverrides.Count == 0)) return;
            HashSet<int> applied = new HashSet<int>();
            foreach (KeyValuePair<int, byte> entry in plan.rotationOverrides)
            {
                int x = (entry.Key >> 8) - 128;
                int z = (entry.Key & 255) - 128;
                if (x < 0 || x >= lot.data.xSize || z < 0 || z >= lot.data.zSize) continue;
                LotTile tile = lot.data.grid[x, z];
                if (tile.rotation == null || tile.rotation.Length == 0) continue;
                tile.rotation[0] = entry.Value;
                lot.data.grid[x, z] = tile;
                if (applied.Add(entry.Key))
                {
                    WriteLog("rotation-plan lot=" + lot.data.lotIndex + " cell=" + x + "," + z +
                        " chosenRotation=" + DataConverter.ByteToRotation(entry.Value).ToString("0") +
                        " style=" + plan.style?.name);
                }
            }
            // Rebuild the construction blocks through the game's own converter
            // so every block receives the same shape/rotation snapshot as vanilla.
            lot.data.blockData = building.BlockDataOf(lot);
            for (int i = 0; i < lot.data.blockData.Length; i++)
            {
                BlockData block = lot.data.blockData[i];
                if (block.floorBLOCK != 0) continue;
                int key = Key(block.x, block.z);
                bool changed = false;
                if (plan.rotationOverrides.TryGetValue(key, out byte rotation))
                {
                    block.rotationY = rotation;
                    changed = true;
                }
                if (plan.shapeOverrides.TryGetValue(key, out byte shape))
                {
                    block.shape = shape;
                    changed = true;
                }
                if (!changed) continue;
                lot.data.blockData[i] = block;
                if (plan.rotationOverrides.ContainsKey(key) || plan.shapeOverrides.ContainsKey(key))
                    WriteLog("rotation-applied lot=" + lot.data.lotIndex + " cell=" + block.x + "," + block.z +
                        " shape=" + (Shape)block.shape + " rotation=" +
                        DataConverter.ByteToRotation(block.rotationY).ToString("0") +
                        " prefab=" + plan.style?.GetSubSetOrNull(
                            plan.rowOverrides.TryGetValue(key, out byte row) ? row : 0, block.shape)?.name +
                        " style=" + plan.style?.name);
            }
        }

        private static void StoreSectionLabel(LotUnit lot, BuildingDecision building, Set style, BlockData block,
            byte row, ConstructionPlan plan)
        {
            int key = Key(block.x, block.z);
            building.sections[key] = row;
            GameObject prefab = style.GetSubSetOrNull(row, block.shape);
            StringBuilder label = new StringBuilder("x=").Append(block.x).Append(",z=").Append(block.z)
                .Append(" row=").Append(row.ToString("D2")).Append(" shape=").Append((Shape)block.shape)
                .Append(" rot=").Append(DataConverter.ByteToRotation(block.rotationY).ToString("0"))
                .Append(" prefab=").Append(prefab != null ? prefab.name : "<null>");
            if (IsSetAStyle(style) && IsSetACustomDoorTarget(prefab))
                label.Append(" setADoorTarget=yes");
            label.Append(" exits=");
            bool firstExit = true;
            for (int side = 0; side < 4; side++)
                if (HasDoorFacingSide(lot, style, block, prefab, row, side, plan))
                {
                    if (!firstExit) label.Append(',');
                    firstExit = false;
                    label.Append(SideName(side));
                }
            if (firstExit) label.Append("none");
            label.Append(" sides[");
            for (int side = 0; side < 4; side++)
            {
                if (side > 0) label.Append(';');
                LotTile adjacent = Adjacent(lot, block, side);
                label.Append(SideName(side)).Append(':')
                    .Append(HasDoorFacingSide(lot, style, block, prefab, row, side, plan) ? "door" : "wall").Append('@');
                if (adjacent.exists && adjacent.type == (byte)TileType.Building)
                    label.Append("building");
                else
                {
                    bool allowed = IsAllowedSide(lot, block, side, out string surface);
                    label.Append(allowed ? "allowed:" : "forbidden:").Append(surface);
                }
            }
            label.Append(']');
            if (prefab != null)
            {
                Quaternion rotation = lot.data.lotRotation * Quaternion.Euler(0f, DataConverter.ByteToRotation(block.rotationY), 0f);
                label.Append(" sideMap[");
                Vector3[] localFaces = { Vector3.right, Vector3.forward, Vector3.left, Vector3.back };
                for (int i = 0; i < localFaces.Length; i++)
                {
                    if (i > 0) label.Append(',');
                    label.Append(LocalFaceName(i)).Append('>').Append(SideName(WorldToLotSide(lot, rotation * localFaces[i])));
                }
                label.Append(']');
                SGBlockExtras extras = prefab.GetComponent<SGBlockExtras>();
                if (extras?.doors != null && extras.hinges != null)
                {
                    label.Append(" prefabDoors[");
                    int count = Math.Min(extras.doors.Length, extras.hinges.Length);
                    for (int i = 0; i < count; i++)
                    {
                        if (i > 0) label.Append(',');
                        if (extras.doors[i] == null) { label.Append("null"); continue; }
                        Vector3 center = extras.hinges[i] + extras.doors[i].bounds.center;
                        Vector3 local = prefab.transform.InverseTransformPoint(extras.transform.TransformPoint(center));
                        int face = DirectionSide(local);
                        label.Append(LocalFaceName(face)).Append('>').Append(SideName(WorldToLotSide(lot, rotation * FaceVector(face))));
                    }
                    label.Append(']');
                }
                else label.Append(" prefabDoors=none");
            }
            if (plan.setADoorSides.TryGetValue(key, out int customSide))
                label.Append(" keepstyleDoor=").Append(SideName(customSide));
            building.sectionLabels[key] = label.ToString();
        }

        private static bool HasDoorFacingSide(LotUnit lot, Set style, BlockData block,
            GameObject prefab, int row, int side, ConstructionPlan plan)
        {
            if (side < 0 || side > 3) return false;
            return (ResolveSectionDoorInfo(lot, style, block, row, prefab, plan).sideMask & (1 << side)) != 0;
        }

        private static SectionDoorInfo ResolveSectionDoorInfo(LotUnit lot, Set style, BlockData block,
            int row, GameObject prefab, ConstructionPlan plan)
        {
            int key = Key(block.x, block.z);
            if (plan != null && plan.rotationOverrides.TryGetValue(key, out byte plannedRotation))
                block.rotationY = plannedRotation;
            if (plan != null && plan.setADoorSides.TryGetValue(key, out int plannedSetADoorSide))
                return new SectionDoorInfo { sideMask = 1 << plannedSetADoorSide };

            if (TryResolveSyntheticDoor(lot, style, block, prefab, out int syntheticSide))
                return new SectionDoorInfo
                {
                    sideMask = 1 << syntheticSide,
                    requiresSyntheticDoor = true,
                    syntheticSide = syntheticSide
                };

            if (HasTaggedDoor(prefab))
            {
                int mask = 0;
                for (int side = 0; side < 4; side++)
                    if (TaggedDoorFacesSide(lot, block, prefab, side)) mask |= 1 << side;
                return new SectionDoorInfo { sideMask = mask };
            }

            bool hasNamedFeature = false;
            int namedMask = 0;
            for (int side = 0; side < 4; side++)
            {
                bool matchesSide = TryGetNamedEntranceSide(lot, block, prefab, side, out bool found);
                hasNamedFeature |= found;
                if (matchesSide) namedMask |= 1 << side;
            }
            if (hasNamedFeature) return new SectionDoorInfo { sideMask = namedMask };
            return new SectionDoorInfo { sideMask = IsEntranceRow(lot, row) ? 0xF : 0 };
        }

        private static bool TryResolveSyntheticDoor(LotUnit lot, Set style, BlockData block,
            GameObject prefab, out int side)
        {
            side = -1;
            if (KeepStyleMod.Instance?.settings?.fixSetADoors != true || !IsSetAStyle(style) ||
                !IsSetACustomDoorTarget(prefab)) return false;
            side = SetADoorSide(lot, block, prefab);
            return side >= 0 && side < 4;
        }

        private static void BuildDoorFrontPropExclusion(LotUnit lot, LotBuilding building)
        {
            doorPropExclusions.Remove(lot);
            BuildingSets family = Assets._.GetBuildingSets(lot);
            if (family?.lod0Sets == null || lot.data.set == null || lot.data.set.Length == 0 ||
                lot.data.set[0] >= family.lod0Sets.Length) return;
            Set style = family.lod0Sets[lot.data.set[0]];
            if (!IsBuiltInEntranceFixStyle(style)) return;

            List<List<BlockData>> components = GroundComponents(lot);
            HashSet<int> occupied = new HashSet<int>();
            foreach (List<BlockData> component in components)
                foreach (BlockData block in component) occupied.Add(Key(block.x, block.z));

            DoorPropExclusion exclusion = new DoorPropExclusion();
            plans.TryGetValue(lot, out ConstructionPlan plan);
            foreach (List<BlockData> component in components)
            {
                List<BoundaryEdge> boundary = Boundary(component, occupied);
                foreach (BlockData block in component)
                {
                    int row = building.GetSubSet(lot, 0, block);
                    GameObject prefab = style.GetSubSetOrNull(row, block.shape);
                    SectionDoorInfo doorInfo = ResolveSectionDoorInfo(lot, style, block, row, prefab, plan);
                    if (doorInfo.sideMask == 0) continue;
                    foreach (BoundaryEdge edge in boundary)
                    {
                        if (!SameCell(edge.block, block)) continue;
                        if (!HasDoorFacingSide(lot, style, block, prefab, row, edge.side, plan)) continue;
                        LotTile front = Adjacent(lot, block, edge.side);
                        if (!front.exists || front.type != (byte)TileType.Prop) continue;
                        Vector3 outward = SideOutward(lot.data, edge.side).normalized;
                        Vector3 wallPoint = lot.GetTileAt(block.x, block.z).position + outward *
                            (LotManager._ != null ? LotManager._.cellSize : 6f) * .5f;
                        int2 groundSeed = new int2((int)front.position.x,
                            (int)front.position.z + 7919 * lot.data.lotIndex);
                        Quaternion groundRotation = lot.data.lotRotation *
                            Quaternion.Euler(0f, Utils.GetRandomRotation(groundSeed), 0f);
                        AddDoorFrontPlacement(exclusion, GroundPropSeedKey(lot, front), new DoorFrontPlacement
                        {
                            position = front.position,
                            rotation = groundRotation,
                            wallPoint = wallPoint,
                            towardWall = -outward
                        });
                        if (lot.pus != null)
                            foreach (PropUnit prop in lot.pus)
                                if (IsInsideCell(lot, prop.position, front.position))
                                {
                                    int2 seed = new int2((int)(prop.position.x * 10f) + 7919 * (int)(prop.position.y * 10f),
                                        (int)(prop.position.z * 10f) + 7919 * lot.data.lotIndex);
                                    Vector3 position = prop.position;
                                    Quaternion rotation;
                                    if (prop.propType == PropType.Roof)
                                        rotation = lot.data.lotRotation * Quaternion.Euler(0f,
                                            prop.rotationY + Utils.GetRandomRotation(seed), 0f);
                                    else if (prop.propType == PropType.Parking && prop.space == 0)
                                        rotation = Quaternion.Euler(0f, prop.rotationY, 0f);
                                    else if (prop.propType == PropType.Parking)
                                    {
                                        rotation = Quaternion.Euler(0f, prop.rotationY + Utils.GetRandomRotation(seed), 0f);
                                        position += new Vector3(seed.GetDeterministic01(9002) * 2f - 1f, 0f,
                                            seed.GetDeterministic01(9003) * 2f - 1f);
                                    }
                                    else rotation = Quaternion.Euler(0f, prop.rotationY, 0f);
                                    AddDoorFrontPlacement(exclusion, PropUnitSeedKey(lot, prop), new DoorFrontPlacement
                                    {
                                        position = position,
                                        rotation = rotation,
                                        wallPoint = wallPoint,
                                        towardWall = -outward
                                    });
                                }
                    }
                }
            }
            doorPropExclusions.Add(lot, exclusion);
        }

        private static bool IsSetAStyle(Set style)
        {
            return style != null && string.Equals(style.name, "SetA", StringComparison.OrdinalIgnoreCase) &&
                string.IsNullOrEmpty(style.contentID);
        }

        private static bool IsBuiltInEntranceFixStyle(Set style)
        {
            if (style == null || !string.IsNullOrEmpty(style.contentID)) return false;
            return string.Equals(style.name, "SetA", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(style.name, "SetB", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(style.name, "SetC", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsSetACustomDoorTarget(GameObject prefab)
        {
            return TryGetSetADoorLocalSide(prefab, out _);
        }

        private static int SetADoorSide(LotUnit lot, BlockData block, GameObject prefab)
        {
            Quaternion rotation = lot.data.lotRotation *
                Quaternion.Euler(0f, DataConverter.ByteToRotation(block.rotationY), 0f);
            if (!TryGetSetADoorLocalSide(prefab, out Vector3 localSide))
                return -1;
            return WorldToLotSide(lot, rotation * localSide);
        }

        private static bool TryGetSetADoorLocalSide(GameObject prefab, out Vector3 localSide)
        {
            localSide = Vector3.zero;
            if (prefab == null) return false;
            switch (prefab.name)
            {
                case "G0I":
                case "G1I":
                    localSide = Vector3.right;
                    return true;
                default:
                    return false;
            }
        }

        private static long GroundPropSeedKey(LotUnit lot, LotTile tile)
        {
            return SeedKey((int)tile.position.x, (int)tile.position.z + 7919 * lot.data.lotIndex);
        }

        private static void AddDoorFrontPlacement(DoorPropExclusion exclusion, long seed, DoorFrontPlacement placement)
        {
            if (!exclusion.placements.TryGetValue(seed, out List<DoorFrontPlacement> placements))
            {
                placements = new List<DoorFrontPlacement>();
                exclusion.placements.Add(seed, placements);
            }
            placements.Add(placement);
        }

        private static long PropUnitSeedKey(LotUnit lot, PropUnit prop)
        {
            return SeedKey((int)(prop.position.x * 10f) + 7919 * (int)(prop.position.y * 10f),
                (int)(prop.position.z * 10f) + 7919 * lot.data.lotIndex);
        }

        private static bool IsInsideCell(LotUnit lot, Vector3 position, Vector3 center)
        {
            float cellSize = LotManager._ != null ? LotManager._.cellSize : 6f;
            Vector3 delta = position - center;
            if (Mathf.Abs(delta.y) > Mathf.Max(1.5f, cellSize * .25f)) return false;
            delta.y = 0f;
            return Mathf.Abs(Vector3.Dot(delta, lot.data.moveX.normalized)) <= cellSize * .5f &&
                Mathf.Abs(Vector3.Dot(delta, lot.data.moveZ.normalized)) <= cellSize * .5f;
        }

        private static bool TryGetPrefabLocalBounds(GameObject prefab, out Bounds bounds)
        {
            bool hasBounds = false;
            bounds = default;
            Matrix4x4 worldToRoot = prefab.transform.worldToLocalMatrix;

            foreach (MeshFilter filter in prefab.GetComponentsInChildren<MeshFilter>(true))
            {
                if (filter.sharedMesh == null) continue;
                IncludeLocalBounds(filter.sharedMesh.bounds,
                    worldToRoot * filter.transform.localToWorldMatrix, ref hasBounds, ref bounds);
            }
            foreach (SkinnedMeshRenderer renderer in prefab.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                IncludeLocalBounds(renderer.localBounds,
                    worldToRoot * renderer.transform.localToWorldMatrix, ref hasBounds, ref bounds);
            return hasBounds;
        }

        private static void IncludeLocalBounds(Bounds source, Matrix4x4 toRoot, ref bool hasBounds, ref Bounds total)
        {
            Vector3 min = source.min;
            Vector3 max = source.max;
            for (int x = 0; x < 2; x++)
            for (int y = 0; y < 2; y++)
            for (int z = 0; z < 2; z++)
            {
                Vector3 corner = toRoot.MultiplyPoint3x4(new Vector3(
                    x == 0 ? min.x : max.x,
                    y == 0 ? min.y : max.y,
                    z == 0 ? min.z : max.z));
                if (!hasBounds) { total = new Bounds(corner, Vector3.zero); hasBounds = true; }
                else total.Encapsulate(corner);
            }
        }

        private static bool PropTooLargeOrCloseToWall(GameObject prefab, Bounds localBounds,
            DoorFrontPlacement placement, LotUnit lot, float cellSize)
        {
            Transform root = prefab.transform;
            Matrix4x4 toWorld = Matrix4x4.TRS(
                placement.position + placement.rotation * root.localPosition,
                placement.rotation * root.localRotation,
                root.localScale);
            Vector3 axisX = lot.data.moveX.normalized;
            Vector3 axisZ = lot.data.moveZ.normalized;
            Vector3 min = localBounds.min;
            Vector3 max = localBounds.max;
            float minX = float.PositiveInfinity, maxX = float.NegativeInfinity;
            float minY = float.PositiveInfinity, maxY = float.NegativeInfinity;
            float minZ = float.PositiveInfinity, maxZ = float.NegativeInfinity;
            float nearestWallProjection = float.NegativeInfinity;
            Vector3 towardWall = placement.towardWall.normalized;
            for (int x = 0; x < 2; x++)
            for (int y = 0; y < 2; y++)
            for (int z = 0; z < 2; z++)
            {
                Vector3 corner = toWorld.MultiplyPoint3x4(new Vector3(
                    x == 0 ? min.x : max.x,
                    y == 0 ? min.y : max.y,
                    z == 0 ? min.z : max.z));
                float alongX = Vector3.Dot(corner, axisX);
                float alongY = Vector3.Dot(corner, Vector3.up);
                float alongZ = Vector3.Dot(corner, axisZ);
                minX = Mathf.Min(minX, alongX); maxX = Mathf.Max(maxX, alongX);
                minY = Mathf.Min(minY, alongY); maxY = Mathf.Max(maxY, alongY);
                minZ = Mathf.Min(minZ, alongZ); maxZ = Mathf.Max(maxZ, alongZ);
                nearestWallProjection = Mathf.Max(nearestWallProjection, Vector3.Dot(corner, towardWall));
            }

            float maxSide = cellSize * .25f;
            if (maxX - minX > maxSide || maxY - minY > maxSide || maxZ - minZ > maxSide) return true;
            float wallProjection = Vector3.Dot(placement.wallPoint, towardWall);
            return wallProjection - nearestWallProjection < .5f;
        }

        private static long SeedKey(int x, int z)
        {
            return ((long)(uint)x << 32) | (uint)z;
        }

        private static void Flush(DecisionLog log)
        {
            StringBuilder text = new StringBuilder("lot=").Append(log.lot)
                .Append(" zone=").Append(log.zone)
                .Append(" rci=").Append(log.rci)
                .Append(" style=").Append(log.style);
            foreach (BuildingDecision building in log.buildings)
            {
                text.Append("\n  building=").Append(building.number);
                AppendGroundSectionMap(text, building);
            }
            WriteLog(string.Empty);
            WriteLog(text.ToString());
        }

        private static void AppendGroundSectionMap(StringBuilder text, BuildingDecision building)
        {
            if (building.sections.Count == 0) return;
            int minX = int.MaxValue, maxX = int.MinValue;
            int minZ = int.MaxValue, maxZ = int.MinValue;
            foreach (int key in building.sections.Keys)
            {
                int x = (key >> 8) - 128;
                int z = (key & 255) - 128;
                minX = Math.Min(minX, x);
                maxX = Math.Max(maxX, x);
                minZ = Math.Min(minZ, z);
                maxZ = Math.Max(maxZ, z);
            }

            List<int> orderedKeys = new List<int>(building.sections.Keys);
            orderedKeys.Sort((a, b) =>
            {
                int az = (a & 255) - 128;
                int bz = (b & 255) - 128;
                int compare = bz.CompareTo(az);
                return compare != 0 ? compare : ((a >> 8) - 128).CompareTo((b >> 8) - 128);
            });
            int idWidth = Math.Max(2, orderedKeys.Count.ToString().Length);
            int columnWidth = idWidth + 3;
            Dictionary<int, string> ids = new Dictionary<int, string>();
            for (int i = 0; i < orderedKeys.Count; i++) ids[orderedKeys[i]] = (i + 1).ToString("D" + idWidth);

            text.Append("\n    ground section map (# = legend below; x increases left, z decreases downward)");
            text.Append("\n       ");
            for (int x = maxX; x >= minX; x--)
                text.Append(CenterInColumn("x=" + x, columnWidth));
            for (int z = maxZ; z >= minZ; z--)
            {
                text.Append("\n z=").Append(z.ToString().PadLeft(3)).Append(" ");
                for (int x = maxX; x >= minX; x--)
                {
                    text.Append(ids.ContainsKey(Key(x, z))
                        ? "+" + new string('-', idWidth) + "+ " : new string(' ', columnWidth));
                }
                text.Append("\n       ");
                for (int x = maxX; x >= minX; x--)
                {
                    if (ids.TryGetValue(Key(x, z), out string id))
                        text.Append('|').Append(id).Append("| ");
                    else text.Append(new string(' ', columnWidth));
                }
                text.Append("\n       ");
                for (int x = maxX; x >= minX; x--)
                    text.Append(ids.ContainsKey(Key(x, z))
                        ? "+" + new string('-', idWidth) + "+ " : new string(' ', columnWidth));
            }

            text.Append("\n    section legend:");
            foreach (int key in orderedKeys)
            {
                if (!building.sectionLabels.TryGetValue(key, out string label)) continue;
                text.Append("\n      #").Append(ids[key]).Append(' ').Append(label);
            }
        }

        private static string CenterInColumn(string value, int width)
        {
            if (value.Length >= width) return value;
            int left = (width - value.Length) / 2;
            return new string(' ', left) + value + new string(' ', width - value.Length - left);
        }

        private static bool HasEntrance(LotUnit lot, Set style, List<BlockData> component, ConstructionPlan plan, LotBuilding building)
        {
            HashSet<int> occupied = new HashSet<int>();
            foreach (BlockData block in lot.data.blockData)
                if (block.floorBLOCK == 0) occupied.Add(Key(block.x, block.z));
            List<BoundaryEdge> boundary = Boundary(component, occupied);
            foreach (BlockData block in component)
            {
                int key = Key(block.x, block.z);
                BlockData effectiveBlock = block;
                if (plan.shapeOverrides.TryGetValue(key, out byte shaped)) effectiveBlock.shape = shaped;
                if (plan.rotationOverrides.TryGetValue(key, out byte rotated)) effectiveBlock.rotationY = rotated;
                int row = plan.rowOverrides.TryGetValue(Key(block.x, block.z), out byte planned)
                    ? planned : building.GetSubSet(lot, 0, block);
                GameObject prefab = style.GetSubSetOrNull(row, effectiveBlock.shape);
                foreach (BoundaryEdge edge in boundary)
                    if (SameCell(edge.block, effectiveBlock) &&
                        HasDoorFacingSide(lot, style, effectiveBlock, prefab, row, edge.side, plan) &&
                        IsAllowedSide(lot, effectiveBlock, edge.side, out _)) return true;
            }
            return false;
        }

        private static bool IsEntranceRow(LotUnit lot, int row)
        {
            if (lot.isHouse) return row == 4 || row == 5;
            if (lot.rci == RCI.S) return row == Set.ServiceEntranceSubSet;
            return row == 0 || row == 1;
        }

        private static void ChooseBestSection(LotUnit lot, Set style, BlockData block, int current,
            List<BoundaryEdge> boundary, ConstructionPlan plan, out int chosenRow, out byte chosenShape,
            out byte chosenRotation)
        {
            GameObject currentPrefab = style.GetSubSetOrNull(current, block.shape);
            int currentForbidden = CountForbiddenExits(lot, style, block, currentPrefab, current, boundary, plan, out int currentExits);
            int currentAllowed = CountAllowedExits(lot, style, block, currentPrefab, current, boundary, plan);

            int bestForbidden = int.MaxValue;
            int bestAllowed = int.MinValue;
            chosenRow = current;
            chosenShape = block.shape;
            chosenRotation = block.rotationY;
            for (int row = 0; row <= 5; row++)
            {
                GameObject prefab = style.GetSubSetOrNull(row, block.shape);
                if (prefab == null) continue;
                for (byte rotation = 0; rotation < 4; rotation++)
                {
                    BlockData candidate = block;
                    candidate.rotationY = rotation;
                    if (ResolveSectionDoorInfo(lot, style, candidate, row, prefab, null).sideMask == 0)
                        continue;
                    int forbidden = CountForbiddenExits(lot, style, candidate, prefab, row, boundary, plan, out _);
                    int allowed = CountAllowedExits(lot, style, candidate, prefab, row, boundary, plan);
                    if (forbidden < bestForbidden || (forbidden == bestForbidden && allowed > bestAllowed))
                    {
                        bestForbidden = forbidden;
                        bestAllowed = allowed;
                        chosenRow = row;
                        chosenRotation = rotation;
                    }
                }
            }

            if (bestForbidden == int.MaxValue ||
                (bestForbidden > currentForbidden) ||
                (bestForbidden == currentForbidden && bestAllowed < currentAllowed) ||
                (bestForbidden == currentForbidden && bestAllowed == currentAllowed &&
                    chosenRow == current && chosenRotation == block.rotationY))
            {
                chosenRow = current;
                chosenShape = block.shape;
                chosenRotation = block.rotationY;
            }
        }

        private static int CountAllowedExits(LotUnit lot, Set style, BlockData block, GameObject prefab,
            int row, List<BoundaryEdge> boundary, ConstructionPlan plan)
        {
            int allowed = 0;
            foreach (BoundaryEdge edge in boundary)
                if (SameCell(edge.block, block) && HasDoorFacingSide(lot, style, block, prefab, row, edge.side, plan) &&
                    IsAllowedSide(lot, block, edge.side, out _)) allowed++;
            return allowed;
        }

        private static int CountForbiddenExits(LotUnit lot, Set style, BlockData block, GameObject prefab,
            int row, List<BoundaryEdge> boundary, ConstructionPlan plan, out int exitCount)
        {
            int forbidden = 0;
            exitCount = 0;
            foreach (BoundaryEdge edge in boundary)
            {
                if (!SameCell(edge.block, block) ||
                    !HasDoorFacingSide(lot, style, block, prefab, row, edge.side, plan)) continue;
                exitCount++;
                if (!IsAllowedSide(lot, block, edge.side, out string surface))
                {
                    if (surface == "park" || surface.StartsWith("Tree(", StringComparison.Ordinal)) forbidden += 16;
                    else if (surface.StartsWith("lot edge", StringComparison.Ordinal)) forbidden += 4;
                    else forbidden++;
                }
            }
            return forbidden;
        }

        private static string CandidateOrientationSummary(LotUnit lot, Set style, BlockData block,
            List<BoundaryEdge> boundary, ConstructionPlan plan)
        {
            StringBuilder result = new StringBuilder();
            for (int row = 0; row <= 5; row++)
            {
                GameObject prefab = style.GetSubSetOrNull(row, block.shape);
                if (prefab == null) continue;
                for (byte rotation = 0; rotation < 4; rotation++)
                {
                    BlockData candidate = block;
                    candidate.rotationY = rotation;
                    int mask = ResolveSectionDoorInfo(lot, style, candidate, row, prefab, null).sideMask;
                    if (mask == 0) continue;
                    if (result.Length > 0) result.Append(';');
                    int cost = CountForbiddenExits(lot, style, candidate, prefab, row, boundary, plan, out _);
                    result.Append(row.ToString("D2")).Append('/').Append(DataConverter.ByteToRotation(rotation).ToString("0"))
                        .Append(':').Append(prefab.name).Append(':').Append(DoorMaskLabel(mask)).Append('@').Append(cost);
                }
            }
            return result.ToString();
        }

        private static string DoorMaskLabel(int mask)
        {
            StringBuilder label = new StringBuilder();
            for (int side = 0; side < 4; side++)
                if ((mask & (1 << side)) != 0)
                {
                    if (label.Length > 0) label.Append(',');
                    label.Append(SideName(side));
                }
            return label.Length == 0 ? "none" : label.ToString();
        }

        private static int EntranceRow(LotUnit lot, BlockData block, Set style)
        {
            if (lot.isHouse)
            {
                int row = HouseEntranceSection(block.shape, block.rotationY, lot.GetTileAt(block.x, block.z).position);
                return style.GetSubSetOrNull(row, block.shape) != null ? row : -1;
            }
            if (lot.rci == RCI.S)
                return style.GetSubSetOrNull(Set.ServiceEntranceSubSet, block.shape) != null ? Set.ServiceEntranceSubSet : -1;
            foreach (int row in new[] { 0, 1 })
                if (style.GetSubSetOrNull(row, block.shape) != null && HasTaggedDoor(style.GetSubSetOrNull(row, block.shape))) return row;
            foreach (int row in new[] { 0, 1 }) if (style.GetSubSetOrNull(row, block.shape) != null) return row;
            return -1;
        }

        private static bool CanPlaceEntrance(LotUnit lot, Set style, BlockData block, int side, HashSet<int> occupied)
        {
            if (!IsAllowedSide(lot, block, side, out _)) return false;
            int row = EntranceRow(lot, block, style);
            if (row < 0) return false;
            GameObject prefab = style.GetSubSetOrNull(row, block.shape);
            plans.TryGetValue(lot, out ConstructionPlan plan);
            foreach (BoundaryEdge edge in Boundary(new List<BlockData> { block }, occupied))
                if (HasDoorFacingSide(lot, style, block, prefab, row, edge.side, plan) &&
                    !IsAllowedSide(lot, block, edge.side, out _)) return false;
            return HasDoorFacingSide(lot, style, block, prefab, row, side, plan);
        }

        private static bool HasTaggedDoor(GameObject prefab)
        {
            SGBlockExtras extras = prefab != null ? prefab.GetComponent<SGBlockExtras>() : null;
            return extras?.doors != null && extras.doors.Length > 0;
        }

        private static bool TryGetNamedEntranceSide(LotUnit lot, BlockData block, GameObject prefab,
            int side, out bool foundFeature)
        {
            foundFeature = false;
            if (prefab == null) return false;
            Quaternion rotation = lot.data.lotRotation *
                Quaternion.Euler(0f, DataConverter.ByteToRotation(block.rotationY), 0f);
            foreach (Transform child in prefab.GetComponentsInChildren<Transform>(true))
            {
                if (!IsEntranceFeatureName(child.name)) continue;
                if (NamedFeatureFacesSide(lot, prefab, child, side, rotation)) return true;
                foundFeature = true;
            }
            foreach (MeshFilter filter in prefab.GetComponentsInChildren<MeshFilter>(true))
            {
                if (filter.sharedMesh == null || !IsEntranceFeatureName(filter.sharedMesh.name) ||
                    IsEntranceFeatureName(filter.name)) continue;
                if (NamedFeatureFacesSide(lot, prefab, filter.transform, side, rotation)) return true;
                foundFeature = true;
            }
            return false;
        }

        private static bool NamedFeatureFacesSide(LotUnit lot, GameObject prefab,
            Transform feature, int side, Quaternion rotation)
        {
            Vector3 localPosition = prefab.transform.InverseTransformPoint(feature.position);
            Vector3 localDirection;
            if (Mathf.Abs(localPosition.x) > Mathf.Abs(localPosition.z) + .2f)
                localDirection = localPosition.x < 0f ? Vector3.left : Vector3.right;
            else if (Mathf.Abs(localPosition.z) > Mathf.Abs(localPosition.x) + .2f)
                localDirection = localPosition.z < 0f ? Vector3.back : Vector3.forward;
            else
                localDirection = prefab.transform.InverseTransformDirection(feature.forward);
            return localDirection.sqrMagnitude >= .01f &&
                WorldToLotSide(lot, rotation * localDirection) == side;
        }

        private static bool IsEntranceFeatureName(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            string value = name.ToLowerInvariant();
            return value.Contains("door") || value.Contains("entrance") || value.Contains("stair") ||
                value.Contains("step") || value.Contains("treppe") || value.Contains("escalier") ||
                value.Contains("scala") || value.Contains("escada") || value.Contains("trap");
        }

        private static bool TaggedDoorFacesSide(LotUnit lot, BlockData block, GameObject prefab, int side)
        {
            SGBlockExtras extras = prefab != null ? prefab.GetComponent<SGBlockExtras>() : null;
            if (extras?.doors == null || extras.hinges == null) return false;
            Vector3 outward = SideOutward(lot.data, side);
            Quaternion rotation = lot.data.lotRotation * Quaternion.Euler(0f, DataConverter.ByteToRotation(block.rotationY), 0f);
            int target = DirectionSide(Quaternion.Inverse(rotation) * outward);
            int count = Math.Min(extras.doors.Length, extras.hinges.Length);
            for (int i = 0; i < count; i++)
            {
                if (extras.doors[i] == null) continue;
                Vector3 center = extras.hinges[i] + extras.doors[i].bounds.center;
                Vector3 local = prefab.transform.InverseTransformPoint(extras.transform.TransformPoint(center));
                if (DirectionSide(local) == target) return true;
            }
            return false;
        }

        private static List<List<BlockData>> GroundComponents(LotUnit lot)
        {
            Dictionary<int, BlockData> cells = new Dictionary<int, BlockData>();
            foreach (BlockData block in lot.data.blockData)
            {
                if (block.floorBLOCK != 0) continue;
                LotTile tile = lot.GetTileAt(block.x, block.z);
                if (tile.exists && tile.type == 0) cells[Key(block.x, block.z)] = block;
            }
            List<List<BlockData>> result = new List<List<BlockData>>();
            HashSet<int> visited = new HashSet<int>();
            foreach (KeyValuePair<int, BlockData> pair in cells)
            {
                if (!visited.Add(pair.Key)) continue;
                List<BlockData> component = new List<BlockData>();
                Queue<BlockData> queue = new Queue<BlockData>();
                queue.Enqueue(pair.Value);
                while (queue.Count > 0)
                {
                    BlockData block = queue.Dequeue();
                    component.Add(block);
                    Add(block.x - 1, block.z); Add(block.x + 1, block.z);
                    Add(block.x, block.z - 1); Add(block.x, block.z + 1);
                }
                result.Add(component);
                void Add(int x, int z)
                {
                    int key = Key(x, z);
                    if (cells.TryGetValue(key, out BlockData next) && visited.Add(key)) queue.Enqueue(next);
                }
            }
            return result;
        }

        private static List<BoundaryEdge> Boundary(List<BlockData> component, HashSet<int> allOccupied)
        {
            List<BoundaryEdge> result = new List<BoundaryEdge>();
            int[] dx = { 0, 0, -1, 1 };
            int[] dz = { -1, 1, 0, 0 };
            foreach (BlockData block in component)
                for (int side = 0; side < 4; side++)
                    if (!allOccupied.Contains(Key(block.x + dx[side], block.z + dz[side])))
                        result.Add(new BoundaryEdge { block = block, side = side });
            return result;
        }

        private static List<BoundaryEdge> OrderFromRoad(LotUnit lot, List<BlockData> component, List<BoundaryEdge> boundary)
        {
            Dictionary<int, int> distance = new Dictionary<int, int>();
            Dictionary<int, BlockData> cells = new Dictionary<int, BlockData>();
            foreach (BlockData block in component) cells[Key(block.x, block.z)] = block;
            Queue<BlockData> queue = new Queue<BlockData>();
            foreach (BoundaryEdge edge in boundary)
                if (IsRoadEdge(lot, edge.block, edge.side))
                {
                    int key = Key(edge.block.x, edge.block.z);
                    if (distance.ContainsKey(key)) continue;
                    distance[key] = 0;
                    queue.Enqueue(edge.block);
                }
            if (queue.Count == 0)
                foreach (BoundaryEdge edge in boundary)
                    if (IsAllowedSide(lot, edge.block, edge.side, out _))
                    {
                        int key = Key(edge.block.x, edge.block.z);
                        if (distance.ContainsKey(key)) continue;
                        distance[key] = 0;
                        queue.Enqueue(edge.block);
                    }
            while (queue.Count > 0)
            {
                BlockData block = queue.Dequeue();
                int nextDistance = distance[Key(block.x, block.z)] + 1;
                foreach (int key in new[] { Key(block.x - 1, block.z), Key(block.x + 1, block.z), Key(block.x, block.z - 1), Key(block.x, block.z + 1) })
                    if (cells.TryGetValue(key, out BlockData next) && !distance.ContainsKey(key))
                    {
                        distance[key] = nextDistance;
                        queue.Enqueue(next);
                    }
            }
            List<BoundaryEdge> ordered = new List<BoundaryEdge>(boundary);
            ordered.Sort((a, b) =>
            {
                int da = distance.TryGetValue(Key(a.block.x, a.block.z), out int va) ? va : int.MaxValue;
                int db = distance.TryGetValue(Key(b.block.x, b.block.z), out int vb) ? vb : int.MaxValue;
                int compare = da.CompareTo(db);
                if (compare != 0) return compare;
                compare = a.block.z.CompareTo(b.block.z);
                return compare != 0 ? compare : a.block.x.CompareTo(b.block.x);
            });
            return ordered;
        }

        private static bool IsRoadEdge(LotUnit lot, BlockData block, int side)
        {
            LotTile adjacent = Adjacent(lot, block, side);
            if (adjacent.exists) return false;
            Vector3 outward = SideOutward(lot.data, side);
            return RoadAtLotEdge(lot.GetTileAt(block.x, block.z).position, outward);
        }

        private static bool IsAllowedSide(LotUnit lot, BlockData block, int side, out string surface)
        {
            LotTile adjacent = Adjacent(lot, block, side);
            LotTile tile = lot.GetTileAt(block.x, block.z);
            Vector3 outward = SideOutward(lot.data, side);
            float cellSize = LotManager._ != null ? LotManager._.cellSize : 6f;
            Vector3 frontage = adjacent.exists ? adjacent.position : tile.position + outward.normalized * cellSize;
            bool park = Parks._ != null && Parks._.InBorder(frontage);
            bool allowed;
            if (park) { allowed = false; surface = "park"; }
            else if (adjacent.exists)
            {
                TileType type = (TileType)adjacent.type;
                allowed = type == TileType.ParkingSlot || type == TileType.ParkingAccess || type == TileType.WalkingAccess;
                surface = type + "(" + adjacent.type + ")";
            }
            else
            {
                allowed = RoadAtLotEdge(tile.position, outward);
                surface = "lot edge, road=" + allowed;
            }
            return allowed;
        }

        private static LotTile Adjacent(LotUnit lot, BlockData block, int side)
        {
            int[] dx = { 0, 0, -1, 1 };
            int[] dz = { -1, 1, 0, 0 };
            return side >= 0 && side < 4 ? lot.GetTileAt(block.x + dx[side], block.z + dz[side]) : default;
        }

        private static bool RoadAtLotEdge(Vector3 center, Vector3 outward)
        {
            float cellSize = LotManager._ != null ? LotManager._.cellSize : 0f;
            return outward.sqrMagnitude > 0.001f && LotGrid.RoadAhead(center + outward * .5f, outward.normalized, out float gap) && gap <= cellSize;
        }

        private static Vector3 SideOutward(LotData data, int side)
        {
            switch (side)
            {
                case 0: return -data.moveZ;
                case 1: return data.moveZ;
                case 2: return -Vector3.ProjectOnPlane(data.moveX, Vector3.up);
                default: return Vector3.ProjectOnPlane(data.moveX, Vector3.up);
            }
        }

        private static int DirectionSide(Vector3 direction)
        {
            Vector3[] sides = { Vector3.right, Vector3.forward, Vector3.left, Vector3.back };
            int best = 0;
            float dot = Vector3.Dot(direction, sides[0]);
            for (int i = 1; i < sides.Length; i++)
            {
                float candidate = Vector3.Dot(direction, sides[i]);
                if (candidate <= dot) continue;
                dot = candidate;
                best = i;
            }
            return best;
        }

        private static int WorldToLotSide(LotUnit lot, Vector3 worldDirection)
        {
            worldDirection = Vector3.ProjectOnPlane(worldDirection, Vector3.up).normalized;
            int best = 0;
            float bestDot = float.NegativeInfinity;
            for (int side = 0; side < 4; side++)
            {
                Vector3 outward = Vector3.ProjectOnPlane(SideOutward(lot.data, side), Vector3.up).normalized;
                float dot = Vector3.Dot(worldDirection, outward);
                if (dot <= bestDot) continue;
                bestDot = dot;
                best = side;
            }
            return best;
        }

        private static Vector3 FaceVector(int face)
        {
            switch (face)
            {
                case 0: return Vector3.right;
                case 1: return Vector3.forward;
                case 2: return Vector3.left;
                default: return Vector3.back;
            }
        }

        private static string LocalFaceName(int face)
        {
            return face == 0 ? "+X" : face == 1 ? "+Z" : face == 2 ? "-X" : "-Z";
        }

        private static int Key(int x, int z) => ((x + 128) << 8) | (z + 128);
        private static bool SameCell(BlockData a, BlockData b) => a.x == b.x && a.z == b.z;
        private static string SideName(int side) => side == 0 ? "z-" : side == 1 ? "z+" : side == 2 ? "x-" : "x+";
    }
}
