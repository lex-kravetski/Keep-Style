using System;
using HarmonyLib;

namespace KeepStyle
{
    [HarmonyPatch(typeof(VPIGCatalog), "Build")]
    internal static class KeepStyleDoorCatalogPatch
    {
        private static void Postfix(VPIGCatalog __result, Assets assets)
        {
            try
            {
                int before = KeepStyleDoorSoup.Vertices(__result).Count;
                KeepStyleDoorWindows.Prepare(__result, assets);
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
}
