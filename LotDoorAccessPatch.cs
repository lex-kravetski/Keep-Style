using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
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
        [ThreadStatic] private static Dictionary<int, List<int>> activeAllowedSides;
        [ThreadStatic] private static DoorDecisionLog activeLog;
        [ThreadStatic] private static bool activeUseGeometry;
        private static DoorTemplate fallbackDoorTemplate;
        private static readonly ConditionalWeakTable<VPIGCatalog, CatalogDoor> catalogDoors = new ConditionalWeakTable<VPIGCatalog, CatalogDoor>();
        private static readonly ConditionalWeakTable<LotUnit, PlacedPropLogState> placedPropLogs = new ConditionalWeakTable<LotUnit, PlacedPropLogState>();

        private sealed class PlacedPropLogState
        {
            public int logged;
            public bool trackingLogged;
        }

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
            public Dictionary<int, List<int>> previousAllowedSides;
            public DoorDecisionLog previousLog;
            public bool previousUseGeometry;
        }

        private sealed class ComponentLog
        {
            public int number, cells, currentRowDetectedSections, taggedDoors, selectedNative, selectedFallback, changedRows, replacedDoorRows, keptDoorRecords, removedDoorRecords, generatedDoors;
            public readonly HashSet<int> changedCells = new HashSet<int>();
            public readonly HashSet<int> invalidatedNativeCells = new HashSet<int>();
            public readonly HashSet<int> doorlessFailureCells = new HashSet<int>();
        }

        private sealed class DoorDecisionLog
        {
            public int lot;
            public string style;
            public int totalComponents, omitted;
            public readonly List<ComponentLog> components = new List<ComponentLog>();
            public readonly Dictionary<int, ComponentLog> cells = new Dictionary<int, ComponentLog>();
            public readonly List<string> details = new List<string>();
            public readonly HashSet<int> roadEdgeChecks = new HashSet<int>();
            public readonly Dictionary<int, SideDecision> sideDecisions = new Dictionary<int, SideDecision>();
            public void Detail(string message)
            {
                if (details.Count < 200) details.Add(message);
                else omitted++;
            }
            public ComponentLog Component(BlockData block)
            {
                cells.TryGetValue(Key(block.x, block.z), out ComponentLog component);
                return component;
            }
        }

        private sealed class SideDecision
        {
            public bool allowed;
            public bool street;
            public string surface;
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
                previousGroundCells = activeGroundCells,
                previousAllowedSides = activeAllowedSides,
                previousLog = activeLog,
                previousUseGeometry = activeUseGeometry
            };
            try
            {
                if (KeepStyleMod.Instance?.settings?.fixEntrances != true)
                {
                    WriteDoorLog("entrance phase=building-prefix skipped reason=Fix Entrances disabled");
                    return;
                }
                if (lu?.data == null)
                {
                    WriteDoorLog("entrance phase=building-prefix skipped reason=lot or lot data missing");
                    return;
                }
                if (lu.data.state == LotState.Provisional)
                {
                    WriteDoorLog("entrance phase=building-prefix skipped lot=" + lu.data.lotIndex + " reason=provisional lot");
                    return;
                }

                BuildingSets family = Assets._.GetBuildingSets(lu);
                if (family?.lod0Sets == null || lu.data.set == null || lu.data.set.Length == 0)
                {
                    WriteDoorLog("entrance phase=building-prefix skipped lot=" + lu.data.lotIndex +
                        " reason=building family, style sets, or lot style index missing");
                    return;
                }
                int styleIndex = lu.data.set[0];
                if (styleIndex < 0 || styleIndex >= family.lod0Sets.Length)
                {
                    WriteDoorLog("entrance phase=building-prefix skipped lot=" + lu.data.lotIndex +
                        " reason=style index out of range index=" + styleIndex + " sets=" + family.lod0Sets.Length);
                    return;
                }
                Set style = family.lod0Sets[styleIndex];
                LogSelectedSectionPropMetadata(lu, style);
                PlacedPropLogState propLogState = placedPropLogs.GetValue(lu, _ => new PlacedPropLogState());
                if (!propLogState.trackingLogged)
                {
                    propLogState.trackingLogged = true;
                    WriteDoorLog("lot=" + lu.data.lotIndex + " placed-prop tracking armed owner=" + lu.GetType().FullName);
                }
                int taggedDoorPrefabs = CountTaggedDoorPrefabs(style);
                // Geometry may guide row/entrance selection, but output mesh rewriting stays disabled.
                // The detector now rejects non-door proportions and surfaces off the facade plane.
                bool useGeometry = taggedDoorPrefabs == 0;

                Dictionary<int, DoorCandidate> entrances = new Dictionary<int, DoorCandidate>();
                HashSet<int> groundCells = new HashSet<int>();
                Dictionary<int, List<int>> allowedSides = new Dictionary<int, List<int>>();
                List<List<BlockData>> components = GetGroundComponents(lu);
                DoorDecisionLog log = new DoorDecisionLog { lot = lu.data.lotIndex, style = style.name, totalComponents = components.Count };
                DoorTemplate fallbackDoor = fallbackDoorTemplate;
                if (fallbackDoor == null)
                    log.Detail("fallback template unavailable before selection");
                recordBuildLot = null;
                activeEntrances = null;
                activeGroundCells = null;
                activeAllowedSides = null;
                activeLog = null;
                activeUseGeometry = useGeometry;
                log.Detail("styleTaggedDoorPrefabs=" + taggedDoorPrefabs + " doorDetection=" + (useGeometry ? "geometry" : "SGBlockExtras markers only"));
                foreach (List<BlockData> component in components)
                {
                    ComponentLog componentLog = new ComponentLog { number = log.components.Count + 1, cells = component.Count };
                    log.components.Add(componentLog);
                    foreach (BlockData block in component)
                    {
                        log.cells[Key(block.x, block.z)] = componentLog;
                        try
                        {
                            byte row = LotManager.building.GetSubSet(lu, 0, block);
                            GameObject prefab = style.GetSubSetOrNull(row, block.shape);
                            List<SGBlockExtras> extras = GetDoorExtras(prefab);
                            int doors = 0;
                            foreach (SGBlockExtras item in extras) doors += item.doors?.Length ?? 0;
                            bool geometricDoor = useGeometry && KeepStyleDoorWindows.HasDoor(prefab, style.material);
                            if (doors > 0 || geometricDoor)
                            {
                                componentLog.currentRowDetectedSections++;
                                componentLog.taggedDoors += doors;
                                log.Detail("building=" + componentLog.number + " cell=" + Cell(block) + " row=" + row + " shape=" + block.shape +
                                    " taggedDoors=" + doors + " geometricDoor=" + geometricDoor);
                                if (doors > 0)
                                    foreach (SGBlockExtras item in extras) LogDoorSides(log, componentLog, lu, block, item);
                            }
                        }
                        catch (Exception exception) { log.Detail("building=" + componentLog.number + " cell=" + Cell(block) + " diagnostics failed: " + exception.Message); }
                    }
                    foreach (BlockData block in component) groundCells.Add(Key(block.x, block.z));
                    List<BoundaryEdge> boundary = GetBoundary(component);
                    List<DoorCandidate> candidates = GetCandidates(lu, boundary, log);
                    List<DoorCandidate> selected = SelectEntrances(lu, style, candidates, boundary, fallbackDoor, log, componentLog, useGeometry);
                    foreach (DoorCandidate entrance in selected)
                    {
                        int key = Key(entrance.block.x, entrance.block.z);
                        entrances[key] = entrance;
                        if (!allowedSides.TryGetValue(key, out List<int> sides))
                            allowedSides.Add(key, sides = new List<int>());
                        if (!sides.Contains(entrance.side)) sides.Add(entrance.side);
                        if (entrance.generatedDoor == null) componentLog.selectedNative++;
                        else componentLog.selectedFallback++;
                        log.Detail("building=" + componentLog.number + " cell=" + Cell(entrance.block) + " row=" + entrance.doorRow + " side=" + SideName(entrance.side) + " surface=" + DescribeSurface(lu, entrance.block, entrance.side) + " decision=" + (entrance.generatedDoor == null ? "keep selected native entrance" : "add fallback: no usable native entrance"));
                    }
                    if (selected.Count == 0)
                        log.Detail("building=" + componentLog.number + " decision=no entrance selected; allowedEdges=" + candidates.Count + " fallbackAvailable=" + (fallbackDoor != null));
                }

                recordBuildLot = lu;
                activeEntrances = entrances;
                activeGroundCells = groundCells;
                activeAllowedSides = allowedSides;
                activeLog = log;
                WriteDoorLog("select style=" + style.name + " components=" + components.Count +
                    " groundCells=" + groundCells.Count + " selectedCellsWithAllowedSides=" + allowedSides.Count +
                    " selectedEntrances=" + entrances.Count + " fallbackTemplateAvailable=" + (fallbackDoor != null));
            }
            catch (Exception)
            {
                recordBuildLot = __state.previousLot;
                activeEntrances = __state.previousEntrances;
                activeGroundCells = __state.previousGroundCells;
                activeAllowedSides = __state.previousAllowedSides;
                activeLog = __state.previousLog;
                activeUseGeometry = __state.previousUseGeometry;
            }
        }

        [HarmonyFinalizer]
        private static Exception Finalizer(Exception __exception, BuildState __state)
        {
            if (activeLog != null && activeLog != __state.previousLog) FlushDecisionLog(activeLog, __exception);
            recordBuildLot = __state.previousLot;
            activeEntrances = __state.previousEntrances;
            activeGroundCells = __state.previousGroundCells;
            activeAllowedSides = __state.previousAllowedSides;
            activeLog = __state.previousLog;
            activeUseGeometry = __state.previousUseGeometry;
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
                    byte originalRow = __result;
                    byte chosenRow = originalRow;
                    string rowDecision = "original row";
                    if (activeEntrances != null && activeEntrances.TryGetValue(cell, out DoorCandidate entrance))
                    {
                        if (entrance.generatedDoor == null && entrance.doorRow >= 0)
                        {
                            chosenRow = (byte)entrance.doorRow;
                            rowDecision = "selected allowed native-door row";
                        }
                        else if (entrance.generatedDoor != null)
                        {
                            int doorless = FindDoorlessRow(lu, style, bd, chosenRow, activeUseGeometry);
                            if (doorless >= 0)
                            {
                                chosenRow = (byte)doorless;
                                rowDecision = "doorless row for custom entrance";
                            }
                        }
                    }
                    else
                    {
                        int adaptedRow = KeepStyleDoorWindows.Row(style, chosenRow);
                        if (adaptedRow > 0)
                        {
                            chosenRow = (byte)adaptedRow;
                            rowDecision = "style ground-row adaptation";
                        }
                    }

                    if (HasForbiddenDoorFacing(lu, style, bd, chosenRow, activeUseGeometry, activeLog))
                    {
                        int doorless = FindDoorlessRow(lu, style, bd, chosenRow, activeUseGeometry);
                        if (doorless >= 0)
                        {
                            chosenRow = (byte)doorless;
                            rowDecision = "doorless row because this row has a door on a prohibited side";
                            if (activeEntrances != null && activeEntrances.TryGetValue(cell, out DoorCandidate invalidated) &&
                                invalidated.generatedDoor == null && activeLog?.Component(bd) is ComponentLog component &&
                                component.invalidatedNativeCells.Add(cell))
                            {
                                component.selectedNative = Math.Max(0, component.selectedNative - 1);
                                activeLog.Detail("building=" + component.number + " cell=" + Cell(bd) +
                                    " decision=selected native entrance invalidated after forbidden side check");
                            }
                            activeLog?.Detail("building=" + (activeLog.Component(bd)?.number ?? 0) + " cell=" + Cell(bd) +
                                " row=" + originalRow + "->" + chosenRow + " decision=replace entire section: at least one door faces a prohibited side");
                        }
                        else if (activeLog != null && RowHasAnyDoor(style, bd, chosenRow) &&
                            activeLog.Component(bd) is ComponentLog component && component.doorlessFailureCells.Add(cell))
                            activeLog.Detail("building=" + component.number + " cell=" + Cell(bd) + " row=" + chosenRow +
                                " decision=unsafe door section retained: style has no detected doorless row");
                    }

                    __result = chosenRow;
                    if (originalRow != __result && activeLog != null)
                    {
                        ComponentLog component = activeLog.Component(bd);
                        if (component != null && component.changedCells.Add(cell))
                        {
                            component.changedRows++;
                            if (RowHasAnyDoor(style, bd, originalRow)) component.replacedDoorRows++;
                            activeLog.Detail("building=" + component.number + " cell=" + Cell(bd) + " shape=" + bd.shape +
                                " rotationY=" + bd.rotationY + " row=" + originalRow + "->" + __result +
                                " decision=change section row: " + rowDecision);
                        }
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
            if (recordBuildLot != lu) return;
            if (activeEntrances == null || catalog == null || __result?.blocks == null)
            {
                activeLog?.Detail("record phase skipped entrancesAvailable=" + (activeEntrances != null) +
                    " catalogAvailable=" + (catalog != null) + " recordAvailable=" + (__result != null) +
                    " blocksAvailable=" + (__result?.blocks != null));
                return;
            }
            BuildingSets family = Assets._.GetBuildingSets(lu);
            if (family?.lod0Sets == null || lu.data.set == null || lu.data.set.Length == 0) return;
            int styleIndex = lu.data.set[0];
            if (styleIndex < 0 || styleIndex >= family.lod0Sets.Length) return;
            Set style = family.lod0Sets[styleIndex];
            int blockCountBeforeDoorWork = __result.blocks.Count;
            if (activeGroundCells != null && activeGroundCells.Count > 0)
            {
                activeLog?.Detail("record mesh rewrite disabled reason=synthetic face fill made sections transparent");
            }
            RemoveInvalidNativeDoors(lu, __result);
            EnsureFallbackDoors(lu);
            int generatedDoors = 0;
            foreach (DoorCandidate candidate in activeEntrances.Values)
            {
                DoorTemplate template = candidate.generatedDoor;
                if (template?.mesh == null || template.material == null) continue;
                if (!catalogDoors.TryGetValue(catalog, out CatalogDoor catalogDoor) || catalogDoor.template != template)
                {
                    activeLog?.Detail("cell=" + Cell(candidate.block) + " fallback not added: door geometry unavailable in this catalog");
                    continue;
                }
                int geometryId = catalogDoor.geometry;
                int vertexCount = (int)catalog.Geometry(geometryId).vertexCount;
                BlockData block = candidate.block;
                Vector3 outward = SideOutward(lu.data, candidate.side).normalized;
                LotTile tile = lu.GetTileAt(block.x, block.z);
                VPIGBlockRecord wall = KeepStyleDoorSoup.At(__result, tile.position);
                if (wall == null || outward.sqrMagnitude < 0.5f)
                {
                    activeLog?.Detail("cell=" + Cell(block) + " fallback not added: " + (wall == null ? "ground wall record not found" : "invalid outward direction"));
                    continue;
                }
                Vector3 localOutward = KeepStyleDoorSoup.Local(wall, outward);
                float front = FindWallFront(KeepStyleDoorSoup.Read(catalog, wall.lod0GeometryId), localOutward) + 0.04f;
                Matrix4x4 placement = new Matrix4x4
                {
                    m00 = outward.z, m02 = outward.x, m11 = 1f,
                    m20 = -outward.x, m22 = outward.z, m33 = 1f,
                    m03 = wall.objectToWorld.m03 + outward.x * front,
                    m13 = wall.objectToWorld.m13,
                    m23 = wall.objectToWorld.m23 + outward.z * front
                };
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
                ComponentLog component = activeLog?.Component(block);
                if (component != null) component.generatedDoors++;
                activeLog?.Detail("building=" + (component?.number ?? 0) + " cell=" + Cell(block) + " side=" + SideName(candidate.side) + " surface=" + DescribeSurface(lu, block, candidate.side) + " result=fallback added geometry=" + geometryId + " front=" + front.ToString("F2"));
            }
            WriteDoorLog("record style=" + style.name + " blocks=" + blockCountBeforeDoorWork + "->" +
                __result.blocks.Count + " generatedDoors=" + generatedDoors + " meshRewrite=disabled");
        }

        private static bool TryGetGroundBlock(LotUnit lot, VPIGBlockRecord record, out BlockData found)
        {
            found = default;
            if (activeGroundCells == null || lot?.data?.blockData == null) return false;
            float best = 1f;
            bool matched = false;
            foreach (BlockData block in lot.data.blockData)
            {
                int key = Key(block.x, block.z);
                if (block.floorBLOCK != 0 || !activeGroundCells.Contains(key)) continue;
                Vector3 position = lot.GetTileAt(block.x, block.z).position;
                float dx = record.objectToWorld.m03 - position.x;
                float dz = record.objectToWorld.m23 - position.z;
                float dy = record.objectToWorld.m13 - position.y;
                float distance = dx * dx + dz * dz;
                if (distance >= best || Mathf.Abs(dy) >= 1f) continue;
                best = distance;
                found = block;
                matched = true;
            }
            return matched;
        }

        private static int AllowedDoorDirections(LotUnit lot, VPIGBlockRecord record)
        {
            if (!TryGetGroundBlock(lot, record, out BlockData block) || activeAllowedSides == null ||
                !activeAllowedSides.TryGetValue(Key(block.x, block.z), out List<int> sides)) return 0;
            int mask = 0;
            Quaternion inverse = Quaternion.Inverse(record.objectToWorld.rotation);
            foreach (int side in sides)
            {
                Vector3 local = inverse * SideOutward(lot.data, side);
                mask |= 1 << DirectionSide(local);
            }
            return mask;
        }

        private static GameObject DoorPrefabForRecord(LotUnit lot, Set style, VPIGBlockRecord record)
        {
            if (!TryGetGroundBlock(lot, record, out BlockData block)) return null;
            byte row = LotManager.building.GetSubSet(lot, 0, block);
            return style.GetSubSetOrNull(row, block.shape);
        }

        private static void EnsureFallbackDoors(LotUnit lot)
        {
            if (activeLog == null || activeEntrances == null) return;
            if (activeAllowedSides == null) activeAllowedSides = new Dictionary<int, List<int>>();
            foreach (ComponentLog component in activeLog.components)
            {
                int retained = component.keptDoorRecords + component.selectedNative;
                if (retained > 0)
                {
                    activeLog.Detail("building=" + component.number + " fallback skipped: retained entrance sections=" + retained +
                        " (doorRecords=" + component.keptDoorRecords + ", selectedNativeSections=" + component.selectedNative + ")");
                    continue;
                }

                int target = Math.Max(1, (component.cells + 3) / 4);
                if (fallbackDoorTemplate == null)
                {
                    activeLog.Detail("building=" + component.number + " fallback required target=" + target +
                        " but fallback door template is unavailable");
                    continue;
                }

                List<BlockData> componentBlocks = new List<BlockData>();
                foreach (BlockData block in lot.data.blockData)
                    if (block.floorBLOCK == 0 && activeLog.Component(block) == component)
                        componentBlocks.Add(block);
                List<BoundaryEdge> boundary = GetBoundary(componentBlocks);
                List<DoorCandidate> candidates = GetCandidates(lot, boundary, activeLog);
                List<DoorCandidate> unique = new List<DoorCandidate>();
                foreach (DoorCandidate candidate in candidates)
                {
                    int index = unique.FindIndex(existing => SameCell(existing.block, candidate.block));
                    if (index < 0) unique.Add(candidate);
                    else if (candidate.street && !unique[index].street) unique[index] = candidate;
                }

                HashSet<int> used = new HashSet<int>();
                foreach (DoorCandidate current in activeEntrances.Values)
                    if (activeLog.Component(current.block) == component && current.generatedDoor != null)
                        used.Add(Key(current.block.x, current.block.z));

                activeLog.Detail("building=" + component.number + " no retained doors; groundSections=" + component.cells +
                    " targetFallbackDoors=" + target + " existingFallbackDoors=" + used.Count +
                    " allowedCandidateCells=" + unique.Count + " templateAvailable=true");

                while (used.Count < target)
                {
                    DoorCandidate best = null;
                    int bestDistance = int.MinValue;
                    foreach (DoorCandidate candidate in unique)
                    {
                        int key = Key(candidate.block.x, candidate.block.z);
                        if (used.Contains(key)) continue;
                        int nearest = int.MaxValue;
                        foreach (int usedKey in used)
                        {
                            int usedX = (usedKey >> 8) - 128;
                            int usedZ = (usedKey & 255) - 128;
                            nearest = Math.Min(nearest, Math.Abs(candidate.block.x - usedX) + Math.Abs(candidate.block.z - usedZ));
                        }
                        if (used.Count == 0) nearest = 0;
                        if (best == null || nearest > bestDistance ||
                            (nearest == bestDistance && candidate.street && !best.street))
                        {
                            best = candidate;
                            bestDistance = nearest;
                        }
                    }
                    if (best == null) break;

                    int cell = Key(best.block.x, best.block.z);
                    if (!activeEntrances.TryGetValue(cell, out DoorCandidate selected))
                    {
                        selected = best;
                        selected.doorRow = LotManager.building.GetSubSet(lot, 0, selected.block);
                        activeEntrances[cell] = selected;
                    }
                    if (selected.generatedDoor == null)
                    {
                        if (!component.invalidatedNativeCells.Contains(cell) && component.selectedNative > 0)
                            component.selectedNative--;
                        component.selectedFallback++;
                        selected.generatedDoor = fallbackDoorTemplate;
                        selected.doorRow = LotManager.building.GetSubSet(lot, 0, selected.block);
                    }
                    if (!activeAllowedSides.TryGetValue(cell, out List<int> sides))
                        activeAllowedSides[cell] = sides = new List<int>();
                    if (!sides.Contains(selected.side)) sides.Add(selected.side);
                    used.Add(cell);
                    activeLog.Detail("building=" + component.number + " cell=" + Cell(selected.block) + " side=" +
                        SideName(selected.side) + " surface=" + DescribeSurface(lot, selected.block, selected.side) +
                        " decision=add fallback to meet one-per-four-section target");
                }

                if (used.Count < target)
                    activeLog.Detail("building=" + component.number + " fallback shortfall=" + (target - used.Count) +
                        " because allowed candidate cells were exhausted");
            }
        }

        private static void RemoveInvalidNativeDoors(LotUnit lot, VPIGLotRecord record)
        {
            if (record.doors == null || record.doorPoints == null || activeGroundCells == null) return;
            List<int> removeBlocks = new List<int>();
            for (int i = record.doors.Count - 1; i >= 0; i--)
            {
                if (i >= record.doorPoints.Count) continue;
                Vector3 point = record.doorPoints[i];
                BlockData nearest = default;
                float best = 4.5f * 4.5f;
                bool found = false;
                foreach (BlockData block in lot.data.blockData)
                {
                    if (block.floorBLOCK != 0 || !activeGroundCells.Contains(Key(block.x, block.z))) continue;
                    LotTile tile = lot.GetTileAt(block.x, block.z);
                    if (Mathf.Abs(point.y - tile.position.y) >= 1f) continue;
                    float dx = point.x - tile.position.x, dz = point.z - tile.position.z;
                    float distance = dx * dx + dz * dz;
                    if (distance < best) { best = distance; nearest = block; found = true; }
                }
                if (!found)
                {
                    activeLog?.Detail("doorRecord=" + record.doors[i] + " decision=unchanged: could not match to ground cell point=" + point);
                    continue;
                }
                Vector3 centre = lot.GetTileAt(nearest.x, nearest.z).position;
                Vector3 offset = Vector3.ProjectOnPlane(point - centre, Vector3.up);
                int facing = -1;
                float alignment = float.NegativeInfinity;
                for (int side = 0; side < 4; side++)
                {
                    float dot = Vector3.Dot(offset, SideOutward(lot.data, side).normalized);
                    if (dot > alignment) { alignment = dot; facing = side; }
                }
                int key = Key(nearest.x, nearest.z);
                ComponentLog component = activeLog?.Component(nearest);
                if (activeAllowedSides != null && activeAllowedSides.TryGetValue(key, out List<int> sides) && sides.Contains(facing))
                {
                    if (component != null) component.keptDoorRecords++;
                    activeLog?.Detail("building=" + (component?.number ?? 0) + " cell=" + Cell(nearest) + " side=" + SideName(facing) + " surface=" + DescribeSurface(lot, nearest, facing) + " result=tagged door record kept");
                    continue;
                }
                if (component != null) component.removedDoorRecords++;
                activeLog?.Detail("building=" + (component?.number ?? 0) + " cell=" + Cell(nearest) + " side=" + SideName(facing) + " surface=" + DescribeSurface(lot, nearest, facing) + " result=tagged door record removed: side not allowed");
                removeBlocks.Add(record.doors[i]);
                record.doors.RemoveAt(i);
                record.doorPoints.RemoveAt(i);
            }
            removeBlocks.Sort((a, b) => b.CompareTo(a));
            foreach (int index in removeBlocks)
            {
                if (index < 0 || index >= record.blocks.Count) continue;
                record.blocks.RemoveAt(index);
                for (int i = 0; i < record.doors.Count; i++)
                    if (record.doors[i] > index) record.doors[i]--;
            }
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

        internal static void LogPlacedLotProp(object owner, GameObject prefab, Matrix4x4 matrix)
        {
            if (!(owner is LotUnit lot) || prefab == null || !placedPropLogs.TryGetValue(lot, out PlacedPropLogState state) || state.logged >= 300)
                return;
            Vector3 position = new Vector3(matrix.m03, matrix.m13, matrix.m23);
            string locations = DescribePropWallLocations(lot, position);
            if (string.IsNullOrEmpty(locations))
                locations = DescribeNearestPropWallLocation(lot, position);

            string propTypes = "unknown";
            List<PropDefinition> definitions = PropsLibrary._?.allProps;
            if (definitions != null)
                foreach (PropDefinition definition in definitions)
                    if (definition?.prefab == prefab && definition.propTypes != null)
                    {
                        propTypes = string.Join(",", definition.propTypes);
                        break;
                    }

            state.logged++;
            WriteDoorLog("lot=" + lot.data.lotIndex + " placed-prop name=" + prefab.name +
                " mesh=" + (prefab.GetComponent<MeshFilter>()?.sharedMesh != null ? prefab.GetComponent<MeshFilter>().sharedMesh.name : "-") +
                " types=" + propTypes + " position=" + position.ToString("F2") + " wallLocations=" + locations);
        }

        private static void LogSelectedSectionPropMetadata(LotUnit lot, Set style)
        {
            if (lot?.data?.blockData == null || style == null) return;
            HashSet<int> seenPrefabs = new HashSet<int>();
            VPIGCatalog catalog = VPIGBuildingManager.Catalog();
            int inspected = 0;
            int withNamedProps = 0;
            foreach (BlockData block in lot.data.blockData)
            {
                byte subset = LotManager.building.GetSubSet(lot, block.floorBLOCK, block);
                GameObject prefab = style.GetSubSetOrNull(subset, block.shape);
                if (prefab == null || !seenPrefabs.Add(prefab.GetInstanceID())) continue;
                inspected++;

                PropObject[] authoredObjects = prefab.GetComponentsInChildren<PropObject>(true);
                PropUnit[] catalogProps = catalog != null ? catalog.PropMetadata(prefab) : null;
                if (authoredObjects.Length > 0 || (catalogProps != null && catalogProps.Length > 0)) withNamedProps++;

                StringBuilder line = new StringBuilder("lot=").Append(lot.data.lotIndex)
                    .Append(" section-prop-prefab style=").Append(style.name)
                    .Append(" subset=").Append(subset).Append(" shape=").Append(block.shape)
                    .Append(" prefab=").Append(prefab.name)
                    .Append(" authoredPropObjects=").Append(authoredObjects.Length)
                    .Append(" catalogPropMetadata=").Append(catalogProps != null ? catalogProps.Length : 0);
                foreach (PropObject prop in authoredObjects)
                {
                    if (prop == null) continue;
                    line.Append(" | object=").Append(TransformPath(prop.transform))
                        .Append(" type=").Append(prop.propType)
                        .Append(" space=").Append(prop.space)
                        .Append(" localPosition=").Append(prop.transform.localPosition.ToString("F2"));
                }
                if (catalogProps != null)
                    foreach (PropUnit prop in catalogProps)
                        line.Append(" | catalog type=").Append(prop.propType)
                            .Append(" space=").Append(prop.space)
                            .Append(" localPosition=").Append(prop.position.ToString("F2"));
                WriteDoorLog(line.ToString());
            }
            WriteDoorLog("lot=" + lot.data.lotIndex + " section-prop-prefabs inspected=" + inspected +
                " prefabsWithProps=" + withNamedProps + " style=" + style.name);
        }

        private static string TransformPath(Transform item)
        {
            if (item == null) return "-";
            string path = item.name;
            for (Transform parent = item.parent; parent != null; parent = parent.parent)
                path = parent.name + "/" + path;
            return path;
        }

        private static string DescribeNearestPropWallLocation(LotUnit lot, Vector3 position)
        {
            if (lot?.data?.blockData == null) return "relation=no-ground-sections";
            BlockData nearestBlock = default(BlockData);
            LotTile nearestTile = default(LotTile);
            float nearestDistance = float.MaxValue;
            bool found = false;
            foreach (BlockData block in lot.data.blockData)
            {
                if (block.floorBLOCK != 0) continue;
                LotTile tile = lot.GetTileAt(block.x, block.z);
                if (!tile.exists) continue;
                float distance = (tile.position - position).sqrMagnitude;
                if (distance >= nearestDistance) continue;
                nearestDistance = distance;
                nearestBlock = block;
                nearestTile = tile;
                found = true;
            }
            if (!found) return "relation=no-ground-sections";

            Vector3 delta = position - nearestTile.position;
            float alongX = Vector3.Dot(delta, lot.data.moveX.normalized);
            float alongZ = Vector3.Dot(delta, lot.data.moveZ.normalized);
            string side = Mathf.Abs(alongX) > Mathf.Abs(alongZ)
                ? (alongX < 0f ? "x-" : "x+")
                : (alongZ < 0f ? "z-" : "z+");
            return "cell=" + Cell(nearestBlock) + "/side=" + side + "/relation=nearest-ground-cell" +
                "/planarDistance=" + Mathf.Sqrt(nearestDistance).ToString("F2") + "/verticalOffset=" + delta.y.ToString("F2");
        }

        private static string DescribePropWallLocations(LotUnit lot, Vector3 position)
        {
            if (lot?.data?.blockData == null) return string.Empty;
            float cellSize = LotManager._ != null ? LotManager._.cellSize : 6f;
            float halfCell = cellSize * 0.5f;
            Vector3 axisX = lot.data.moveX.normalized;
            Vector3 axisZ = lot.data.moveZ.normalized;
            int[] dx = { 0, 0, -1, 1 };
            int[] dz = { -1, 1, 0, 0 };
            HashSet<string> locations = new HashSet<string>();
            foreach (BlockData block in lot.data.blockData)
            {
                if (block.floorBLOCK != 0) continue;
                LotTile tile = lot.GetTileAt(block.x, block.z);
                if (!tile.exists) continue;
                Vector3 delta = position - tile.position;
                float alongX = Vector3.Dot(delta, axisX);
                float alongZ = Vector3.Dot(delta, axisZ);
                if (Mathf.Abs(delta.y) <= 5f && Mathf.Abs(alongX) <= halfCell + 0.75f && Mathf.Abs(alongZ) <= halfCell + 0.75f)
                {
                    if (Mathf.Abs(alongZ) >= halfCell - 1.5f)
                        locations.Add("cell=" + Cell(block) + "/side=" + (alongZ < 0f ? "z-" : "z+") + "/relation=attached-to-cell");
                    if (Mathf.Abs(alongX) >= halfCell - 1.5f)
                        locations.Add("cell=" + Cell(block) + "/side=" + (alongX < 0f ? "x-" : "x+") + "/relation=attached-to-cell");
                }

                for (int side = 0; side < 4; side++)
                {
                    LotTile adjacent = lot.GetTileAt(block.x + dx[side], block.z + dz[side]);
                    Vector3 outward = lot.data.moveX * dx[side] + lot.data.moveZ * dz[side];
                    if (outward.sqrMagnitude < 0.001f) continue;
                    Vector3 frontage = adjacent.exists
                        ? adjacent.position
                        : tile.position + outward.normalized * cellSize;
                    Vector3 frontageDelta = position - frontage;
                    if (Mathf.Abs(frontageDelta.y) <= 5f &&
                        Mathf.Abs(Vector3.Dot(frontageDelta, axisX)) <= halfCell + 0.75f &&
                        Mathf.Abs(Vector3.Dot(frontageDelta, axisZ)) <= halfCell + 0.75f)
                        locations.Add("cell=" + Cell(block) + "/side=" + SideName(side) + "/relation=frontage-cell");
                }
                if (locations.Count >= 8) break;
            }
            if (locations.Count == 0) return string.Empty;
            StringBuilder result = new StringBuilder();
            foreach (string location in locations)
            {
                if (result.Length > 0) result.Append(';');
                result.Append(location);
            }
            return result.ToString();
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

        internal static void BeginLogSession()
        {
            try
            {
                string folder = KeepStyleMod.Instance?.DoorLogFolder;
                if (string.IsNullOrEmpty(folder)) return;
                Directory.CreateDirectory(folder);
                File.WriteAllText(Path.Combine(folder, "KeepStyle.log"),
                    DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss.fff") + " Keep Style session started (UTC)" + Environment.NewLine);
            }
            catch (Exception)
            {
            }
        }

        private static string Cell(BlockData block) => "(" + block.x + "," + block.z + ")";

        private static string SideName(int side)
        {
            switch (side)
            {
                case 0: return "z-";
                case 1: return "z+";
                case 2: return "x-";
                case 3: return "x+";
                default: return "unknown";
            }
        }

        private static string DescribeSurface(LotUnit lot, BlockData block, int side)
        {
            try
            {
            int[] dx = { 0, 0, -1, 1 };
            int[] dz = { -1, 1, 0, 0 };
            if (side < 0 || side >= 4) return "unknown";
            LotTile adjacent = lot.GetTileAt(block.x + dx[side], block.z + dz[side]);
            if (adjacent.exists) return ((TileType)adjacent.type) + "(" + adjacent.type + ")";
            Vector3 outward = lot.data.moveX * dx[side] + lot.data.moveZ * dz[side];
            if (outward.sqrMagnitude < 0.001f) return "lot edge; invalid direction";
            Vector3 centre = lot.GetTileAt(block.x, block.z).position;
            bool road = RoadAtLotEdge(centre, outward, out bool detected, out float gap, out float directLimit);
            return "lot edge; roadDetected=" + detected + " gapFromProbeStart=" + gap.ToString("F2") +
                " directLimit=" + directLimit.ToString("F2") + " accepted=" + road;
            }
            catch (Exception exception) { return "surface lookup failed: " + exception.Message; }
        }

        private static void LogDoorSides(DoorDecisionLog log, ComponentLog component, LotUnit lot, BlockData block, SGBlockExtras extras)
        {
            if (extras?.doors == null) return;
            for (int i = 0; i < extras.doors.Length; i++)
            {
                if (extras.doors[i] == null || extras.hinges == null || i >= extras.hinges.Length)
                {
                    log.Detail("building=" + component.number + " cell=" + Cell(block) + " door=" + i + " direction=unknown: missing mesh or hinge");
                    continue;
                }
                int localSide = DirectionSide(extras.hinges[i] + extras.doors[i].bounds.center);
                Quaternion rotation = lot.data.lotRotation * Quaternion.Euler(0f, DataConverter.ByteToRotation(block.rotationY), 0f);
                int side = -1;
                for (int j = 0; j < 4; j++)
                    if (DirectionSide(Quaternion.Inverse(rotation) * SideOutward(lot.data, j)) == localSide) { side = j; break; }
                log.Detail("building=" + component.number + " cell=" + Cell(block) + " door=" + i + " side=" + SideName(side) + " surface=" + DescribeSurface(lot, block, side));
            }
        }

        private static void FlushDecisionLog(DoorDecisionLog log, Exception error)
        {
            StringBuilder output = new StringBuilder();
            output.Append("door decisions lot=").Append(log.lot).Append(" style=").Append(log.style)
                .Append(" isolatedBuildings=").Append(log.totalComponents);
            if (error != null) output.Append(" error=").Append(error);
            foreach (ComponentLog component in log.components)
                output.Append("\n  building=").Append(component.number).Append(" groundSections=").Append(component.cells)
                    .Append(" currentRowDetectedSections=").Append(component.currentRowDetectedSections).Append(" taggedDoorRecords=").Append(component.taggedDoors)
                    .Append(" replacedRows=").Append(component.changedRows).Append(" replacedDoorRows=").Append(component.replacedDoorRows)
                    .Append(" selectedStyleSections=").Append(component.selectedNative).Append(" selectedFallback=").Append(component.selectedFallback)
                    .Append(" keptDoorRecords=").Append(component.keptDoorRecords).Append(" removedDoorRecords=").Append(component.removedDoorRecords)
                    .Append(" addedFallbackDoors=").Append(component.generatedDoors);
            foreach (string detail in log.details) output.Append("\n    ").Append(detail);
            if (log.omitted > 0) output.Append("\n    details omitted=").Append(log.omitted);
            WriteDoorLog(output.ToString());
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

        private static int BoundaryDirectionKey(BlockData block, int side) => (Key(block.x, block.z) << 2) | side;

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

        private static List<DoorCandidate> GetCandidates(LotUnit lot, List<BoundaryEdge> boundary, DoorDecisionLog log)
        {
            List<DoorCandidate> result = new List<DoorCandidate>();
            for (int i = 0; i < boundary.Count; i++)
            {
                BoundaryEdge edge = boundary[i];
                int edgeKey = BoundaryDirectionKey(edge.block, edge.side);
                bool allowed = IsAllowedDoorSide(lot, edge.block, edge.side, log, out string surface, out bool street);
                if (log == null || log.roadEdgeChecks.Add(edgeKey))
                    log?.Detail("building=" + (log.Component(edge.block)?.number ?? 0) +
                        " cell=" + Cell(edge.block) + " side=" + SideName(edge.side) +
                        " surface=" + surface + " decision=" + (allowed ? "allow entrance frontage" : "reject entrance frontage"));
                if (allowed)
                    result.Add(new DoorCandidate { block = edge.block, side = edge.side, street = street, boundaryEdge = i });
            }
            return result;
        }

        private static bool IsAllowedDoorSide(LotUnit lot, BlockData block, int side, DoorDecisionLog log,
            out string surface, out bool street)
        {
            street = false;
            int[] dxs = { 0, 0, -1, 1 };
            int[] dzs = { -1, 1, 0, 0 };
            if (lot == null || lot.data == null || side < 0 || side >= 4)
            {
                surface = "unknown";
                return false;
            }

            int key = BoundaryDirectionKey(block, side);
            if (log != null && log.sideDecisions.TryGetValue(key, out SideDecision cached))
            {
                surface = cached.surface;
                street = cached.street;
                return cached.allowed;
            }

            LotTile adjacent = lot.GetTileAt(block.x + dxs[side], block.z + dzs[side]);
            LotTile tile = lot.GetTileAt(block.x, block.z);
            Vector3 outward = lot.data.moveX * dxs[side] + lot.data.moveZ * dzs[side];
            float cellSize = LotManager._ != null ? LotManager._.cellSize : 6f;
            Vector3 frontagePosition = adjacent.exists
                ? adjacent.position
                : tile.position + (outward.sqrMagnitude > 0.001f ? outward.normalized * cellSize : Vector3.zero);
            bool park = Parks._ != null && Parks._.InBorder(frontagePosition);
            bool propPresent = HasBlockingPropInCell(lot, frontagePosition);

            bool allowed;
            if (park)
            {
                allowed = false;
                surface = "park cell" + (adjacent.exists ? " tileType=" + (TileType)adjacent.type : " outside lot");
            }
            else if (propPresent)
            {
                allowed = false;
                surface = "prop occupies frontage cell" + (adjacent.exists ? " tileType=" + (TileType)adjacent.type : " outside lot");
            }
            else if (adjacent.exists)
            {
                TileType type = (TileType)adjacent.type;
                allowed = type == TileType.ParkingSlot || type == TileType.ParkingAccess || type == TileType.WalkingAccess;
                surface = type + "(" + adjacent.type + ")";
            }
            else
            {
                if (outward.sqrMagnitude < 0.001f)
                {
                    allowed = false;
                    surface = "lot edge; roadCheck=skipped; invalid outward vector";
                }
                else
                {
                    bool road = RoadAtLotEdge(tile.position, outward, out bool detected, out float gap, out float directLimit);
                    allowed = road;
                    street = road;
                    surface = "lot edge; roadDetected=" + detected + " gapFromProbeStart=" + gap.ToString("F2") +
                        " directLimit=" + directLimit.ToString("F2");
                }
            }

            surface = "park=" + park + " propPresent=" + propPresent + " " + surface;
            if (log != null) log.sideDecisions[key] = new SideDecision { allowed = allowed, street = street, surface = surface };
            return allowed;
        }

        private static bool HasBlockingPropInCell(LotUnit lot, Vector3 cellCentre)
        {
            float cellSize = LotManager._ != null ? LotManager._.cellSize : 6f;
            Vector3 axisX = lot.data.moveX.normalized;
            Vector3 axisZ = lot.data.moveZ.normalized;
            float halfCell = cellSize * 0.5f;

            bool InCell(Vector3 position)
            {
                Vector3 delta = position - cellCentre;
                if (Mathf.Abs(delta.y) > Mathf.Max(1.5f, cellSize * 0.25f)) return false;
                delta.y = 0f;
                return Mathf.Abs(Vector3.Dot(delta, axisX)) <= halfCell &&
                    Mathf.Abs(Vector3.Dot(delta, axisZ)) <= halfCell;
            }

            if (DataManager._?.allProps != null)
            {
                foreach (PropEntry prop in DataManager._.allProps)
                    if (prop.go != null && InCell(prop.data.position)) return true;
            }

            if (lot.pus != null)
            {
                foreach (PropUnit prop in lot.pus)
                {
                    if (prop.propType == PropType.Roof || prop.propType == PropType.Balcony ||
                        prop.propType == PropType.Facade || prop.propType == PropType.BrandSign ||
                        prop.propType == PropType.Smoke || prop.propType == PropType.CarSlot) continue;
                    if (InCell(prop.position)) return true;
                }
            }
            return false;
        }

        private static bool HasForbiddenDoorFacing(LotUnit lot, Set style, BlockData block, int row,
            bool useGeometry, DoorDecisionLog log)
        {
            bool forbidden = false;
            for (int side = 0; side < 4; side++)
            {
                bool doorFacing = RowHasDoorFacing(lot, style, block, side, row, useGeometry);
                bool allowed = IsAllowedDoorSide(lot, block, side, log, out string surface, out _);
                GameObject prefab = style.GetSubSetOrNull(row, block.shape);
                log?.Detail("building=" + (log.Component(block)?.number ?? 0) + " cell=" + Cell(block) +
                    " shape=" + block.shape + " rotationY=" + block.rotationY + " prefab=" + (prefab == null ? "<null>" : prefab.name) +
                    " row=" + row + " side=" + SideName(side) + " doorFacing=" + doorFacing + " surface=" + surface +
                    " decision=" + (!doorFacing ? "no door here" : allowed ? "door side allowed" : "door side prohibited; replace section"));
                if (doorFacing && !allowed) forbidden = true;
            }
            return forbidden;
        }

        private static bool RoadAtLotEdge(Vector3 tileCentre, Vector3 outward, out bool detected, out float gap, out float directLimit)
        {
            float cellSize = LotManager._ != null ? LotManager._.cellSize : 0f;
            directLimit = cellSize;
            detected = LotGrid.RoadAhead(tileCentre + outward * 0.5f, outward.normalized, out gap);
            return detected && gap <= directLimit;
        }

        private static List<DoorCandidate> SelectEntrances(LotUnit lot, Set style,
            List<DoorCandidate> candidates, List<BoundaryEdge> boundary, DoorTemplate fallbackDoor,
            DoorDecisionLog log, ComponentLog componentLog, bool useGeometry)
        {
            List<DoorCandidate> selected = new List<DoorCandidate>();
            if (boundary.Count == 0) return selected;

            HashSet<int> allowedBoundarySides = new HashSet<int>();
            foreach (DoorCandidate candidate in candidates)
                allowedBoundarySides.Add(BoundaryDirectionKey(candidate.block, candidate.side));
            foreach (BoundaryEdge edge in boundary)
            {
                if (allowedBoundarySides.Contains(BoundaryDirectionKey(edge.block, edge.side))) continue;
                byte row = LotManager.building.GetSubSet(lot, 0, edge.block);
                if (!RowHasDoorFacing(lot, style, edge.block, edge.side, row, useGeometry)) continue;
                log.Detail("building=" + componentLog.number + " cell=" + Cell(edge.block) +
                    " side=" + SideName(edge.side) + " row=" + row + " surface=" + DescribeSurface(lot, edge.block, edge.side) +
                    " decision=current style row has door on prohibited side");
            }

            List<DoorCandidate> native = new List<DoorCandidate>();
            foreach (DoorCandidate candidate in candidates)
            {
                byte currentRow = LotManager.building.GetSubSet(lot, 0, candidate.block);
                candidate.doorRow = FindDoorRow(lot, style, candidate.block, candidate.side, currentRow, useGeometry);
                if (candidate.doorRow >= 0)
                {
                    native.Add(candidate);
                    log.Detail("building=" + componentLog.number + " cell=" + Cell(candidate.block) +
                        " side=" + SideName(candidate.side) + " row=" + currentRow + "->" + candidate.doorRow +
                        " decision=style door candidate faces allowed edge");
                }
                else
                {
                    log.Detail("building=" + componentLog.number + " cell=" + Cell(candidate.block) +
                        " side=" + SideName(candidate.side) + " row=" + currentRow +
                        " decision=no door facing allowed edge in any row; detection=" + (useGeometry ? "geometry" : "SGBlockExtras"));
                }
            }

            if (native.Count > 0)
            {
                foreach (DoorCandidate candidate in native)
                {
                    if (!selected.Exists(existing => SameCell(existing.block, candidate.block))) selected.Add(candidate);
                }
                log.Detail("building=" + componentLog.number + " detectedDoorFacingSides=" + native.Count +
                    " detectedDoorSectionCells=" + selected.Count + " decision=selected detected style-door cells");
            }
            else if (fallbackDoor != null && candidates.Count > 0)
            {
                DoorCandidate candidate = candidates.Find(item => item.street) ?? candidates[0];
                candidate.generatedDoor = fallbackDoor;
                candidate.doorRow = LotManager.building.GetSubSet(lot, 0, candidate.block);
                selected.Add(candidate);
                log.Detail("building=" + componentLog.number +
                    " detectedDoorFacingSides=0 decision=one initial fallback; no tagged or geometric door faces an allowed edge");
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
            Mesh mesh = new Mesh { name = "Keep Style generated entrance" };
            mesh.SetVertices(vertices);
            mesh.SetNormals(normals);
            mesh.SetUVs(0, uv);
            mesh.SetTriangles(triangles, 0);
            mesh.RecalculateBounds();
            return mesh;

            void Box(float x0, float x1, float y0, float y1, float z0, float z1, Rect picture)
            {
                int start = vertices.Count;
                AddBox(vertices, normals, uv, triangles, x0, x1, y0, y1, z0 - z1, picture, picture);
                for (int i = start; i < vertices.Count; i++) vertices[i] += Vector3.forward * z1;
            }

            void Face(float x0, float x1, float y0, float y1, float z, Rect picture)
            {
                AddQuad(vertices, normals, uv, triangles, new Vector3(x0, y0, z), new Vector3(x1, y0, z),
                    new Vector3(x1, y1, z), new Vector3(x0, y1, z), Vector3.forward, picture);
            }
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

        private static float FindWallFront(List<VPIGVertex> piece, Vector3 outward)
        {
            float front = 2f;
            for (int i = 0; i + 2 < piece.Count; i += 3)
            {
                float left = float.MaxValue, right = float.MinValue;
                float bottom = float.MaxValue, furthest = float.MinValue;
                for (int j = 0; j < 3; j++)
                {
                    Vector3 p = piece[i + j].position;
                    float across = outward.z * p.x - outward.x * p.z;
                    left = Mathf.Min(left, across);
                    right = Mathf.Max(right, across);
                    bottom = Mathf.Min(bottom, p.y);
                    furthest = Mathf.Max(furthest, KeepStyleDoorSoup.Dot(p, outward));
                }
                if (left < 1.05f && right > -1.05f && bottom < 1.9f)
                    front = Mathf.Max(front, furthest);
            }
            return Mathf.Min(front, 3.6f);
        }

        private static int CountTaggedDoorPrefabs(Set style)
        {
            int count = 0;
            for (int row = 0; row < Set.SubSetCount; row++)
                for (int shape = 0; shape < 4; shape++)
                {
                    GameObject prefab = style.GetSubSetOrNull(row, shape);
                    if (GetDoorExtras(prefab).Exists(extras => extras.doors != null && extras.doors.Length > 0)) count++;
                }
            return count;
        }

        private static List<SGBlockExtras> GetDoorExtras(GameObject prefab)
        {
            SGBlockExtras extras = prefab == null ? null : prefab.GetComponent<SGBlockExtras>();
            return extras == null ? new List<SGBlockExtras>() : new List<SGBlockExtras> { extras };
        }

        private static int FindDoorRow(LotUnit lot, Set style, BlockData block, int side, int preferred, bool useGeometry)
        {
            foreach (int row in GroundFloorRows(lot, block, preferred, forEntrance: true))
                if (RowHasDoorFacing(lot, style, block, side, row, useGeometry) &&
                    !HasForbiddenDoorFacing(lot, style, block, row, useGeometry, null)) return row;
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
            List<SGBlockExtras> extras = GetDoorExtras(prefab);
            return extras.Exists(item => item.doors != null && item.doors.Length > 0) ||
                (activeUseGeometry && KeepStyleDoorWindows.HasDoor(prefab, style.material));
        }

        private static bool RowHasDoorFacing(LotUnit lot, Set style, BlockData block, int side, int row, bool useGeometry)
        {
            GameObject prefab = style.GetSubSetOrNull(row, block.shape);
            Vector3 outward = SideOutward(lot.data, side);
            Quaternion rotation = lot.data.lotRotation * Quaternion.Euler(0f, DataConverter.ByteToRotation(block.rotationY), 0f);
            int desiredSide = DirectionSide(Quaternion.Inverse(rotation) * outward);
            foreach (SGBlockExtras extras in GetDoorExtras(prefab))
            {
                if (extras.doors == null || extras.hinges == null) continue;
                int count = Math.Min(extras.doors.Length, extras.hinges.Length);
                for (int i = 0; i < count; i++)
                {
                    if (extras.doors[i] == null) continue;
                    Vector3 localDoor = extras.hinges[i] + extras.doors[i].bounds.center;
                    Vector3 prefabDoor = prefab.transform.InverseTransformPoint(extras.transform.TransformPoint(localDoor));
                    if (DirectionSide(prefabDoor) == desiredSide)
                        return true;
                }
            }
            return useGeometry && KeepStyleDoorWindows.HasDoorFacing(prefab, Quaternion.Inverse(rotation) * outward, style.material);
        }

        private static int FindDoorlessRow(LotUnit lot, Set style, BlockData block, int preferred, bool useGeometry)
        {
            foreach (int row in GroundFloorRows(lot, block, preferred, forEntrance: false))
            {
                GameObject prefab = style.GetSubSetOrNull(row, block.shape);
                bool taggedDoor = prefab != null && GetDoorExtras(prefab)
                    .Exists(extras => extras.doors != null && extras.doors.Length > 0);
                bool geometricDoor = prefab != null && useGeometry && KeepStyleDoorWindows.HasDoor(prefab, style.material);
                bool doorless = prefab != null && !taggedDoor && !geometricDoor;
                activeLog?.Detail("building=" + (activeLog.Component(block)?.number ?? 0) + " cell=" + Cell(block) +
                    " doorless-row candidate=" + row + " shape=" + block.shape + " prefab=" + (prefab != null ? prefab.name : "<null>") +
                    " taggedDoor=" + taggedDoor + " geometricDoor=" + geometricDoor + " accepted=" + doorless);
                if (doorless) return row;
            }
            return -1;
        }

        private static List<int> GroundFloorRows(LotUnit lot, BlockData block, int preferred, bool forEntrance)
        {
            List<int> rows = new List<int>(4);
            LotTile tile = lot != null ? lot.GetTileAt(block.x, block.z) : default(LotTile);
            int first = 0;
            int last = 1;
            if (lot != null && lot.isHouse)
            {
                if (forEntrance)
                {
                    first = 4;
                    last = 5;
                }
                else
                {
                    first = 0;
                    last = 3;
                }
            }
            else if (lot != null && (lot.rci == RCI.C || lot.rci == RCI.I))
            {
                first = 0;
                last = 3;
            }
            else if (lot != null && lot.rci == RCI.S)
            {
                first = forEntrance && tile.buildingEntrance ? Set.ServiceEntranceSubSet : 0;
                last = first;
            }

            if (preferred >= first && preferred <= last) rows.Add(preferred);
            for (int row = first; row <= last; row++)
                if (row != preferred) rows.Add(row);
            return rows;
        }

        private static bool RowIsDoorless(Set style, int shape, int row, bool useGeometry)
        {
            GameObject prefab = style.GetSubSetOrNull(row, shape);
            if (prefab == null) return false;
            bool taggedDoor = GetDoorExtras(prefab).Exists(extras => extras.doors != null && extras.doors.Length > 0);
            return !taggedDoor &&
                (!useGeometry || !KeepStyleDoorWindows.HasDoor(prefab, style.material));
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
            float alignment = Vector3.Dot(direction, sides[0]);
            for (int i = 1; i < sides.Length; i++)
            {
                float current = Vector3.Dot(direction, sides[i]);
                if (current <= alignment) continue;
                alignment = current;
                best = i;
            }
            return best;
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

