using System;
using HarmonyLib;
using UnityEngine;

namespace KeepStyle
{
    [HarmonyPatch(typeof(VPIGCatalog), "Build")]
    internal static class KeepStyleDoorCatalogPatch
    {
        private static void Postfix(VPIGCatalog __result, Assets assets)
        {
            try
            {
                KeepStyleDoorWindows.ClearDetectionCache();
                int before = KeepStyleDoorSoup.Vertices(__result).Count;
                LotDoorAccessPatch.PrepareDoorGeometry(__result, assets);
                int after = KeepStyleDoorSoup.Vertices(__result).Count;
                LotDoorAccessPatch.WriteDoorLog("catalog vertices before=" + before + " after=" + after +
                    " added=" + (after - before) + " bytes=" + ((long)after * 48));
            }
            catch (Exception exception)
            {
                LotDoorAccessPatch.WriteDoorLog("catalog preparation failed: " + exception);
            }
        }
    }

    [HarmonyPatch(typeof(VPIGCatalog), "Build")]
    internal static class KeepStyleDoorCatalogMeasurePatch
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(VPIGCatalog __result)
        {
            int vertices = KeepStyleDoorSoup.Vertices(__result).Count;
            LotDoorAccessPatch.WriteDoorLog("catalog final vertices=" + vertices + " bytes=" + ((long)vertices * 48));
        }
    }

    [HarmonyPatch(typeof(VPIGPropManager), nameof(VPIGPropManager.Register), new Type[]
    {
        typeof(object), typeof(GameObject), typeof(Matrix4x4), typeof(int)
    })]
    internal static class KeepStylePlacedPropNamePatch
    {
        private static bool Prepare()
        {
            var target = AccessTools.Method(typeof(VPIGPropManager), nameof(VPIGPropManager.Register), new Type[]
            {
                typeof(object), typeof(GameObject), typeof(Matrix4x4), typeof(int)
            });
            LotDoorAccessPatch.WriteDoorLog("placed-prop hook target=" + (target != null ? target.ToString() : "missing"));
            return target != null;
        }

        private static void Postfix(object owner, GameObject prefab, Matrix4x4 matrix)
        {
            try { LotDoorAccessPatch.LogPlacedLotProp(owner, prefab, matrix); }
            catch (Exception exception) { LotDoorAccessPatch.WriteDoorLog("placed prop name diagnostic failed: " + exception.GetType().Name); }
        }
    }
}
