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
    [HarmonyPatch(typeof(LordMaker), nameof(LordMaker.MakeNewLord))]
    public static class Patch_LordMaker_MakeNewLord
    {
        public static void Postfix(Faction faction, LordJob lordJob, Map map, IEnumerable<Pawn> startingPawns, Lord __result)
        {
            try
            {
                if (ReinforcementSpawner.IsSpawningReinforcement)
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

                List<Pawn> raiders = new List<Pawn>();
                float actualPoints = 0f;
                if (__result.ownedPawns != null)
                {
                    for (int i = 0; i < __result.ownedPawns.Count; i++)
                    {
                        Pawn p = __result.ownedPawns[i];
                        if (p != null && !p.Dead && p.RaceProps?.Humanlike == true)
                        {
                            raiders.Add(p);
                            if (p.kindDef != null)
                                actualPoints += p.kindDef.combatPower;
                        }
                    }
                }

                if (raiders.Count < 2)
                    return;

                float threshold = RaidCommandersMod.Settings.commanderSpawnPoints;
                if (actualPoints < threshold * 0.95f)
                    return;

                if (RaidCommandersUtility.HasActiveCommanderOnMap(map, faction))
                    return;

                FortificationMapComponent comp = map.GetComponent<FortificationMapComponent>();
                if (comp == null || comp.HasPendingRaidForFaction(faction))
                    return;

                comp.RegisterPendingRaid(faction, __result, raiders, actualPoints, isSiege, isBreach);
                RaidCommandersUtility.DebugLog($"Queued raid promotion: job={jobTypeName}, count={raiders.Count}, pts={actualPoints:F0}, siege={isSiege}, breach={isBreach}.");
            }
            catch (Exception ex)
            {
                Log.Error($"[RaidCommanders] Error in Patch_LordMaker_MakeNewLord: {ex}");
            }
        }
    }
}
