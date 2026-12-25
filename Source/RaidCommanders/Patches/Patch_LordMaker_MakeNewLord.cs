using System;
using System.Collections.Generic;
using HarmonyLib;
using RaidCommanders.Core;
using RaidCommanders.Fortification;
using RaidCommanders.Reinforcement;
using RimWorld;
using Verse;
using Verse.AI.Group;

namespace RaidCommanders.Patches
{
    /// <summary>
    /// Captures exact IncidentParms (real raid points and raidArrivalMode) during
    /// IncidentWorker_Raid.TryExecuteWorker so threshold matching is 100% accurate
    /// regardless of strategy pointsFactor (e.g. Siege/Breach/Sapper) and drop-pod raids
    /// are cleanly excluded without misclassifying multi-group walk-in raids.
    /// </summary>
    [HarmonyPatch(typeof(IncidentWorker_Raid), "TryExecuteWorker")]
    public static class Patch_IncidentWorkerRaid_Context
    {
        [ThreadStatic]
        public static IncidentParms CurrentRaidParms;

        public static void Prefix(IncidentParms parms)
        {
            CurrentRaidParms = parms;
        }

        public static void Finalizer()
        {
            CurrentRaidParms = null;
        }
    }

    [HarmonyPatch(typeof(LordMaker), nameof(LordMaker.MakeNewLord))]
    public static class Patch_LordMaker_MakeNewLord
    {
        public static void Postfix(Faction faction, LordJob lordJob, Map map, IEnumerable<Pawn> startingPawns, Lord __result)
        {
            try
            {
                if (RaidCommandersUtility.IsInternalLordCreation || ReinforcementSpawner.IsSpawningReinforcement)
                    return;

                if (RaidCommandersMod.Settings == null || !RaidCommandersMod.Settings.enableMod)
                    return;

                if (__result == null || map == null || lordJob == null)
                    return;

                if (!RaidCommandersUtility.IsEligibleHostileIndustrialHumanFaction(faction))
                    return;

                string jobTypeName = lordJob.GetType().Name;
                if (!RaidCommandersUtility.IsSupportedVanillaRaidJob(jobTypeName, out bool isSiege, out bool isBreach))
                    return;

                // Exclude drop-pod raids accurately using IncidentParms.raidArrivalMode
                IncidentParms parms = Patch_IncidentWorkerRaid_Context.CurrentRaidParms;
                float raidPoints = 0f;
                if (parms != null && (parms.faction == null || parms.faction == faction))
                {
                    raidPoints = parms.points;
                    if (!isSiege && IsDropPodArrivalMode(parms.raidArrivalMode))
                    {
                        RaidCommandersUtility.DebugLog($"Skipped drop-pod raid (mode={parms.raidArrivalMode?.defName}).");
                        return;
                    }
                }

                // Per-faction uniqueness: each faction may have at most 1 Commander on the map,
                // while different hostile factions can each have their own Commander simultaneously.
                if (RaidCommandersUtility.HasActiveCommanderOnMap(map, faction))
                    return;

                FortificationMapComponent comp = map.GetComponent<FortificationMapComponent>();
                if (comp == null || comp.HasPendingOrActiveCommanderForFaction(faction))
                    return;

                List<Pawn> raiders = new List<Pawn>();
                if (__result.ownedPawns != null)
                {
                    for (int i = 0; i < __result.ownedPawns.Count; i++)
                    {
                        Pawn p = __result.ownedPawns[i];
                        if (p != null && !p.Dead && p.RaceProps?.Humanlike == true)
                        {
                            raiders.Add(p);
                        }
                    }
                }

                comp.RegisterPendingRaid(faction, __result, raiders, raidPoints, isSiege, isBreach);
                RaidCommandersUtility.DebugLog($"Registered raid candidate: faction={faction.Name}, job={jobTypeName}, parmsPts={raidPoints:F0}, initialCount={raiders.Count}, siege={isSiege}, breach={isBreach}.");
            }
            catch (Exception ex)
            {
                Log.Error($"[RaidCommanders] Error in Patch_LordMaker_MakeNewLord: {ex}");
            }
        }

        private static bool IsDropPodArrivalMode(PawnsArrivalModeDef mode)
        {
            if (mode == null)
                return false;

            string name = mode.defName;
            if (string.IsNullOrEmpty(name))
                return false;

            return name.IndexOf("Drop", StringComparison.OrdinalIgnoreCase) >= 0;
        }
    }
}
