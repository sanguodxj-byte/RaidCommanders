using HarmonyLib;
using RaidCommanders.Core;
using RaidCommanders.Units;
using RimWorld;
using Verse;

namespace RaidCommanders.Patches
{
    /// <summary>
    /// Records breached player wall coordinates so nearby raiders can prioritize
    /// pushing through engineer-opened gaps instead of bunching up on intact walls.
    /// </summary>
    [HarmonyPatch(typeof(Building), nameof(Building.Destroy))]
    public static class Patch_Building_Destroy
    {
        public static void Prefix(Building __instance, DestroyMode mode)
        {
            if (mode != DestroyMode.KillFinalize)
                return;

            if (RaidCommandersMod.Settings == null || !RaidCommandersMod.Settings.enableMod || !RaidCommandersMod.Settings.enableTacticalAI)
                return;

            if (__instance == null || !__instance.Spawned || __instance.Map == null)
                return;

            if (__instance.Faction != Faction.OfPlayer)
                return;

            if (__instance.def == null || __instance.def.Fillage != FillCategory.Full)
                return;

            Current.Game?.GetComponent<CommanderTacticalSystem>()?.RecordBreachPoint(__instance.Map, __instance.Position);
        }
    }
}
