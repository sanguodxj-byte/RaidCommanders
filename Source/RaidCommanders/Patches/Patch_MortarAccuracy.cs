using HarmonyLib;
using RaidCommanders.Core;
using RaidCommanders.Units;
using RimWorld;
using Verse;

namespace RaidCommanders.Patches
{
    /// <summary>
    /// Tracks whether the currently executing Verb_LaunchProjectile.TryCastShot belongs to a
    /// hostile overhead artillery weapon firing near an active Scout target mark.
    /// </summary>
    [HarmonyPatch(typeof(Verb_LaunchProjectile), "TryCastShot")]
    public static class Patch_VerbLaunchProjectile_ScoutGuidance
    {
        [System.ThreadStatic]
        internal static bool CurrentShotIsScoutGuided;

        public static void Prefix(Verb_LaunchProjectile __instance, ref LocalTargetInfo ___currentTarget)
        {
            CurrentShotIsScoutGuided = false;

            if (RaidCommandersMod.Settings == null || !RaidCommandersMod.Settings.enableMod || !RaidCommandersMod.Settings.enableTacticalAI)
                return;

            if (__instance?.verbProps == null || __instance.verbProps.ForcedMissRadius <= 0.5f)
                return;

            Thing caster = __instance.caster;
            Faction faction = caster?.Faction;
            Map map = caster?.Map;
            if (faction == null || faction.IsPlayer || map == null || !faction.HostileTo(Faction.OfPlayer))
                return;

            ThingDef projDef = __instance.Projectile ?? __instance.verbProps.defaultProjectile;
            if (projDef?.projectile?.flyOverhead != true)
                return;

            CommanderTacticalSystem sys = Current.Game?.GetComponent<CommanderTacticalSystem>();
            if (sys == null)
                return;

            if (sys.TryGetMarkedTargetPos(map, faction, out IntVec3 markedPos) && markedPos.InBounds(map))
            {
                float dist = caster.Position.DistanceTo(markedPos);
                if (dist >= __instance.verbProps.minRange && dist <= __instance.EffectiveRange)
                {
                    ___currentTarget = new LocalTargetInfo(markedPos);
                    CurrentShotIsScoutGuided = true;
                }
                else
                {
                    IntVec3 targetCell = __instance.CurrentTarget.Cell;
                    if (targetCell.IsValid && targetCell.DistanceTo(markedPos) <= 12f)
                        CurrentShotIsScoutGuided = true;
                }
            }
        }

        public static void Finalizer()
        {
            CurrentShotIsScoutGuided = false;
        }
    }

    /// <summary>
    /// Reduces forced miss radius ONLY for hostile overhead mortar shots guided by an active
    /// Scout mark near the target cell (leaves player mortars and non-mortar AoE verbs untouched).
    /// </summary>
    [HarmonyPatch(typeof(VerbUtility), nameof(VerbUtility.CalculateAdjustedForcedMiss))]
    public static class Patch_MortarAccuracy
    {
        public static void Postfix(float forcedMiss, IntVec3 vector, ref float __result)
        {
            if (forcedMiss <= 0f || __result <= 0.5f)
                return;

            if (!Patch_VerbLaunchProjectile_ScoutGuidance.CurrentShotIsScoutGuided)
                return;

            __result *= 0.25f;
        }
    }
}
