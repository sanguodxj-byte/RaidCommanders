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

                // Prevent re-intercepting if this faction already has an active or pending commander on this map
                if (RaidCommandersUtility.HasActiveCommanderOnMap(map, faction))
                    return;

                FortificationMapComponent comp = map.GetComponent<FortificationMapComponent>();
                if (comp == null || comp.HasPendingOrActiveRaidForFaction(faction))
                    return;

                // Gather starting pawns if already attached; if pawns are added right after MakeNewLord,
                // FortificationMapComponent will resolve them from targetLord.ownedPawns on the next tick.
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

                comp.RegisterPendingRaid(faction, __result, raiders, isSiege, isBreach);
                RaidCommandersUtility.DebugLog($"Registered raid candidate: job={jobTypeName}, initialCount={raiders.Count}, siege={isSiege}, breach={isBreach}.");
            }
            catch (Exception ex)
            {
                Log.Error($"[RaidCommanders] Error in Patch_LordMaker_MakeNewLord: {ex}");
            }
        }
    }
}
