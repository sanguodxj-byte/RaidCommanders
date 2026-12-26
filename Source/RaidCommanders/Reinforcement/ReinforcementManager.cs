using System.Collections.Generic;
using RaidCommanders.Core;
using RaidCommanders.Fortification;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI.Group;

namespace RaidCommanders.Reinforcement
{
    public class ReinforcementManager : IExposable
    {
        private const int MonitorIntervalTicks = 120;
        private const int PostWaveGraceTicks = 1200;

        [Unsaved]
        public CommanderFortData parentFort;

        private bool isActive;
        private Pawn commander;
        private Lord targetLord;
        private List<Pawn> trackedRaiders = new List<Pawn>();
        private int initialCount;
        private int currentWave;
        private int allocatedMaxWaves;
        private bool infiniteWaves;
        private RaidCommandMode commandMode = RaidCommandMode.Normal;
        private float firmRetreatThreshold = 0.78f;

        private int lastCheckTick = -1;
        private int plannedSpawnTick = -1;
        private int startWaitingTick = -1;
        private int lastWaveArrivalTick = -1;
        private bool isWaitingForArrival;
        private float originalRaidPoints;
        private bool hasCharged;

        public bool IsActive => isActive;
        public bool IsWaiting => isWaitingForArrival;
        public Pawn Commander => commander;
        public int CurrentWave => currentWave;

        public void Activate(
            Pawn cmd,
            Map map,
            Faction faction,
            Lord raidLord,
            List<Pawn> initialRaiders,
            float raidPoints,
            RaidCommandMode resolvedMode)
        {
            commander = cmd;
            targetLord = raidLord;
            commandMode = resolvedMode;
            firmRetreatThreshold = Rand.Range(0.70f, 0.85f);

            trackedRaiders = new List<Pawn>();
            if (initialRaiders != null)
            {
                for (int i = 0; i < initialRaiders.Count; i++)
                {
                    Pawn p = initialRaiders[i];
                    if (p != null && !p.Dead && !trackedRaiders.Contains(p))
                        trackedRaiders.Add(p);
                }
            }

            initialCount = trackedRaiders.Count;
            originalRaidPoints = raidPoints > 0f ? raidPoints : ComputeSquadPower(trackedRaiders);

            RaidCommandersSettings s = RaidCommandersMod.Settings;
            if (s != null && s.IsInfiniteWaves)
            {
                infiniteWaves = true;
                allocatedMaxWaves = int.MaxValue;
            }
            else
            {
                infiniteWaves = false;
                int minW = s != null ? Mathf.Clamp(s.minReinforcementWaves, 1, 10) : 1;
                int maxW = s != null ? Mathf.Clamp(s.maxReinforcementWaves, minW, 10) : 3;
                allocatedMaxWaves = Rand.RangeInclusive(minW, maxW);
            }

            currentWave = 0;
            isActive = true;
            isWaitingForArrival = false;
            hasCharged = false;
            plannedSpawnTick = -1;
            startWaitingTick = -1;
            lastWaveArrivalTick = GenTicks.TicksGame;
            lastCheckTick = GenTicks.TicksGame;
        }

        public void CancelPendingReinforcements()
        {
            isWaitingForArrival = false;
            plannedSpawnTick = -1;
            startWaitingTick = -1;
            isActive = false;
        }

        public void Tick()
        {
            if (!isActive)
                return;

            if (commander == null || commander.Dead || commander.Destroyed || !commander.Spawned || commander.IsPrisoner)
            {
                CancelPendingReinforcements();
                return;
            }

            // Downed commander cannot issue orders, call new reinforcements, or overrule retreats
            if (commander.Downed)
                return;

            int now = GenTicks.TicksGame;
            if (now - lastCheckTick < MonitorIntervalTicks)
                return;
            lastCheckTick = now;

            EnforceCommandModeDiscipline();

            if (!hasCharged && !isWaitingForArrival)
            {
                EvaluateBattleState(now);
            }

            if (isWaitingForArrival && plannedSpawnTick > 0 && now >= plannedSpawnTick)
            {
                ExecuteArrival();
            }
        }

        private void EnforceCommandModeDiscipline()
        {
            if (commander.InMentalState && commander.MentalStateDef != null &&
                commander.MentalStateDef.defName.IndexOf("Flee", System.StringComparison.OrdinalIgnoreCase) >= 0)
            {
                commander.mindState?.mentalStateHandler?.CurState?.RecoverFromState();
            }

            if (commandMode == RaidCommandMode.Normal)
                return;

            CasualtyReport report = BuildCasualtyReport();
            bool blockRetreat = commandMode == RaidCommandMode.FightToDeath
                || (commandMode == RaidCommandMode.Firm && report.CasualtyRatio < firmRetreatThreshold);

            if (!blockRetreat)
                return;

            Map map = commander.Map;
            Faction faction = commander.Faction;
            if (map?.lordManager == null || faction == null)
                return;

            List<Lord> lords = map.lordManager.lords;
            for (int i = lords.Count - 1; i >= 0; i--)
            {
                Lord lord = lords[i];
                if (lord == null || lord.faction != faction || lord.LordJob == null)
                    continue;

                string jobName = lord.LordJob.GetType().Name;
                bool isRetreating = jobName.IndexOf("Exit", System.StringComparison.OrdinalIgnoreCase) >= 0
                    || jobName.IndexOf("Flee", System.StringComparison.OrdinalIgnoreCase) >= 0;

                if (!isRetreating)
                    continue;

                List<Pawn> rally = new List<Pawn>();
                for (int p = 0; p < lord.ownedPawns.Count; p++)
                {
                    Pawn pawn = lord.ownedPawns[p];
                    if (pawn != null && !pawn.Dead && !pawn.Downed && pawn.Spawned)
                        rally.Add(pawn);
                }

                map.lordManager.RemoveLord(lord);
                if (rally.Count > 0)
                {
                    LordJob_AssaultColony assaultJob = new LordJob_AssaultColony(
                        faction,
                        canKidnap: false,
                        canTimeoutOrFlee: false,
                        sappers: false,
                        useAvoidGridSmart: true,
                        canSteal: false
                    );
                    RaidCommandersUtility.CreateInternalLord(faction, assaultJob, map, rally);
                    Messages.Message("RC_MsgCommanderRefusedRetreat".Translate(commander.LabelShort), commander, MessageTypeDefOf.NeutralEvent);
                }
            }
        }

        private void EvaluateBattleState(int now)
        {
            CasualtyReport report = BuildCasualtyReport();
            float threshold = RaidCommandersMod.Settings?.casualtyTriggerRatio ?? 0.30f;
            bool pastGrace = (now - lastWaveArrivalTick) >= PostWaveGraceTicks;

            bool heavyLosses = report.Baseline > 0 && report.CasualtyRatio >= threshold;
            bool wipedOut = report.Alive == 0 && pastGrace;

            if (!heavyLosses && !wipedOut)
                return;

            bool hasWavesLeft = infiniteWaves || currentWave < allocatedMaxWaves;
            if (hasWavesLeft)
            {
                TriggerCallForHelp();
            }
            else
            {
                ExecuteLastStandCharge();
            }
        }

        private CasualtyReport BuildCasualtyReport()
        {
            trackedRaiders.RemoveAll(p => p == null);

            int alive = 0;
            int downed = 0;
            int deadOrGone = 0;

            for (int i = 0; i < trackedRaiders.Count; i++)
            {
                Pawn p = trackedRaiders[i];
                if (p.Dead || p.Destroyed || !p.Spawned) deadOrGone++;
                else if (p.Downed) downed++;
                else alive++;
            }

            return new CasualtyReport(alive, downed, deadOrGone, initialCount);
        }

        private void TriggerCallForHelp()
        {
            RaidCommandersSettings s = RaidCommandersMod.Settings;
            bool immediate = (currentWave == 0 && (s == null || s.firstWaveImmediate));

            float minH = s?.minReinforcementDelayHours ?? 1f;
            float maxH = s?.maxReinforcementDelayHours ?? 6f;
            float delayHours = immediate ? 0f : (maxH > minH ? Rand.Range(minH, maxH) : minH);

            if (delayHours <= 0.01f)
            {
                ExecuteArrival();
                return;
            }

            isWaitingForArrival = true;
            startWaitingTick = GenTicks.TicksGame;
            int delayTicks = Mathf.Max(300, Mathf.RoundToInt(delayHours * GenDate.TicksPerHour));
            plannedSpawnTick = startWaitingTick + delayTicks;

            Find.LetterStack.ReceiveLetter(
                "RC_LetterReinforcementCalledTitle".Translate(),
                "RC_LetterReinforcementCalledDesc".Translate(
                    commander.LabelShort,
                    delayHours.ToString("0.0"),
                    currentWave + 1
                ),
                LetterDefOf.NeutralEvent,
                commander
            );
        }

        private void ExecuteArrival()
        {
            Map map = commander.Map;
            Faction faction = commander.Faction;
            if (map == null || faction == null)
            {
                isWaitingForArrival = false;
                return;
            }

            isWaitingForArrival = false;
            startWaitingTick = -1;
            plannedSpawnTick = -1;
            currentWave++;

            List<Pawn> newRaiders = ReinforcementSpawner.SpawnPlainReinforcements(
                map,
                faction,
                currentWave,
                originalRaidPoints
            );

            if (newRaiders.Count == 0)
                return;

            trackedRaiders.RemoveAll(p => p == null || p.Dead || p.Destroyed || !p.Spawned);
            trackedRaiders.AddRange(newRaiders);
            initialCount = trackedRaiders.Count;
            lastWaveArrivalTick = GenTicks.TicksGame;

            Find.LetterStack.ReceiveLetter(
                "RC_LetterReinforcementArrivedTitle".Translate(currentWave),
                "RC_LetterReinforcementArrivedDesc".Translate(
                    currentWave,
                    commander.LabelShort,
                    newRaiders.Count
                ),
                LetterDefOf.ThreatBig,
                newRaiders[0]
            );
        }

        private void ExecuteLastStandCharge()
        {
            hasCharged = true;
            Map map = commander.Map;
            Faction faction = commander.Faction;
            if (map == null || faction == null)
                return;

            List<Pawn> chargeSquad = new List<Pawn>();
            Lord oldLord = commander.GetLord();
            if (oldLord != null)
            {
                for (int i = 0; i < oldLord.ownedPawns.Count; i++)
                {
                    Pawn p = oldLord.ownedPawns[i];
                    if (p != null && !p.Dead && !p.Downed && p.Spawned)
                        chargeSquad.Add(p);
                }
                map.lordManager.RemoveLord(oldLord);
            }
            else if (!commander.Dead && !commander.Downed && commander.Spawned)
            {
                chargeSquad.Add(commander);
            }

            // Explicitly include all living guards from parentFort so they never get left behind
            HashSet<Lord> emptiedLords = new HashSet<Lord>();
            if (parentFort?.guards != null)
            {
                for (int i = 0; i < parentFort.guards.Count; i++)
                {
                    Pawn g = parentFort.guards[i];
                    if (g != null && !g.Dead && !g.Downed && g.Spawned && !chargeSquad.Contains(g))
                    {
                        Lord gl = g.GetLord();
                        if (gl != null)
                        {
                            gl.RemovePawn(g);
                            emptiedLords.Add(gl);
                        }
                        chargeSquad.Add(g);
                    }
                }
            }
            foreach (Lord el in emptiedLords)
            {
                if (el != null && (el.ownedPawns == null || el.ownedPawns.Count == 0) && map.lordManager != null && map.lordManager.lords.Contains(el))
                    map.lordManager.RemoveLord(el);
            }

            for (int i = 0; i < chargeSquad.Count; i++)
            {
                Pawn p = chargeSquad[i];
                p.jobs?.StopAll(false);
                p.mindState?.mentalStateHandler?.CurState?.RecoverFromState();
            }

            if (chargeSquad.Count > 0)
            {
                LordJob_AssaultColony chargeJob = new LordJob_AssaultColony(
                    faction,
                    canKidnap: false,
                    canTimeoutOrFlee: false,
                    sappers: false,
                    useAvoidGridSmart: true,
                    canSteal: false
                );
                RaidCommandersUtility.CreateInternalLord(faction, chargeJob, map, chargeSquad);
            }

            Messages.Message("RC_MsgCommanderChargeExhausted".Translate(commander.LabelShort), commander, MessageTypeDefOf.ThreatBig);
        }

        public float GetReinforcementProgress()
        {
            if (!isWaitingForArrival || plannedSpawnTick <= startWaitingTick)
                return 0f;

            return Mathf.Clamp01((float)(GenTicks.TicksGame - startWaitingTick) / (plannedSpawnTick - startWaitingTick));
        }

        private static float ComputeSquadPower(List<Pawn> pawns)
        {
            float sum = 0f;
            for (int i = 0; i < pawns.Count; i++)
            {
                if (pawns[i]?.kindDef != null)
                    sum += pawns[i].kindDef.combatPower;
            }
            return sum;
        }

        public void ExposeData()
        {
            Scribe_Values.Look(ref isActive, "isActive", false);
            Scribe_References.Look(ref commander, "commander");
            Scribe_References.Look(ref targetLord, "targetLord");
            Scribe_Collections.Look(ref trackedRaiders, "trackedRaiders", LookMode.Reference);
            Scribe_Values.Look(ref initialCount, "initialCount", 0);
            Scribe_Values.Look(ref currentWave, "currentWave", 0);
            Scribe_Values.Look(ref allocatedMaxWaves, "allocatedMaxWaves", 2);
            Scribe_Values.Look(ref infiniteWaves, "infiniteWaves", false);
            Scribe_Values.Look(ref commandMode, "commandMode", RaidCommandMode.Normal);
            Scribe_Values.Look(ref firmRetreatThreshold, "firmRetreatThreshold", 0.78f);
            Scribe_Values.Look(ref plannedSpawnTick, "plannedSpawnTick", -1);
            Scribe_Values.Look(ref startWaitingTick, "startWaitingTick", -1);
            Scribe_Values.Look(ref lastWaveArrivalTick, "lastWaveArrivalTick", -1);
            Scribe_Values.Look(ref isWaitingForArrival, "isWaitingForArrival", false);
            Scribe_Values.Look(ref originalRaidPoints, "originalRaidPoints", 0f);
            Scribe_Values.Look(ref hasCharged, "hasCharged", false);

            if (Scribe.mode == LoadSaveMode.PostLoadInit && trackedRaiders == null)
            {
                trackedRaiders = new List<Pawn>();
            }
        }
    }
}
