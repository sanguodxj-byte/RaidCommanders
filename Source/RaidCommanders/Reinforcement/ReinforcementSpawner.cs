using System.Collections.Generic;
using RaidCommanders.Core;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI.Group;

namespace RaidCommanders.Reinforcement
{
    public static class ReinforcementSpawner
    {
        private const float MinReinforcementPoints = 220f;

        /// <summary>
        /// Re-entrancy guard ensuring reinforcement waves are plain normal raids
        /// with NO Commanders or Special Units.
        /// </summary>
        public static bool IsSpawningReinforcement { get; private set; }

        public static List<Pawn> SpawnPlainReinforcements(Map map, Faction faction, int waveNumber, float originalRaidPoints)
        {
            List<Pawn> spawned = new List<Pawn>();
            if (map == null || faction == null)
                return spawned;

            float minRatio = RaidCommandersMod.Settings?.minReinforcementPointsRatio ?? 0.40f;
            float maxRatio = RaidCommandersMod.Settings?.maxReinforcementPointsRatio ?? 0.40f;
            float ratio = maxRatio > minRatio ? Rand.Range(minRatio, maxRatio) : minRatio;
            float wavePoints = Mathf.Max(MinReinforcementPoints, originalRaidPoints * ratio);

            IncidentParms parms = new IncidentParms
            {
                target = map,
                faction = faction,
                points = wavePoints,
                raidArrivalMode = PawnsArrivalModeDefOf.EdgeWalkIn
            };

            PawnGroupMakerParms groupParms = IncidentParmsUtility.GetDefaultPawnGroupMakerParms(
                PawnGroupKindDefOf.Combat,
                parms,
                ensureCanGenerateAtLeastOnePawn: true
            );
            groupParms.points = wavePoints;

            List<Pawn> generated = new List<Pawn>(PawnGroupMakerUtility.GeneratePawns(groupParms, warnOnZeroResults: true));
            if (generated.Count == 0)
                return spawned;

            if (!TryFindEntryCell(map, out IntVec3 entryCell))
                return spawned;

            try
            {
                IsSpawningReinforcement = true;

                LordJob_AssaultColony assaultJob = new LordJob_AssaultColony(
                    faction,
                    canKidnap: true,
                    canTimeoutOrFlee: true,
                    sappers: false,
                    useAvoidGridSmart: true,
                    canSteal: false
                );
                Lord assaultLord = LordMaker.MakeNewLord(faction, assaultJob, map);

                for (int i = 0; i < generated.Count; i++)
                {
                    Pawn p = generated[i];
                    if (p == null)
                        continue;

                    IntVec3 spawnLoc = CellFinder.RandomClosewalkCellNear(entryCell, map, 6);
                    Rot4 rot = Rot4.FromAngleFlat((map.Center - spawnLoc).AngleFlat);
                    GenSpawn.Spawn(p, spawnLoc, map, rot);
                    assaultLord.AddPawn(p);
                    spawned.Add(p);
                }
            }
            finally
            {
                IsSpawningReinforcement = false;
            }

            RaidCommandersUtility.DebugLog($"Plain reinforcement wave {waveNumber}: {spawned.Count} pawns ({wavePoints:F0} pts, {ratio * 100f:F0}%).");
            return spawned;
        }

        private static bool TryFindEntryCell(Map map, out IntVec3 entryCell)
        {
            if (RCellFinder.TryFindRandomPawnEntryCell(out entryCell, map, CellFinder.EdgeRoadChance_Hostile))
                return true;

            return CellFinder.TryFindRandomEdgeCellWith(
                c => c.Standable(map) && map.reachability.CanReachColony(c),
                map,
                CellFinder.EdgeRoadChance_Hostile,
                out entryCell
            );
        }
    }
}
