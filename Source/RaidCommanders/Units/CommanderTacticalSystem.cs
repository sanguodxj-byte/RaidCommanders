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
        public int lastMarkTick;

        public void ExposeData()
        {
            Scribe_References.Look(ref scout, "scout");
            Scribe_References.Look(ref faction, "faction");
            Scribe_References.Look(ref markedTarget, "markedTarget");
            Scribe_Values.Look(ref lastMarkTick, "lastMarkTick", -1);
        }
    }

    /// <summary>
    /// Throttled tactical AI controller for all 6 roles:
    /// - Commander auto melee/ranged weapon switching
    /// - Medic 5s full-restore rescue (5 rescues -> 60s cooldown) + cover seeking
    /// - Sniper kiting when enemies close within 50% of weapon range (stops near map edge)
    /// - Scout forward turret-priority target marking for Siege mortar accuracy
    /// </summary>
    public class CommanderTacticalSystem : GameComponent
    {
        private const int TacticalTickInterval = 60;
        private const int MedicRescueDurationTicks = 300;   // 5 seconds at 1x
        private const int MedicRescuesPerCycle = 5;
        private const int MedicCooldownTicks = 3600;        // 1 minute at 1x
        private const float MedicSearchRadius = 35f;
        private const float CommanderMeleeSwitchDist = 2.6f;
        private const float CommanderRangedSwitchDist = 4.5f;
        private const int SniperEdgeMargin = 8;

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
                return;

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
                    if (p == null || p.Dead || p.Downed || p.Faction == null || p.Faction.IsPlayer)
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

            // 冷却中：寻找掩体保护自己
            if (state.cooldownUntilTick > now)
            {
                state.target = null;
                state.rescueStartTick = -1;
                SeekCoverIfExposed(medic);
                return;
            }

            // 校验当前救援目标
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
                SeekCoverIfExposed(medic);
                return;
            }

            // 靠近目标并引导 5 秒（300 ticks）满血复活
            float distSq = (medic.Position - state.target.Position).LengthHorizontalSquared;
            if (distSq <= 4f)
            {
                if (state.rescueStartTick < 0)
                {
                    state.rescueStartTick = now;
                    medic.jobs?.StopAll(false);
                }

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
                if (medic.CurJobDef != JobDefOf.Goto || medic.CurJob?.targetA.Cell.DistanceTo(state.target.Position) > 2f)
                {
                    Job gotoJob = JobMaker.MakeJob(JobDefOf.Goto, state.target.Position);
                    gotoJob.locomotionUrgency = LocomotionUrgency.Sprint;
                    gotoJob.expiryInterval = 180;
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
                if (hediffs[i] is Hediff_Injury inj && (inj.Bleeding || inj.Severity >= 4f))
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
            FleckMaker.ThrowMetaIcon(target.Position, target.Map, FleckDefOf.HealingCross);
        }

        private static void SeekCoverIfExposed(Pawn pawn)
        {
            if (pawn?.Map == null || pawn.CurJobDef == JobDefOf.Goto)
                return;

            if (CoverUtility.TotalSurroundingCoverScore(pawn.Position, pawn.Map) >= 0.4f)
                return;

            IntVec3 bestCell = IntVec3.Invalid;
            float bestCover = 0.4f;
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
                Job moveJob = JobMaker.MakeJob(JobDefOf.Goto, bestCell);
                moveJob.locomotionUrgency = LocomotionUrgency.Jog;
                moveJob.expiryInterval = 180;
                pawn.jobs?.TryTakeOrderedJob(moveJob, JobTag.Misc);
            }
        }

        private static void UpdateSniperKiting(Pawn sniper, IReadOnlyList<Pawn> mapPawns)
        {
            if (sniper?.Map == null || sniper.equipment?.Primary == null)
                return;

            // 退至地图边缘附近后放弃逃离，就地交战
            if (sniper.Position.DistanceToEdge(sniper.Map) <= SniperEdgeMargin)
                return;

            ThingWithComps weapon = sniper.equipment.Primary;
            float weaponRange = weapon.def?.Verbs != null && weapon.def.Verbs.Count > 0
                ? weapon.def.Verbs[0].range
                : 35f;
            float dangerRange = weaponRange * 0.50f;
            float dangerSq = dangerRange * dangerRange;

            Pawn nearestThreat = null;
            float nearestSq = dangerSq;
            IntVec3 pos = sniper.Position;

            for (int i = 0; i < mapPawns.Count; i++)
            {
                Pawn enemy = mapPawns[i];
                if (enemy == null || enemy.Dead || enemy.Downed || !enemy.HostileTo(sniper))
                    continue;

                float dSq = (enemy.Position - pos).LengthHorizontalSquared;
                if (dSq < nearestSq)
                {
                    nearestSq = dSq;
                    nearestThreat = enemy;
                }
            }

            if (nearestThreat == null)
                return;

            Vector3 fleeDir = (pos - nearestThreat.Position).ToVector3();
            fleeDir.y = 0f;
            if (fleeDir.sqrMagnitude < 0.01f)
                return;
            fleeDir.Normalize();

            float stepDist = Mathf.Clamp(weaponRange * 0.35f, 8f, 16f);
            IntVec3 desired = new IntVec3(
                Mathf.Clamp(pos.x + Mathf.RoundToInt(fleeDir.x * stepDist), 4, sniper.Map.Size.x - 5),
                0,
                Mathf.Clamp(pos.z + Mathf.RoundToInt(fleeDir.z * stepDist), 4, sniper.Map.Size.z - 5)
            );

            IntVec3 dest = desired.Standable(sniper.Map)
                ? desired
                : CellFinder.StandableCellNear(desired, sniper.Map, 5f);

            if (dest.IsValid && dest.InBounds(sniper.Map) && sniper.CanReach(dest, PathEndMode.OnCell, Danger.Deadly))
            {
                Job kiteJob = JobMaker.MakeJob(JobDefOf.Goto, dest);
                kiteJob.locomotionUrgency = LocomotionUrgency.Sprint;
                kiteJob.expiryInterval = 120;
                sniper.jobs?.TryTakeOrderedJob(kiteJob, JobTag.Misc);
            }
        }

        private void UpdateScoutSpotting(Pawn scout, int now)
        {
            Map map = scout?.Map;
            if (map == null || scout.Faction == null)
                return;

            ScoutMarkData mark = GetOrCreateScoutMark(scout);

            // 优先寻找玩家炮塔，其次高价值防御/能源建筑
            Thing bestTarget = null;
            float bestScore = -1f;

            List<Building> buildings = map.listerBuildings?.allBuildingsColonist;
            if (buildings != null)
            {
                for (int i = 0; i < buildings.Count; i++)
                {
                    Building b = buildings[i];
                    if (b == null || b.Destroyed || !b.Spawned)
                        continue;

                    float dist = scout.Position.DistanceTo(b.Position);
                    if (dist > 45f)
                        continue;

                    float score = 0f;
                    if (b is Building_Turret)
                        score = 100f - dist;
                    else if (b.TryGetComp<CompPowerPlant>() != null)
                        score = 50f - dist;

                    if (score > bestScore)
                    {
                        bestScore = score;
                        bestTarget = b;
                    }
                }
            }

            if (bestTarget != null)
            {
                bool isNewMark = mark.markedTarget != bestTarget;
                mark.markedTarget = bestTarget;
                mark.lastMarkTick = now;

                if (isNewMark)
                {
                    Messages.Message("RC_MsgScoutMarkedTarget".Translate(bestTarget.LabelShort), bestTarget, MessageTypeDefOf.ThreatSmall);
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
