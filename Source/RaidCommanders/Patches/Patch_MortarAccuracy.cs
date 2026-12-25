using System;
using HarmonyLib;
using RaidCommanders.Core;
using RaidCommanders.Units;
using RimWorld;
using Verse;

namespace RaidCommanders.Patches
{
    /// <summary>
    /// Tracks the exact mortar caster faction and map during Verb_LaunchProjectile.TryCastShot
    /// so that ONLY hostile Siege mortars belonging to a Scout's faction receive precision
    /// accuracy correction (never player mortars or unrelated factions).
    /// </summary>
    [HarmonyPatch(typeof(Verb_LaunchProjectile), "TryCastShot")]
    public static class Patch_VerbLaunchProjectile_Context
    {
        [ThreadStatic]
        public static bool ActiveScoutCorrection;

        public static void Prefix(Verb_LaunchProjectile __instance, ref LocalTargetInfo ___currentTarget)
        {
            ActiveScoutCorrection = false;

            if (RaidCommandersMod.Settings == null || !RaidCommandersMod.Settings.enableMod || !RaidCommandersMod.Settings.enableTacticalAI)
                return;

            if (__instance?.verbProps == null || __instance.verbProps.ForcedMissRadius <= 0.5f)
                return;

            Thing caster = __instance.caster;
            Faction faction = caster?.Faction;
            Map map = caster?.Map;
            if (faction == null || faction.IsPlayer || map == null || !faction.HostileTo(Faction.OfPlayer))
                return;

            CommanderTacticalSystem sys = Current.Game?.GetComponent<CommanderTacticalSystem>();
            if (sys == null)
                return;

            if (sys.TryGetMarkedTargetPos(map, faction, out IntVec3 markedPos))
            {
                ActiveScoutCorrection = true;

                // Redirect mortar aim onto the Scout's marked high-value target if within mortar range
                float dist = caster.Position.DistanceTo(markedPos);
                if (dist >= __instance.verbProps.minRange && dist <= __instance.verbProps.range)
                {
                    ___currentTarget = new LocalTargetInfo(markedPos);
                }
            }
        }

        public static void Finalizer()
        {
            ActiveScoutCorrection = false;
        }
    }

    [HarmonyPatch(typeof(VerbUtility), nameof(VerbUtility.CalculateAdjustedForcedMiss))]
    public static class Patch_MortarAccuracy
    {
        public static void Postfix(float forcedMiss, IntVec3 vector, ref float __result)
        {
            if (Patch_VerbLaunchProjectile_Context.ActiveScoutCorrection && forcedMiss > 0f && __result > 0.5f)
            {
                __result *= 0.25f;
            }
        }
    }
}
