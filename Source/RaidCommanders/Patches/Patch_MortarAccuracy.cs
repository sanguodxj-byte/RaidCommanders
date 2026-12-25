using HarmonyLib;
using RaidCommanders.Core;
using RaidCommanders.Units;
using RimWorld;
using Verse;

namespace RaidCommanders.Patches
{
    /// <summary>
    /// When a Siege Scout has marked a high-value target (prioritizing turrets),
    /// hostile mortars firing near that target receive greatly reduced forced miss radius.
    /// </summary>
    [HarmonyPatch(typeof(VerbUtility), nameof(VerbUtility.CalculateAdjustedForcedMiss))]
    public static class Patch_MortarAccuracy
    {
        public static void Postfix(float forcedMiss, IntVec3 vector, ref float __result)
        {
            if (forcedMiss <= 0f || __result <= 0.5f)
                return;

            if (RaidCommandersMod.Settings == null || !RaidCommandersMod.Settings.enableMod || !RaidCommandersMod.Settings.enableTacticalAI)
                return;

            // Only apply precision correction when a live scout mark exists on the current map
            CommanderTacticalSystem sys = Current.Game?.GetComponent<CommanderTacticalSystem>();
            if (sys == null)
                return;

            Map map = Find.CurrentMap;
            if (map == null)
                return;

            // Check if any hostile faction currently has an active scout target mark on this map
            foreach (Faction faction in Find.FactionManager.AllFactionsListForReading)
            {
                if (faction != null && faction.HostileTo(Faction.OfPlayer) && sys.TryGetMarkedTargetPos(map, faction, out _))
                {
                    __result *= 0.25f;
                    return;
                }
            }
        }
    }
}
