using System.Collections.Generic;
using RaidCommanders.Core;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace RaidCommanders.Units
{
    public class MedicRescueState : IExposable
    {
        public Pawn medic;
        public Pawn target;
        public int rescueStartTick = -1;
        public int rescuesSinceCooldown;
        public int cooldownUntilTick = -1;
        public int lastCoverSeekTick = -1;

        public void ExposeData()
        {
            Scribe_References.Look(ref medic, "medic");
            Scribe_References.Look(ref target, "target");
            Scribe_Values.Look(ref rescueStartTick, "rescueStartTick", -1);
            Scribe_Values.Look(ref rescuesSinceCooldown, "rescuesSinceCooldown", 0);
            Scribe_Values.Look(ref cooldownUntilTick, "cooldownUntilTick", -1);
            Scribe_Values.Look(ref lastCoverSeekTick, "lastCoverSeekTick", -1);
        }
    }

    public class ScoutMarkData : IExposable
    {
        public Pawn scout;
        public Faction faction;
        public Thing markedTarget;
        public int lastMarkTick = -1;

        public void ExposeData()
        {
            Scribe_References.Look(ref scout, "scout");
            Scribe_References.Look(ref faction, "faction");
            Scribe_References.Look(ref markedTarget, "markedTarget");
            Scribe_Values.Look(ref lastMarkTick, "lastMarkTick", -1);
        }
    }

    public class BreachPointData : IExposable
    {
        public Map map;
        public IntVec3 cell;
        public int createdTick;

        public void ExposeData()
        {
            Scribe_References.Look(ref map, "map");
            Scribe_Values.Look(ref cell, "cell");
            Scribe_Values.Look(ref createdTick, "createdTick", -1);
        }
    }

    /// <summary>
    /// Throttled tactical AI controller:
    /// - Commander auto melee/ranged weapon switching
    /// - Medic 5s locked-channel full-restore rescue (5 rescues -> 60s cooldown) + non-jitter cover seeking
    /// - Sniper multi-threat kiting (<50% range, stops near map edge) + no stutter-stepping
    /// - Scout forward deployment & turret-priority target marking for Siege mortars
    /// - Raider cover/spread de-clumping & breach-gap routing
    /// </summary>
    public class CommanderTacticalSystem : GameComponent
    {
        private const int TacticalTickInterval = 60;
        private const int CrowdSpreadInterval = 180;
        private const int MedicRescueDurationTicks = 300;   // 5 seconds at 1x
        private const int MedicRescuesPerCycle = 5;
        private const int MedicCooldownTicks = 3600;        // 1 minute at 1x
        private const float MedicSearchRadius = 35f;
        private const float CommanderMeleeSwitchDist = 2.6f;
        private const float CommanderRangedSwitchDist = 4.5f;
        private const int SniperEdgeMargin = 8;
        private const int BreachMemoryTicks = 7500;

        private List<MedicRescueState> medicStates = new List<MedicRescueState>();
        private List<ScoutMarkData> scoutMarks = new List<ScoutMarkData>();
        private List<BreachPointData> breachPoints = new List<BreachPointData>();

        public CommanderTacticalSystem(Game game) : base()
        {
        }

        public void RecordBreachPoint(Map map, IntVec3 cell)
        {
            if (map == null || !cell.IsValid)
                return;

            // Only record if there is at least one active hostile commander/engineer on this map
            bool hasHostileEngineers = false;
            IReadOnlyList<Pawn> pawns = map.mapPawns.AllPawnsSpawned;
            for (int i = 0; i < pawns.Count; i++)
            {
                Pawn p = pawns[i];
                if (p != null && !p.Dead && p.Faction != null && p.Faction.HostileTo(Faction.OfPlayer) &&
                    (RaidCommandersUtility.IsEngineer(p) || RaidCommandersUtility.IsCommander(p)))
                {
                    hasHostileEngineers = true;
                    break;
                }
            }

            if (!hasHostileEngineers)
                return;

            int now = GenTicks.TicksGame;
            for (int i = 0; i < breachPoints.Count; i++)
            {
                if (breachPoints[i].map == map && breachPoints[i].cell.DistanceTo(cell) <= 4f)
                {
                    breachPoints[i].createdTick = now;
                    return;
                }
            }

            breachPoints.Add(new BreachPointData { map = map, cell = cell, createdTick = now });
        }

        public bool TryGetMarkedTargetPos(Map map, Faction faction, out IntVec3 targetPos)
        {
            targetPos = IntVec3.Invalid;
            if (map == null || faction == null || scoutMarks == null)
                return false;

            int now = GenTicks.TicksGame;
            for (int i = 0; i < scoutMarks.Count; i++)
            {
                ScoutMarkData m = scoutMarks[i];
                if (m == null || m.faction != faction || m.scout == null || m.scout.Dead || m.scout.Downed || m.scout.Map != map)
                    continue;

                if (m.markedTarget != null && !m.markedTarget.Destroyed && m.markedTarget.Spawned && m.markedTarget.Map == map && (now - m.lastMarkTick) <= 1800)
                {
                    targetPos = m.markedTarget.Position;
                    return true;
                }
            }

            return false;
        }

        public override void GameComponentTick()
        {
            if (RaidCommandersMod.Settings == null || !RaidCommandersMod.Settings.enableMod || !RaidCommandersMod.Settings.enableTacticalAI)
                return;

            int now = GenTicks.TicksGame;
            if (now % TacticalTickInterval != 0)
                return;

            PruneStaleStates(now);

            List<Map> maps = Find.Maps;
            if (maps == null)
                return;

            bool runSpreadCheck = (now % CrowdSpreadInterval == 0);

            for (int m = 0; m < maps.Count; m++)
            {
                Map map = maps[m];
                if (map?.mapPawns == null)
                    continue;

                IReadOnlyList<Pawn> pawns = map.mapPawns.AllPawnsSpawned;
                for (int i = 0; i < pawns.Count; i++)
                {
                    Pawn p = pawns[i];
                    if (p == null || p.Dead || p.Downed || p.Faction == null || p.Faction.IsPlayer || !p.Faction.HostileTo(Faction.OfPlayer))
                        continue;

                    if (p.RaceProps?.Humanlike != true)
                        continue;

                    if (RaidCommandersUtility.IsCommander(p))
                    {
                        UpdateCommanderWeaponSwap(p, pawns);
                    }
                    else if (RaidCommandersUtility.IsMedic(p))
                    {
                        UpdateMedicAI(p, pawns, now);
                    }
                    else if (RaidCommandersUtility.IsSniper(p))
                    {
                        UpdateSniperKiting(p, pawns);
                    }
                    else if (RaidCommandersUtility.IsScout(p))
                    {
                        UpdateScoutSpotting(p, now);
                    }
                    else if (runSpreadCheck && !RaidCommandersUtility.HasAnySpecialRole(p))
                    {
                        UpdateRaiderSpreadAndBreachRouting(p, pawns, map);
                    }
                }
            }
        }

        private static void UpdateCommanderWeaponSwap(Pawn commander, IReadOnlyList<Pawn> mapPawns)
        {
            if (commander.equipment == null || commander.inventory?.innerContainer == null)
                return;

            float nearestEnemySq = float.MaxValue;
            IntVec3 pos = commander.Position;

            for (int i = 0; i < mapPawns.Count; i++)
            {
                Pawn other = mapPawns[i];
                if (other == null || other.Dead || other.Downed || !other.HostileTo(commander))
                    continue;

                float dSq = (other.Position - pos).LengthHorizontalSquared;
                if (dSq < nearestEnemySq)
                    nearestEnemySq = dSq;
            }

            ThingWithComps primary = commander.equipment.Primary;
            bool holdingMelee = primary != null && primary.def != null && primary.def.IsMeleeWeapon;

            if (nearestEnemySq <= CommanderMeleeSwitchDist * CommanderMeleeSwitchDist && !holdingMelee)
            {
                SwapPrimaryWithInventoryWeapon(commander, wantMelee: true);
            }
            else if (nearestEnemySq >= CommanderRangedSwitchDist * CommanderRangedSwitchDist && holdingMelee)
            {
                SwapPrimaryWithInventoryWeapon(commander, wantMelee: false);
            }
        }

        private static void SwapPrimaryWithInventoryWeapon(Pawn pawn, bool wantMelee)
        {
            ThingWithComps replacement = null;
            ThingOwner<Thing> inv = pawn.inventory.innerContainer;
            for (int i = 0; i < inv.Count; i++)
            {
                if (inv[i] is ThingWithComps twc && twc.def != null && twc.def.IsWeapon)
                {
                    if ((wantMelee && twc.def.IsMeleeWeapon) || (!wantMelee && twc.def.IsRangedWeapon))
                    {
                        replacement = twc;
                        break;
                    }
                }
            }

            if (replacement == null)
                return;

            ThingWithComps oldPrimary = pawn.equipment.Primary;
            inv.Remove(replacement);
            if (oldPrimary != null)
            {
                pawn.equipment.Remove(oldPrimary);
                inv.TryAdd(oldPrimary);
            }

            pawn.equipment.AddEquipment(replacement);
        }

        private void UpdateMedicAI(Pawn medic, IReadOnlyList<Pawn> mapPawns, int now)
        {
            MedicRescueState state = GetOrCreateMedicState(medic);

            // Cooldown active: seek cover safely without jitter
            if (state.cooldownUntilTick > now)
            {
                state.target = null;
                state.rescueStartTick = -1;
                SeekCoverIfExposed(medic, state, now);
                return;
            }

            // Validate current patient
            if (state.target != null && (state.target.Dead || state.target.Destroyed || !state.target.Spawned || state.target.Map != medic.Map || !NeedsRescue(state.target)))
            {
                state.target = null;
                state.rescueStartTick = -1;
            }

            if (state.target == null)
            {
                state.target = FindNearestAllyNeedingRescue(medic, mapPawns);
                state.rescueStartTick = -1;
            }

            if (state.target == null)
            {
                SeekCoverIfExposed(medic, state, now);
                return;
            }

            float distSq = (medic.Position - state.target.Position).LengthHorizontalSquared;
            if (distSq <= 4.5f)
            {
                if (state.rescueStartTick < 0)
                {
                    state.rescueStartTick = now;
                }

                // Keep medic locked in place channeling the 5s rescue instead of letting ThinkTree walk away
                if (medic.CurJobDef != JobDefOf.Wait)
                {
                    Job waitJob = JobMaker.MakeJob(JobDefOf.Wait, 90);
                    waitJob.checkOverrideOnExpire = false;
                    medic.jobs?.TryTakeOrderedJob(waitJob, JobTag.Misc);
                }

                FleckMaker.ThrowMetaIcon(state.target.Position, medic.Map, FleckDefOf.HealingCross);

                if (now - state.rescueStartTick >= MedicRescueDurationTicks)
                {
                    FullyRestorePawn(state.target);
                    state.rescuesSinceCooldown++;
                    state.target = null;
                    state.rescueStartTick = -1;

                    if (state.rescuesSinceCooldown >= MedicRescuesPerCycle)
                    {
                        state.rescuesSinceCooldown = 0;
                        state.cooldownUntilTick = now + MedicCooldownTicks;
                    }
                }
            }
            else
            {
                state.rescueStartTick = -1;
                bool alreadyHeadingToPatient = medic.CurJobDef == JobDefOf.Goto
                    && medic.CurJob != null
                    && medic.CurJob.targetA.Cell.DistanceTo(state.target.Position) <= 2.5f;

                if (!alreadyHeadingToPatient && medic.CanReach(state.target, PathEndMode.Touch, Danger.Deadly))
                {
                    Job gotoJob = JobMaker.MakeJob(JobDefOf.Goto, state.target.Position);
                    gotoJob.locomotionUrgency = LocomotionUrgency.Sprint;
                    gotoJob.expiryInterval = 240;
                    medic.jobs?.TryTakeOrderedJob(gotoJob, JobTag.Misc);
                }
            }
        }

        private static bool NeedsRescue(Pawn ally)
        {
            if (ally == null || ally.Dead || ally.Destroyed || !ally.Spawned)
                return false;

            if (ally.Downed)
                return true;

            List<Hediff> hediffs = ally.health?.hediffSet?.hediffs;
            if (hediffs == null)
                return false;

            for (int i = 0; i < hediffs.Count; i++)
            {
                if (hediffs[i] is Hediff_Injury inj && (inj.Bleeding || inj.Severity >= 6f))
                    return true;
            }

            return false;
        }

        private static Pawn FindNearestAllyNeedingRescue(Pawn medic, IReadOnlyList<Pawn> mapPawns)
        {
            Pawn bestDowned = null;
            float bestDownedSq = MedicSearchRadius * MedicSearchRadius;
            Pawn bestInjured = null;
            float bestInjuredSq = MedicSearchRadius * MedicSearchRadius;

            IntVec3 pos = medic.Position;
            for (int i = 0; i < mapPawns.Count; i++)
            {
                Pawn ally = mapPawns[i];
                if (ally == null || ally == medic || ally.Dead || ally.Faction != medic.Faction || ally.RaceProps?.Humanlike != true)
                    continue;

                if (!NeedsRescue(ally))
                    continue;

                float dSq = (ally.Position - pos).LengthHorizontalSquared;
                if (ally.Downed)
                {
                    if (dSq < bestDownedSq)
                    {
                        bestDownedSq = dSq;
                        bestDowned = ally;
                    }
                }
                else if (dSq < bestInjuredSq)
                {
                    bestInjuredSq = dSq;
                    bestInjured = ally;
                }
            }

            return bestDowned ?? bestInjured;
        }

        private static void FullyRestorePawn(Pawn target)
        {
            if (target?.health?.hediffSet == null)
                return;

            List<Hediff> toRemove = new List<Hediff>();
            List<Hediff> hediffs = target.health.hediffSet.hediffs;
            for (int i = 0; i < hediffs.Count; i++)
            {
                Hediff h = hediffs[i];
                if (h is Hediff_Injury || h.def == HediffDefOf.BloodLoss)
                {
                    toRemove.Add(h);
                }
            }

            for (int i = 0; i < toRemove.Count; i++)
            {
                target.health.RemoveHediff(toRemove[i]);
            }

            target.health.Notify_HediffChanged(null);
            if (target.Map != null)
            {
                FleckMaker.ThrowMetaIcon(target.Position, target.Map, FleckDefOf.HealingCross);
            }
        }

        private static void SeekCoverIfExposed(Pawn pawn, MedicRescueState state, int now)
        {
            if (pawn?.Map == null || (now - state.lastCoverSeekTick) < 300)
                return;

            if (pawn.CurJobDef == JobDefOf.Goto || pawn.CurJobDef == JobDefOf.AttackStatic)
                return;

            if (CoverUtility.TotalSurroundingCoverScore(pawn.Position, pawn.Map) >= 0.4f)
                return;

            IntVec3 bestCell = IntVec3.Invalid;
            float bestCover = 0.45f;
            foreach (IntVec3 c in GenRadial.RadialCellsAround(pawn.Position, 6f, false))
            {
                if (!c.InBounds(pawn.Map) || !c.Standable(pawn.Map) || !pawn.CanReach(c, PathEndMode.OnCell, Danger.Deadly))
                    continue;

                float cover = CoverUtility.TotalSurroundingCoverScore(c, pawn.Map);
                if (cover > bestCover)
                {
                    bestCover = cover;
                    bestCell = c;
                }
            }

            if (bestCell.IsValid)
            {
                state.lastCoverSeekTick = now;
                Job moveJob = JobMaker.MakeJob(JobDefOf.Goto, bestCell);
                moveJob.locomotionUrgency = LocomotionUrgency.Jog;
                moveJob.expiryInterval = 240;
                pawn.jobs?.TryTakeOrderedJob(moveJob, JobTag.Misc);
            }
        }

        private static void UpdateSniperKiting(Pawn sniper, IReadOnlyList<Pawn> mapPawns)
        {
            if (sniper?.Map == null || sniper.equipment?.Primary == null)
                return;

            // Stop kiting once near map edge
            if (sniper.Position.DistanceToEdge(sniper.Map) <= SniperEdgeMargin)
                return;

            ThingWithComps weapon = sniper.equipment.Primary;
            float weaponRange = weapon.def?.Verbs != null && weapon.def.Verbs.Count > 0
                ? weapon.def.Verbs[0].range
                : 35f;
            float dangerRange = weaponRange * 0.50f;
            float dangerSq = dangerRange * dangerRange;

            // Accumulate weighted repulsion from ALL threats inside 50% weapon range
            Vector3 repulsion = Vector3.zero;
            int threatCount = 0;
            IntVec3 pos = sniper.Position;

            for (int i = 0; i < mapPawns.Count; i++)
            {
                Pawn enemy = mapPawns[i];
                if (enemy == null || enemy.Dead || enemy.Downed || !enemy.HostileTo(sniper))
                    continue;

                float dSq = (enemy.Position - pos).LengthHorizontalSquared;
                if (dSq < dangerSq && dSq > 0.01f)
                {
                    Vector3 away = (pos - enemy.Position).ToVector3();
                    away.y = 0f;
                    repulsion += away.normalized / Mathf.Sqrt(dSq);
                    threatCount++;
                }
            }

            if (threatCount == 0 || repulsion.sqrMagnitude < 0.0001f)
                return;

            // Do not stutter-step if already kiting away in the right direction
            if (sniper.CurJobDef == JobDefOf.Goto && sniper.CurJob != null && sniper.CurJob.targetA.Cell.IsValid)
            {
                Vector3 curDir = (sniper.CurJob.targetA.Cell - pos).ToVector3();
                curDir.y = 0f;
                if (curDir.sqrMagnitude > 4f && Vector3.Dot(curDir.normalized, repulsion.normalized) > 0.5f)
                    return;
            }

            repulsion.Normalize();
            float stepDist = Mathf.Clamp(weaponRange * 0.35f, 8f, 16f);
            IntVec3 desired = new IntVec3(
                Mathf.Clamp(pos.x + Mathf.RoundToInt(repulsion.x * stepDist), 4, sniper.Map.Size.x - 5),
                0,
                Mathf.Clamp(pos.z + Mathf.RoundToInt(repulsion.z * stepDist), 4, sniper.Map.Size.z - 5)
            );

            IntVec3 dest = desired.Standable(sniper.Map)
                ? desired
                : CellFinder.StandableCellNear(desired, sniper.Map, 5f);

            if (dest.IsValid && dest.InBounds(sniper.Map) && sniper.CanReach(dest, PathEndMode.OnCell, Danger.Deadly))
            {
                Job kiteJob = JobMaker.MakeJob(JobDefOf.Goto, dest);
                kiteJob.locomotionUrgency = LocomotionUrgency.Sprint;
                kiteJob.expiryInterval = 180;
                sniper.jobs?.TryTakeOrderedJob(kiteJob, JobTag.Misc);
            }
        }

        private void UpdateScoutSpotting(Pawn scout, int now)
        {
            Map map = scout?.Map;
            if (map == null || scout.Faction == null)
                return;

            ScoutMarkData mark = GetOrCreateScoutMark(scout);

            // Search entire map for player turrets first, then power plants
            Thing bestTarget = null;
            float bestScore = float.MinValue;

            List<Building> buildings = map.listerBuildings?.allBuildingsColonist;
            if (buildings != null)
            {
                for (int i = 0; i < buildings.Count; i++)
                {
                    Building b = buildings[i];
                    if (b == null || b.Destroyed || !b.Spawned)
                        continue;

                    float dist = scout.Position.DistanceTo(b.Position);
                    float score = float.MinValue;
                    if (b is Building_Turret)
                        score = 1000f - dist;
                    else if (b.TryGetComp<CompPowerPlant>() != null)
                        score = 400f - dist;

                    if (score > bestScore)
                    {
                        bestScore = score;
                        bestTarget = b;
                    }
                }
            }

            if (bestTarget == null)
                return;

            float distToTarget = scout.Position.DistanceTo(bestTarget.Position);
            if (distToTarget <= 32f)
            {
                bool isNewMark = mark.markedTarget != bestTarget;
                mark.markedTarget = bestTarget;
                mark.lastMarkTick = now;

                if (isNewMark)
                {
                    Messages.Message("RC_MsgScoutMarkedTarget".Translate(bestTarget.LabelShort), bestTarget, MessageTypeDefOf.ThreatSmall);
                }
            }
            else if (scout.CurJobDef != JobDefOf.Goto)
            {
                // Actively advance forward to observation distance (~22 cells from target)
                Vector3 dir = (scout.Position - bestTarget.Position).ToVector3();
                dir.y = 0f;
                if (dir.sqrMagnitude > 0.1f)
                {
                    dir.Normalize();
                    IntVec3 vantage = new IntVec3(
                        Mathf.Clamp(bestTarget.Position.x + Mathf.RoundToInt(dir.x * 22f), 4, map.Size.x - 5),
                        0,
                        Mathf.Clamp(bestTarget.Position.z + Mathf.RoundToInt(dir.z * 22f), 4, map.Size.z - 5)
                    );

                    IntVec3 dest = vantage.Standable(map) ? vantage : CellFinder.StandableCellNear(vantage, map, 6f);
                    if (dest.IsValid && scout.CanReach(dest, PathEndMode.OnCell, Danger.Deadly))
                    {
                        Job advanceJob = JobMaker.MakeJob(JobDefOf.Goto, dest);
                        advanceJob.locomotionUrgency = LocomotionUrgency.Jog;
                        advanceJob.expiryInterval = 300;
                        scout.jobs?.TryTakeOrderedJob(advanceJob, JobTag.Misc);
                    }
                }
            }
        }

        private void UpdateRaiderSpreadAndBreachRouting(Pawn raider, IReadOnlyList<Pawn> mapPawns, Map map)
        {
            if (raider.CurJobDef == JobDefOf.AttackStatic || raider.CurJobDef == JobDefOf.AttackMelee)
                return;

            // 1. If a recent engineer breach gap exists within 35 cells and raider is moving, guide through gap
            for (int i = 0; i < breachPoints.Count; i++)
            {
                BreachPointData bp = breachPoints[i];
                if (bp.map != map || !bp.cell.InBounds(map) || !bp.cell.Standable(map))
                    continue;

                float d = raider.Position.DistanceTo(bp.cell);
                if (d >= 5f && d <= 35f && raider.CurJobDef != JobDefOf.Goto && raider.CanReach(bp.cell, PathEndMode.OnCell, Danger.Deadly))
                {
                    if (Rand.Chance(0.35f))
                    {
                        Job pushJob = JobMaker.MakeJob(JobDefOf.Goto, bp.cell);
                        pushJob.locomotionUrgency = LocomotionUrgency.Jog;
                        pushJob.expiryInterval = 240;
                        raider.jobs?.TryTakeOrderedJob(pushJob, JobTag.Misc);
                        return;
                    }
                }
            }

            // 2. De-clump: if >= 3 allies are stacked within 2 cells, spread to nearby cover
            int nearbyAllies = 0;
            IntVec3 pos = raider.Position;
            for (int i = 0; i < mapPawns.Count; i++)
            {
                Pawn other = mapPawns[i];
                if (other == null || other == raider || other.Dead || other.Faction != raider.Faction)
                    continue;

                if ((other.Position - pos).LengthHorizontalSquared <= 4f)
                {
                    nearbyAllies++;
                    if (nearbyAllies >= 3)
                        break;
                }
            }

            if (nearbyAllies < 3)
                return;

            IntVec3 spreadCell = IntVec3.Invalid;
            float bestScore = -1f;
            foreach (IntVec3 c in GenRadial.RadialCellsAround(pos, 5f, false))
            {
                if (!c.InBounds(map) || !c.Standable(map) || c.DistanceTo(pos) < 2.5f)
                    continue;

                if (!raider.CanReach(c, PathEndMode.OnCell, Danger.Deadly))
                    continue;

                float score = CoverUtility.TotalSurroundingCoverScore(c, map) + Rand.Range(0f, 0.25f);
                if (score > bestScore)
                {
                    bestScore = score;
                    spreadCell = c;
                }
            }

            if (spreadCell.IsValid)
            {
                Job spreadJob = JobMaker.MakeJob(JobDefOf.Goto, spreadCell);
                spreadJob.locomotionUrgency = LocomotionUrgency.Jog;
                spreadJob.expiryInterval = 180;
                raider.jobs?.TryTakeOrderedJob(spreadJob, JobTag.Misc);
            }
        }

        private MedicRescueState GetOrCreateMedicState(Pawn medic)
        {
            for (int i = 0; i < medicStates.Count; i++)
            {
                if (medicStates[i]?.medic == medic)
                    return medicStates[i];
            }

            MedicRescueState s = new MedicRescueState { medic = medic };
            medicStates.Add(s);
            return s;
        }

        private ScoutMarkData GetOrCreateScoutMark(Pawn scout)
        {
            for (int i = 0; i < scoutMarks.Count; i++)
            {
                if (scoutMarks[i]?.scout == scout)
                    return scoutMarks[i];
            }

            ScoutMarkData m = new ScoutMarkData { scout = scout, faction = scout.Faction };
            scoutMarks.Add(m);
            return m;
        }

        private void PruneStaleStates(int now)
        {
            medicStates.RemoveAll(s => s == null || s.medic == null || s.medic.Dead || s.medic.Destroyed);
            scoutMarks.RemoveAll(m => m == null || m.scout == null || m.scout.Dead || m.scout.Destroyed);
            breachPoints.RemoveAll(b => b == null || b.map == null || (now - b.createdTick) > BreachMemoryTicks);
        }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Collections.Look(ref medicStates, "medicStates", LookMode.Deep);
            Scribe_Collections.Look(ref scoutMarks, "scoutMarks", LookMode.Deep);
            Scribe_Collections.Look(ref breachPoints, "breachPoints", LookMode.Deep);

            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                if (medicStates == null) medicStates = new List<MedicRescueState>();
                if (scoutMarks == null) scoutMarks = new List<ScoutMarkData>();
                if (breachPoints == null) breachPoints = new List<BreachPointData>();
            }
        }
    }
}
