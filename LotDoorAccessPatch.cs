using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using HarmonyLib;
using UnityEngine;

namespace KeepStyle
{
    [HarmonyPatch(typeof(VPIGBuildingRecordBuilder), "Build")]
    internal static class LotDoorAccessPatch
    {
        [ThreadStatic] private static LotUnit recordBuildLot;
        [ThreadStatic] private static Dictionary<int, DoorCandidate> activeEntrances;
        [ThreadStatic] private static HashSet<int> activeGroundCells;
        private static DoorTemplate fallbackDoorTemplate;
        private static readonly ConditionalWeakTable<VPIGCatalog, CatalogDoor> catalogDoors = new ConditionalWeakTable<VPIGCatalog, CatalogDoor>();

        private sealed class CatalogDoor
        {
            public int geometry;
            public DoorTemplate template;
        }

        private sealed class BuildState
        {
            public LotUnit previousLot;
            public Dictionary<int, DoorCandidate> previousEntrances;
            public HashSet<int> previousGroundCells;
        }

        private sealed class DoorCandidate
        {
            public BlockData block;
            public int side;
            public bool street;
            public int boundaryEdge;
            public int doorRow = -1;
            public DoorTemplate generatedDoor;
        }

        private sealed class DoorTemplate
        {
            public Mesh mesh;
            public Material material;
        }

        private sealed class BoundaryEdge
        {
            public BlockData block;
            public int side;
            public int ax;
            public int az;
            public int bx;
            public int bz;
        }

        [HarmonyPriority(Priority.Last)]
        private static void Prefix(LotUnit lu, out BuildState __state)
        {
            __state = new BuildState
            {
                previousLot = recordBuildLot,
                previousEntrances = activeEntrances,
                previousGroundCells = activeGroundCells
            };
            try
            {
                if (KeepStyleMod.Instance?.settings?.fixEntrances != true || lu?.data == null ||
                    lu.data.state == LotState.Provisional) return;

                BuildingSets family = Assets._.GetBuildingSets(lu);
                if (family?.lod0Sets == null || lu.data.set == null || lu.data.set.Length == 0) return;
                int styleIndex = lu.data.set[0];
                if (styleIndex < 0 || styleIndex >= family.lod0Sets.Length) return;
                Set style = family.lod0Sets[styleIndex];

                Dictionary<int, DoorCandidate> entrances = new Dictionary<int, DoorCandidate>();
                HashSet<int> groundCells = new HashSet<int>();
                List<List<BlockData>> components = GetGroundComponents(lu);
                DoorTemplate fallbackDoor = fallbackDoorTemplate;
                recordBuildLot = null;
                activeEntrances = null;
                activeGroundCells = null;
                foreach (List<BlockData> component in components)
                {
                    foreach (BlockData block in component) groundCells.Add(Key(block.x, block.z));
                    List<BoundaryEdge> boundary = GetBoundary(component);
                    foreach (DoorCandidate entrance in SelectEntrances(lu, style, GetCandidates(lu, boundary), boundary, fallbackDoor))
                        entrances[Key(entrance.block.x, entrance.block.z)] = entrance;
                }

                recordBuildLot = lu;
                activeEntrances = entrances;
                activeGroundCells = groundCells;
                WriteDoorLog("select style=" + style.name + " components=" + components.Count +
                    " groundCells=" + groundCells.Count + " selectedEntrances=" + entrances.Count);
            }
            catch (Exception)
            {
                recordBuildLot = __state.previousLot;
                activeEntrances = __state.previousEntrances;
                activeGroundCells = __state.previousGroundCells;
            }
        }

        [HarmonyFinalizer]
        private static Exception Finalizer(Exception __exception, BuildState __state)
        {
            recordBuildLot = __state.previousLot;
            activeEntrances = __state.previousEntrances;
            activeGroundCells = __state.previousGroundCells;
            return __exception;
        }

        [HarmonyPatch(typeof(LotBuilding), "GetSubSet")]
        private static class GroundSectionPatch
        {
            [HarmonyPriority(Priority.Last)]
            private static void Postfix(LotUnit lu, int floorBLOCK, BlockData bd, ref byte __result)
            {
                if (recordBuildLot != lu || floorBLOCK != 0 || lu?.data?.blockData == null) return;

                try
                {
                    BuildingSets family = Assets._.GetBuildingSets(lu);
                    if (family?.lod0Sets == null || lu.data.set == null || lu.data.set.Length == 0) return;
                    int styleIndex = lu.data.set[0];
                    if (styleIndex < 0 || styleIndex >= family.lod0Sets.Length) return;
                    Set style = family.lod0Sets[styleIndex];

                    int cell = Key(bd.x, bd.z);
                    if (activeGroundCells == null || !activeGroundCells.Contains(cell)) return;
                    if (activeEntrances != null && activeEntrances.TryGetValue(cell, out DoorCandidate entrance) &&
                        entrance.generatedDoor == null && entrance.doorRow >= 0)
                    {
                        __result = (byte)entrance.doorRow;
                        return;
                    }
                    int adaptedRow = KeepStyleDoorWindows.Row(style, __result);
                    if (adaptedRow > 0)
                        __result = (byte)adaptedRow;
                    else if (activeEntrances == null || !activeEntrances.ContainsKey(cell))
                    {
                        int row = FindDoorlessRow(style, bd, __result);
                        if (row >= 0) __result = (byte)row;
                    }
                }
                catch (Exception)
                {
                }
            }
        }

        [HarmonyPriority(Priority.Last)]
        private static void Postfix(LotUnit lu, VPIGCatalog catalog, Func<Material, int> materialGroup,
            VPIGLotRecord __result)
        {
            if (recordBuildLot != lu || activeEntrances == null || catalog == null || __result?.blocks == null) return;
            BuildingSets family = Assets._.GetBuildingSets(lu);
            if (family?.lod0Sets == null || lu.data.set == null || lu.data.set.Length == 0) return;
            int styleIndex = lu.data.set[0];
            if (styleIndex < 0 || styleIndex >= family.lod0Sets.Length) return;
            Set style = family.lod0Sets[styleIndex];
            int blockCountBeforeDoorWork = __result.blocks.Count;
            if (activeEntrances.Count > 0)
                KeepStyleDoorWindows.Dress(catalog, __result);
            int generatedDoors = 0;
            foreach (DoorCandidate candidate in activeEntrances.Values)
            {
                DoorTemplate template = candidate.generatedDoor;
                if (template?.mesh == null || template.material == null) continue;
                if (!catalogDoors.TryGetValue(catalog, out CatalogDoor catalogDoor) || catalogDoor.template != template) continue;
                int geometryId = catalogDoor.geometry;
                int vertexCount = (int)catalog.Geometry(geometryId).vertexCount;
                BlockData block = candidate.block;
                Vector3 outward = SideOutward(lu.data, candidate.side);
                LotTile tile = lu.GetTileAt(block.x, block.z);
                float front = FindWallFront(lu, style, block, candidate.side, candidate.doorRow);
                Matrix4x4 placement = Matrix4x4.TRS(tile.position + outward * (front + 0.025f),
                    Quaternion.LookRotation(outward, Vector3.up), Vector3.one);
                int material = materialGroup(template.material);
                __result.blocks.Add(new VPIGBlockRecord
                {
                    lod0GeometryId = geometryId,
                    lod1GeometryId = geometryId,
                    lod0MaterialGroup = material,
                    lod1MaterialGroup = material,
                    lod0VertexCount = vertexCount,
                    lod1VertexCount = vertexCount,
                    objectToWorld = placement
                });
                generatedDoors++;
            }
            WriteDoorLog("record style=" + style.name + " blocks=" + blockCountBeforeDoorWork + "->" +
                __result.blocks.Count + " generatedDoors=" + generatedDoors + " adaptedStyle=" +
                KeepStyleDoorWindows.Has(style));
        }

        internal static void PrepareDoorGeometry(VPIGCatalog catalog, Assets assets)
        {
            if (catalog == null || assets?.allBuildingSets == null) return;
            if (fallbackDoorTemplate == null)
            {
                foreach (BuildingSets family in assets.allBuildingSets)
                {
                    if (family?.lod0Sets == null || (int)family.service != 0 || (int)family.estate != 2 ||
                        (int)family.height != 2 || family.lod0Sets.Length < 2) continue;
                    Set style = family.lod0Sets[1];
                    if (style != null && string.IsNullOrEmpty(style.contentID))
                        fallbackDoorTemplate = CreateDoorTemplate(style.material);
                    if (fallbackDoorTemplate != null) break;
                }
                if (fallbackDoorTemplate == null)
                    fallbackDoorTemplate = FindFallbackDoorTemplate(null, null);
            }
            if (fallbackDoorTemplate == null) return;
            int geometry = catalog.GetOrAddGeometry(fallbackDoorTemplate.mesh, "Keep Style generated entrance door");
            catalogDoors.Remove(catalog);
            catalogDoors.Add(catalog, new CatalogDoor { geometry = geometry, template = fallbackDoorTemplate });
        }

        internal static void WriteDoorLog(string message)
        {
            try
            {
                string folder = KeepStyleMod.Instance?.DoorLogFolder;
                if (string.IsNullOrEmpty(folder)) return;
                Directory.CreateDirectory(folder);
                File.AppendAllText(Path.Combine(folder, "KeepStyle.log"),
                    DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss.fff") + " " + message + Environment.NewLine);
            }
            catch (Exception)
            {
            }
        }

        private static List<List<BlockData>> GetGroundComponents(LotUnit lot)
        {
            Dictionary<int, BlockData> blocks = new Dictionary<int, BlockData>();
            foreach (BlockData block in lot.data.blockData)
            {
                if (block.floorBLOCK != 0) continue;
                LotTile tile = lot.GetTileAt(block.x, block.z);
                if (tile.exists && tile.type == 0) blocks[Key(block.x, block.z)] = block;
            }

            List<List<BlockData>> result = new List<List<BlockData>>();
            HashSet<int> visited = new HashSet<int>();
            foreach (KeyValuePair<int, BlockData> pair in blocks)
            {
                if (!visited.Add(pair.Key)) continue;
                List<BlockData> component = new List<BlockData>();
                Queue<BlockData> pending = new Queue<BlockData>();
                pending.Enqueue(pair.Value);
                while (pending.Count > 0)
                {
                    BlockData block = pending.Dequeue();
                    component.Add(block);
                    Add(block.x - 1, block.z);
                    Add(block.x + 1, block.z);
                    Add(block.x, block.z - 1);
                    Add(block.x, block.z + 1);
                }
                result.Add(component);

                void Add(int x, int z)
                {
                    int key = Key(x, z);
                    if (blocks.TryGetValue(key, out BlockData next) && visited.Add(key)) pending.Enqueue(next);
                }
            }
            return result;
        }

        private static int Key(int x, int z) => ((x + 128) << 8) | (z + 128);

        private static bool ContainsBlock(List<BlockData> component, BlockData block) => component.Exists(candidate => SameCell(candidate, block));

        private static bool SameCell(BlockData left, BlockData right) => left.x == right.x && left.z == right.z;

        private static List<BoundaryEdge> GetBoundary(List<BlockData> component)
        {
            HashSet<int> occupied = new HashSet<int>();
            foreach (BlockData block in component) occupied.Add(Key(block.x, block.z));
            List<BoundaryEdge> result = new List<BoundaryEdge>();
            int[] dxs = { 0, 0, -1, 1 };
            int[] dzs = { -1, 1, 0, 0 };
            foreach (BlockData block in component)
            {
                for (int side = 0; side < 4; side++)
                {
                    if (occupied.Contains(Key(block.x + dxs[side], block.z + dzs[side]))) continue;
                    BoundaryEdge edge = new BoundaryEdge { block = block, side = side };
                    if (side == 0) { edge.ax = block.x; edge.az = block.z; edge.bx = block.x + 1; edge.bz = block.z; }
                    else if (side == 1) { edge.ax = block.x; edge.az = block.z + 1; edge.bx = block.x + 1; edge.bz = block.z + 1; }
                    else if (side == 2) { edge.ax = block.x; edge.az = block.z; edge.bx = block.x; edge.bz = block.z + 1; }
                    else { edge.ax = block.x + 1; edge.az = block.z; edge.bx = block.x + 1; edge.bz = block.z + 1; }
                    result.Add(edge);
                }
            }
            return result;
        }

        private static List<DoorCandidate> GetCandidates(LotUnit lot, List<BoundaryEdge> boundary)
        {
            List<DoorCandidate> result = new List<DoorCandidate>();
            int[] dxs = { 0, 0, -1, 1 };
            int[] dzs = { -1, 1, 0, 0 };
            for (int i = 0; i < boundary.Count; i++)
            {
                BoundaryEdge edge = boundary[i];
                LotTile tile = lot.GetTileAt(edge.block.x, edge.block.z);
                LotTile adjacent = lot.GetTileAt(edge.block.x + dxs[edge.side], edge.block.z + dzs[edge.side]);
                if (adjacent.exists)
                {
                    if (adjacent.type != 0)
                        result.Add(new DoorCandidate { block = edge.block, side = edge.side, boundaryEdge = i });
                    continue;
                }

                Vector3 outward = lot.data.moveX * dxs[edge.side] + lot.data.moveZ * dzs[edge.side];
                if (outward.sqrMagnitude < 0.001f) continue;
                float gap;
                if (LotGrid.RoadAhead(tile.position + outward * 0.5f, outward.normalized, out gap))
                    result.Add(new DoorCandidate { block = edge.block, side = edge.side, street = true, boundaryEdge = i });
            }
            return result;
        }

        private static List<DoorCandidate> SelectEntrances(LotUnit lot, Set style,
            List<DoorCandidate> candidates, List<BoundaryEdge> boundary, DoorTemplate fallbackDoor)
        {
            List<DoorCandidate> selected = new List<DoorCandidate>();
            if (candidates.Count == 0 || boundary.Count == 0) return selected;

            bool styleHasTaggedDoors = HasTaggedDoors(style);
            foreach (DoorCandidate candidate in candidates)
            {
                byte currentRow = LotManager.building.GetSubSet(lot, 0, candidate.block);
                candidate.doorRow = FindDoorRow(lot, style, candidate.block, candidate.side, currentRow);
                if (candidate.doorRow < 0)
                {
                    if (fallbackDoor != null)
                    {
                        candidate.generatedDoor = fallbackDoor;
                        int doorlessRow = FindDoorlessRow(style, candidate.block, currentRow);
                        candidate.doorRow = doorlessRow >= 0 ? doorlessRow : currentRow;
                    }
                    else if (styleHasTaggedDoors)
                    {
                        candidate.doorRow = FindAnyDoorRow(style, candidate.block, currentRow);
                    }
                    else candidate.doorRow = currentRow;
                }
            }
            candidates.RemoveAll(candidate => candidate.doorRow < 0 && candidate.generatedDoor == null);
            if (candidates.Count == 0) return selected;

            int target = Math.Max(1, (boundary.Count + 3) / 4);
            int[,] distances = BoundaryDistances(boundary);

            while (selected.Count < target)
            {
                DoorCandidate best = null;
                int bestDistance = -1;
                foreach (DoorCandidate candidate in candidates)
                {
                    if (selected.Exists(existing => SameCell(existing.block, candidate.block))) continue;
                    int nearest = int.MaxValue;
                    foreach (DoorCandidate existing in selected)
                        nearest = Math.Min(nearest, distances[existing.boundaryEdge, candidate.boundaryEdge]);

                    if (selected.Count > 0 && nearest < 4) continue;
                    if (nearest > bestDistance || (nearest == bestDistance && candidate.street && best != null && !best.street))
                    {
                        best = candidate;
                        bestDistance = nearest;
                    }
                }
                if (best == null) break;
                selected.Add(best);
            }
            return selected;
        }

        private static DoorTemplate FindFallbackDoorTemplate(Set preferred, BuildingSets family)
        {
            DoorTemplate result = CreateDoorTemplate(preferred?.material);
            if (result != null) return result;
            if (family?.lod0Sets != null)
                foreach (Set set in family.lod0Sets)
                {
                    result = CreateDoorTemplate(set?.material);
                    if (result != null) return result;
                }
            BuildingSets[] all = Assets._?.allBuildingSets;
            if (all != null)
                foreach (BuildingSets buildingFamily in all)
                {
                    if (buildingFamily?.lod0Sets == null) continue;
                    foreach (Set set in buildingFamily.lod0Sets)
                    {
                        result = CreateDoorTemplate(set?.material);
                        if (result != null) return result;
                    }
                }
            return null;
        }

        private static DoorTemplate CreateDoorTemplate(Material material)
        {
            if (material == null) return null;
            return new DoorTemplate { mesh = BuildDoorMesh(), material = material };
        }

        private static Mesh BuildDoorMesh()
        {
            const float frameDepth = 0.12f;
            Rect frame = new Rect(0.62f, 0.008f, 0.02f, 0.006f);
            Rect glassLeft = new Rect(0.815f, 0.03f, 0.08f, 0.2f);
            Rect glassRight = new Rect(0.9f, 0.03f, 0.08f, 0.2f);
            List<Vector3> vertices = new List<Vector3>();
            List<Vector3> normals = new List<Vector3>();
            List<Vector2> uv = new List<Vector2>();
            List<int> triangles = new List<int>();
            AddBox(vertices, normals, uv, triangles, -1.05f, -0.92f, 0f, 2.6f, -frameDepth, frame, frame);
            AddBox(vertices, normals, uv, triangles, 0.92f, 1.05f, 0f, 2.6f, -frameDepth, frame, frame);
            AddBox(vertices, normals, uv, triangles, -0.92f, 0.92f, 2.46f, 2.6f, -frameDepth, frame, frame);
            AddBox(vertices, normals, uv, triangles, -0.92f, 0.92f, 0f, 0.24f, -frameDepth, frame, frame);
            AddBox(vertices, normals, uv, triangles, -0.05f, 0.05f, 0.24f, 2.46f, -frameDepth, frame, frame);
            AddBox(vertices, normals, uv, triangles, -0.83f, -0.05f, 0.25f, 2.45f, 0.015f, glassLeft, glassLeft);
            AddBox(vertices, normals, uv, triangles, 0.05f, 0.83f, 0.25f, 2.45f, 0.015f, glassRight, glassRight);
            Mesh mesh = new Mesh { name = "Keep Style generated entrance" };
            mesh.SetVertices(vertices);
            mesh.SetNormals(normals);
            mesh.SetUVs(0, uv);
            mesh.SetTriangles(triangles, 0);
            mesh.RecalculateBounds();
            return mesh;
        }

        private static void AddBox(List<Vector3> vertices, List<Vector3> normals, List<Vector2> uv,
            List<int> triangles, float x0, float x1, float y0, float y1, float z0, Rect front, Rect sides)
        {
            AddQuad(vertices, normals, uv, triangles, new Vector3(x0, y0, 0f), new Vector3(x1, y0, 0f),
                new Vector3(x1, y1, 0f), new Vector3(x0, y1, 0f), Vector3.forward, front);
            AddQuad(vertices, normals, uv, triangles, new Vector3(x1, y0, z0), new Vector3(x0, y0, z0),
                new Vector3(x0, y1, z0), new Vector3(x1, y1, z0), Vector3.back, sides);
            AddQuad(vertices, normals, uv, triangles, new Vector3(x0, y0, z0), new Vector3(x0, y0, 0f),
                new Vector3(x0, y1, 0f), new Vector3(x0, y1, z0), Vector3.left, sides);
            AddQuad(vertices, normals, uv, triangles, new Vector3(x1, y0, 0f), new Vector3(x1, y0, z0),
                new Vector3(x1, y1, z0), new Vector3(x1, y1, 0f), Vector3.right, sides);
            AddQuad(vertices, normals, uv, triangles, new Vector3(x0, y1, 0f), new Vector3(x1, y1, 0f),
                new Vector3(x1, y1, z0), new Vector3(x0, y1, z0), Vector3.up, sides);
            AddQuad(vertices, normals, uv, triangles, new Vector3(x0, y0, z0), new Vector3(x1, y0, z0),
                new Vector3(x1, y0, 0f), new Vector3(x0, y0, 0f), Vector3.down, sides);
        }

        private static void AddQuad(List<Vector3> vertices, List<Vector3> normals, List<Vector2> uv,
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

        private static float FindWallFront(LotUnit lot, Set style, BlockData block, int side, int row)
        {
            GameObject prefab = style.GetSubSetOrNull(row, block.shape);
            if (prefab == null) return 2.9f;
            Vector3 outward = SideOutward(lot.data, side);
            Quaternion rotation = lot.data.lotRotation * Quaternion.Euler(0f, DataConverter.ByteToRotation(block.rotationY), 0f);
            Vector3 localOutward = Quaternion.Inverse(rotation) * outward;
            float furthest = -float.MaxValue;
            foreach (MeshFilter filter in prefab.GetComponentsInChildren<MeshFilter>(true))
            {
                Mesh mesh = filter.sharedMesh;
                if (mesh == null) continue;
                Matrix4x4 local = prefab.transform.worldToLocalMatrix * filter.transform.localToWorldMatrix;
                Vector3[] vertices = mesh.vertices;
                foreach (Vector3 vertex in vertices)
                {
                    Vector3 position = local.MultiplyPoint3x4(vertex);
                    if (position.y <= 3.05f) furthest = Mathf.Max(furthest, Vector3.Dot(position, localOutward));
                }
            }
            return furthest > 0f ? Mathf.Min(furthest, 3.5f) : 2.9f;
        }

        private static bool HasTaggedDoors(Set style)
        {
            for (int row = 0; row < Set.SubSetCount; row++)
                for (int shape = 0; shape < 4; shape++)
                {
                    GameObject prefab = style.GetSubSetOrNull(row, shape);
                    SGBlockExtras extras = prefab == null ? null : prefab.GetComponent<SGBlockExtras>();
                    if (extras?.doors != null && extras.doors.Length > 0) return true;
                }
            return false;
        }

        private static int FindDoorRow(LotUnit lot, Set style, BlockData block, int side, int preferred)
        {
            if (RowHasDoorFacing(lot, style, block, side, preferred)) return preferred;
            for (int row = 0; row < Set.SubSetCount; row++)
                if (row != preferred && RowHasDoorFacing(lot, style, block, side, row)) return row;
            return -1;
        }

        private static int FindAnyDoorRow(Set style, BlockData block, int preferred)
        {
            if (RowHasAnyDoor(style, block, preferred)) return preferred;
            for (int row = 0; row < Set.SubSetCount; row++)
                if (row != preferred && RowHasAnyDoor(style, block, row)) return row;
            return -1;
        }

        private static bool RowHasAnyDoor(Set style, BlockData block, int row)
        {
            GameObject prefab = style.GetSubSetOrNull(row, block.shape);
            SGBlockExtras extras = prefab == null ? null : prefab.GetComponent<SGBlockExtras>();
            return extras?.doors != null && extras.doors.Length > 0;
        }

        private static bool RowHasDoorFacing(LotUnit lot, Set style, BlockData block, int side, int row)
        {
            GameObject prefab = style.GetSubSetOrNull(row, block.shape);
            SGBlockExtras extras = prefab == null ? null : prefab.GetComponent<SGBlockExtras>();
            if (extras?.doors == null || extras.hinges == null) return false;

            Vector3 outward = SideOutward(lot.data, side);
            Quaternion rotation = lot.data.lotRotation * Quaternion.Euler(0f, DataConverter.ByteToRotation(block.rotationY), 0f);
            int desiredSide = DirectionSide(Quaternion.Inverse(rotation) * outward);
            int count = Math.Min(extras.doors.Length, extras.hinges.Length);
            for (int i = 0; i < count; i++)
                if (extras.doors[i] != null && DirectionSide(extras.hinges[i] + extras.doors[i].bounds.center) == desiredSide)
                    return true;
            return false;
        }

        private static int FindDoorlessRow(Set style, BlockData block, int preferred)
        {
            if (RowIsDoorless(style, block.shape, preferred)) return preferred;
            for (int row = 0; row < Set.SubSetCount; row++)
                if (row != preferred && RowIsDoorless(style, block.shape, row)) return row;
            return -1;
        }

        private static bool RowIsDoorless(Set style, int shape, int row)
        {
            GameObject prefab = style.GetSubSetOrNull(row, shape);
            if (prefab == null) return false;
            SGBlockExtras extras = prefab.GetComponent<SGBlockExtras>();
            return extras == null || extras.doors == null || extras.doors.Length == 0;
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
            if (Mathf.Abs(direction.x) > Mathf.Abs(direction.z)) return direction.x >= 0f ? 0 : 2;
            return direction.z >= 0f ? 1 : 3;
        }

        private static int[,] BoundaryDistances(List<BoundaryEdge> boundary)
        {
            int count = boundary.Count;
            List<int>[] neighbors = new List<int>[count];
            Dictionary<long, List<int>> vertices = new Dictionary<long, List<int>>();
            for (int i = 0; i < count; i++)
            {
                neighbors[i] = new List<int>();
                AddVertex(vertices, boundary[i].ax, boundary[i].az, i);
                AddVertex(vertices, boundary[i].bx, boundary[i].bz, i);
            }
            foreach (List<int> touching in vertices.Values)
                foreach (int left in touching)
                    foreach (int right in touching)
                        if (left != right && !neighbors[left].Contains(right)) neighbors[left].Add(right);

            int[,] distances = new int[count, count];
            for (int start = 0; start < count; start++)
            {
                for (int i = 0; i < count; i++) distances[start, i] = int.MaxValue;
                Queue<int> pending = new Queue<int>();
                distances[start, start] = 0;
                pending.Enqueue(start);
                while (pending.Count > 0)
                {
                    int current = pending.Dequeue();
                    foreach (int next in neighbors[current])
                    {
                        if (distances[start, next] != int.MaxValue) continue;
                        distances[start, next] = distances[start, current] + 1;
                        pending.Enqueue(next);
                    }
                }
            }
            return distances;
        }

        private static void AddVertex(Dictionary<long, List<int>> vertices, int x, int z, int edge)
        {
            long key = ((long)(x + 128) << 32) | (uint)(z + 128);
            if (!vertices.TryGetValue(key, out List<int> touching)) vertices[key] = touching = new List<int>();
            touching.Add(edge);
        }

    }
}

