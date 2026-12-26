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

        public void ExposeData()
        {
            Scribe_References.Look(ref medic, "medic");
            Scribe_References.Look(ref target, "target");
            Scribe_Values.Look(ref rescueStartTick, "rescueStartTick", -1);
            Scribe_Values.Look(ref rescuesSinceCooldown, "rescuesSinceCooldown", 0);
            Scribe_Values.Look(ref cooldownUntilTick, "cooldownUntilTick", -1);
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

    /// <summary>
    /// Tactical AI exclusively for the 6 special unit roles (ordinary raiders stay 100% vanilla):
    /// - Commander & Guards: active engagement so they never sit idle when hostiles are in range + Commander auto weapon swap
    /// - Medic: 5s locked-channel full-restore rescue for downed/seriously wounded allies (5 rescues -> 60s cooldown)
    /// - Sniper: interior-safe kiting (<50% range) that never pushes back into the map edge
    /// - Scout: forward turret-priority target marking for Siege mortars
    /// </summary>
    public class CommanderTacticalSystem : GameComponent
    {
        private const int TacticalTickInterval = 60;
        private const int ActiveMedicTickInterval = 15;
        private const int MedicRescueDurationTicks = 300;   // 5 seconds at 1x
        private const int MedicRescuesPerCycle = 5;
        private const int MedicCooldownTicks = 3600;        // 1 minute at 1x
        private const float MedicSearchRadius = 40f;
        private const float MedicChannelStartDistSq = 9f;   // 3.0 cells
        private const float MedicChannelBreakDistSq = 25f;  // 5.0 cells leash while channeling
        private const float CommanderMeleeSwitchDist = 2.6f;
        private const float CommanderRangedSwitchDist = 4.5f;
        private const int SniperEdgeNoKiteMargin = 14;

        private List<MedicRescueState> medicStates = new List<MedicRescueState>();
        private List<ScoutMarkData> scoutMarks = new List<ScoutMarkData>();

        public CommanderTacticalSystem(Game game) : base()
        {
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
            {
                // Lightweight fast tick only for medics actively locked onto a target so arrival
                // transitions directly into channeling without falling into Wait_Wander gaps.
                if (now % ActiveMedicTickInterval == 0 && medicStates != null && medicStates.Count > 0)
                {
                    for (int i = 0; i < medicStates.Count; i++)
                    {
                        MedicRescueState st = medicStates[i];
                        Pawn medic = st?.medic;
                        if (medic == null || medic.Dead || medic.Downed || !medic.Spawned || medic.Map == null || medic.IsPrisoner)
                            continue;
                        if (st.target == null || st.cooldownUntilTick > now)
                            continue;
                        if (!RaidCommandersUtility.IsMedic(medic))
                            continue;
                        UpdateMedicAI(medic, medic.Map.mapPawns?.AllPawnsSpawned, now);
                    }
                }
                return;
            }

            PruneStaleStates();

            List<Map> maps = Find.Maps;
            if (maps == null)
                return;

            for (int m = 0; m < maps.Count; m++)
            {
                Map map = maps[m];
                if (map?.mapPawns == null)
                    continue;

                IReadOnlyList<Pawn> pawns = map.mapPawns.AllPawnsSpawned;
                for (int i = 0; i < pawns.Count; i++)
                {
                    Pawn p = pawns[i];
                    if (p == null || p.Dead || p.Downed || p.IsPrisoner || p.Faction == null || p.Faction.IsPlayer)
                        continue;

                    if (p.RaceProps?.Humanlike != true)
                        continue;

                    if (RaidCommandersUtility.IsCommander(p))
                    {
                        UpdateCommanderWeaponSwap(p, pawns);
                        EnsureActiveCombatEngagement(p, pawns);
                    }
                    else if (RaidCommandersUtility.IsGuard(p))
                    {
                        EnsureActiveCombatEngagement(p, pawns);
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
                }
            }
        }

        /// <summary>
        /// Prevents Commander & Guards from standing idle when valid hostile targets
        /// are inside weapon range and clear Line of Sight.
        /// </summary>
        private static void EnsureActiveCombatEngagement(Pawn unit, IReadOnlyList<Pawn> mapPawns)
        {
            if (unit?.Map == null || unit.jobs == null)
                return;

            if (unit.CurJobDef == JobDefOf.AttackStatic || unit.CurJobDef == JobDefOf.AttackMelee)
                return;

            ThingWithComps primary = unit.equipment?.Primary;
            bool isMelee = primary != null && primary.def != null && primary.def.IsMeleeWeapon;
            float maxRange = isMelee
                ? 3.2f
                : (primary?.def?.Verbs != null && primary.def.Verbs.Count > 0 ? primary.def.Verbs[0].range : 24f);
            float maxRangeSq = maxRange * maxRange;

            Pawn bestTarget = null;
            float bestDistSq = maxRangeSq;
            IntVec3 pos = unit.Position;

            for (int i = 0; i < mapPawns.Count; i++)
            {
                Pawn other = mapPawns[i];
                if (other == null || other.Dead || other.Downed || !other.HostileTo(unit))
                    continue;

                float dSq = (other.Position - pos).LengthHorizontalSquared;
                if (dSq <= bestDistSq && GenSight.LineOfSight(pos, other.Position, unit.Map, skipFirstCell: true))
                {
                    bestDistSq = dSq;
                    bestTarget = other;
                }
            }

            if (bestTarget == null)
                return;

            if (isMelee)
            {
                Job meleeJob = JobMaker.MakeJob(JobDefOf.AttackMelee, bestTarget);
                meleeJob.expiryInterval = 180;
                unit.jobs.TryTakeOrderedJob(meleeJob, JobTag.Misc);
            }
            else
            {
                Job shootJob = JobMaker.MakeJob(JobDefOf.AttackStatic, bestTarget);
                shootJob.expiryInterval = 180;
                shootJob.endIfCantShootTargetFromCurPos = true;
                unit.jobs.TryTakeOrderedJob(shootJob, JobTag.Misc);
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
            pawn.jobs?.StopAll(false);
        }

        private void UpdateMedicAI(Pawn medic, IReadOnlyList<Pawn> mapPawns, int now)
        {
            MedicRescueState state = GetOrCreateMedicState(medic);

            // Cooldown active: let vanilla raid Lord control the medic naturally
            if (state.cooldownUntilTick > now)
            {
                state.target = null;
                state.rescueStartTick = -1;
                return;
            }

            // Validate current patient
            if (state.target != null && (state.target.Dead || state.target.Destroyed || !state.target.Spawned || state.target.Map != medic.Map || !NeedsRescue(state.target)))
            {
                state.target = null;
                state.rescueStartTick = -1;
            }

            if (state.target == null && mapPawns != null)
            {
                state.target = FindNearestAllyNeedingRescue(medic, mapPawns);
                state.rescueStartTick = -1;
            }

            // No patient needed: stay naturally with raid Lord without shuffling/following randomly
            if (state.target == null)
                return;

            float distSq = (medic.Position - state.target.Position).LengthHorizontalSquared;
            bool inChannelRange = state.rescueStartTick >= 0
                ? distSq <= MedicChannelBreakDistSq
                : distSq <= MedicChannelStartDistSq;
            if (inChannelRange)
            {
                if (state.rescueStartTick < 0)
                {
                    state.rescueStartTick = now;
                }

                // Keep Wait_MaintainPosture alive past the full channel duration so it never drops to Wait_Wander mid-heal
                if (medic.CurJobDef != JobDefOf.Wait_MaintainPosture)
                {
                    Job waitJob = JobMaker.MakeJob(JobDefOf.Wait_MaintainPosture);
                    waitJob.expiryInterval = MedicRescueDurationTicks + 120;
                    waitJob.checkOverrideOnExpire = false;
                    medic.jobs?.TryTakeOrderedJob(waitJob, JobTag.Misc);
                }

                if (medic.Map != null && now % TacticalTickInterval == 0)
                {
                    FleckMaker.ThrowMetaIcon(state.target.Position, medic.Map, FleckDefOf.HealingCross);
                }

                if (now - state.rescueStartTick >= MedicRescueDurationTicks)
                {
                    FullyRestorePawn(state.target);
                    state.rescuesSinceCooldown++;
                    state.target = null;
                    state.rescueStartTick = -1;
                    medic.jobs?.StopAll(false);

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
                IntVec3 standCell = FindAdjacentStandableCell(state.target.Position, medic.Map, medic);
                if (!standCell.IsValid)
                {
                    state.target = null;
                    return;
                }

                bool alreadyHeading = medic.CurJobDef == JobDefOf.Goto
                    && medic.CurJob != null
                    && medic.CurJob.targetA.Cell.DistanceTo(state.target.Position) <= 3.5f;

                if (!alreadyHeading)
                {
                    Job gotoJob = JobMaker.MakeJob(JobDefOf.Goto, standCell);
                    gotoJob.locomotionUrgency = LocomotionUrgency.Sprint;
                    gotoJob.expiryInterval = 240;
                    medic.jobs?.TryTakeOrderedJob(gotoJob, JobTag.Misc);
                }
            }
        }

        private static IntVec3 FindAdjacentStandableCell(IntVec3 center, Map map, Pawn pawn)
        {
            if (map == null || !center.IsValid)
                return IntVec3.Invalid;

            for (int i = 0; i < 8; i++)
            {
                IntVec3 c = center + GenAdj.AdjacentCells[i];
                if (c.InBounds(map) && c.Standable(map) && pawn.CanReach(c, PathEndMode.OnCell, Danger.Deadly))
                    return c;
            }

            if (center.Standable(map) && pawn.CanReach(center, PathEndMode.OnCell, Danger.Deadly))
                return center;

            return IntVec3.Invalid;
        }

        private static bool NeedsRescue(Pawn ally)
        {
            if (ally == null || ally.Dead || ally.Destroyed || !ally.Spawned)
                return false;

            if (ally.Downed)
                return true;

            if (ally.health?.hediffSet == null)
                return false;

            // Only treat seriously bleeding or heavily wounded standing allies so medics don't chase lightly scratched walkers
            return ally.health.hediffSet.BleedRateTotal >= 0.25f
                || ally.health.summaryHealth.SummaryHealthPercent < 0.72f;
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

                if (!medic.CanReach(ally, PathEndMode.Touch, Danger.Deadly))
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

        private static void UpdateSniperKiting(Pawn sniper, IReadOnlyList<Pawn> mapPawns)
        {
            if (sniper?.Map == null || sniper.equipment?.Primary == null)
                return;

            // Never kite when still near the map edge (prevents hugging map border right after raid entry)
            if (sniper.Position.DistanceToEdge(sniper.Map) <= SniperEdgeNoKiteMargin)
                return;

            ThingWithComps weapon = sniper.equipment.Primary;
            float weaponRange = weapon.def?.Verbs != null && weapon.def.Verbs.Count > 0
                ? weapon.def.Verbs[0].range
                : 35f;
            float dangerRange = weaponRange * 0.50f;
            float dangerSq = dangerRange * dangerRange;

            Vector3 repulsion = Vector3.zero;
            int threatCount = 0;
            IntVec3 pos = sniper.Position;

            for (int i = 0; i < mapPawns.Count; i++)
            {
                Pawn enemy = mapPawns[i];
                if (enemy == null || enemy.Dead || enemy.Downed || enemy.IsPrisoner || !enemy.HostileTo(sniper))
                    continue;

                // Only kite real combatants (ignore non-hostile wildlife)
                if (enemy.Faction == null)
                    continue;

                float dSq = (enemy.Position - pos).LengthHorizontalSquared;
                if (dSq < dangerSq && dSq > 0.01f)
                {
                    // Require Line of Sight or close proximity (<14 cells) before kiting
                    if (dSq <= 196f || GenSight.LineOfSight(pos, enemy.Position, sniper.Map, skipFirstCell: true))
                    {
                        Vector3 away = (pos - enemy.Position).ToVector3();
                        away.y = 0f;
                        repulsion += away.normalized / Mathf.Sqrt(dSq);
                        threatCount++;
                    }
                }
            }

            if (threatCount == 0 || repulsion.sqrMagnitude < 0.0001f)
                return;

            if (sniper.CurJobDef == JobDefOf.Goto && sniper.CurJob != null && sniper.CurJob.targetA.Cell.IsValid)
            {
                Vector3 curDir = (sniper.CurJob.targetA.Cell - pos).ToVector3();
                curDir.y = 0f;
                if (curDir.sqrMagnitude > 4f && Vector3.Dot(curDir.normalized, repulsion.normalized) > 0.5f)
                    return;
            }

            repulsion.Normalize();
            float stepDist = Mathf.Clamp(weaponRange * 0.30f, 8f, 14f);
            IntVec3 desired = new IntVec3(
                Mathf.Clamp(pos.x + Mathf.RoundToInt(repulsion.x * stepDist), SniperEdgeNoKiteMargin, sniper.Map.Size.x - 1 - SniperEdgeNoKiteMargin),
                0,
                Mathf.Clamp(pos.z + Mathf.RoundToInt(repulsion.z * stepDist), SniperEdgeNoKiteMargin, sniper.Map.Size.z - 1 - SniperEdgeNoKiteMargin)
            );

            // If clamping kept us at the same spot (trapped against edge), hold ground and shoot instead of hugging edge
            if (desired.DistanceTo(pos) < 4f)
                return;

            IntVec3 dest = desired.Standable(sniper.Map)
                ? desired
                : CellFinder.StandableCellNear(desired, sniper.Map, 5f);

            if (dest.IsValid && dest.InBounds(sniper.Map) && dest.DistanceToEdge(sniper.Map) >= SniperEdgeNoKiteMargin - 2 && sniper.CanReach(dest, PathEndMode.OnCell, Danger.Deadly))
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

        private void PruneStaleStates()
        {
            medicStates.RemoveAll(s => s == null || s.medic == null || s.medic.Dead || s.medic.Destroyed);
            scoutMarks.RemoveAll(m => m == null || m.scout == null || m.scout.Dead || m.scout.Destroyed);
        }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Collections.Look(ref medicStates, "medicStates", LookMode.Deep);
            Scribe_Collections.Look(ref scoutMarks, "scoutMarks", LookMode.Deep);

            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                if (medicStates == null) medicStates = new List<MedicRescueState>();
                if (scoutMarks == null) scoutMarks = new List<ScoutMarkData>();
            }
        }
    }
}
