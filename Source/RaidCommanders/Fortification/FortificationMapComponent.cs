using System.Collections.Generic;
using RaidCommanders.Core;
using RaidCommanders.Units;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;
using Verse.AI.Group;

namespace RaidCommanders.Fortification
{
    [StaticConstructorOnStartup]
    public class FortificationMapComponent : MapComponent
    {
        private const int FortCheckIntervalTicks = 60;
        private const int MaterialDropWaitTicks = 180;

        private static readonly Material BarFilledMat = SolidColorMaterials.SimpleSolidColorMaterial(new Color(1f, 0.8f, 0.1f));
        private static readonly Material BarUnfilledMat = SolidColorMaterials.SimpleSolidColorMaterial(new Color(0.15f, 0.15f, 0.15f, 0.8f));

        public List<CommanderFortData> activeBases = new List<CommanderFortData>();
        private List<PendingRaidData> pendingRaids = new List<PendingRaidData>();

        public FortificationMapComponent(Map map) : base(map)
        {
        }

        public bool HasPendingRaidForFaction(Faction faction)
        {
            if (faction == null || pendingRaids == null)
                return false;

            for (int i = 0; i < pendingRaids.Count; i++)
            {
                if (pendingRaids[i]?.faction == faction)
                    return true;
            }

            return false;
        }

        public void RegisterPendingRaid(
            Faction faction,
            Lord targetLord,
            List<Pawn> squad,
            float raidPoints,
            bool isSiegeRaid,
            bool isBreachRaid)
        {
            if (pendingRaids == null)
                pendingRaids = new List<PendingRaidData>();

            pendingRaids.Add(new PendingRaidData
            {
                faction = faction,
                targetLord = targetLord,
                currentSquad = squad ?? new List<Pawn>(),
                raidPoints = raidPoints,
                isSiegeRaid = isSiegeRaid,
                isBreachRaid = isBreachRaid
            });
        }

        public override void MapComponentTick()
        {
            base.MapComponentTick();

            if (RaidCommandersMod.Settings == null || !RaidCommandersMod.Settings.enableMod)
                return;

            ProcessPendingRaids();

            int now = GenTicks.TicksGame;
            for (int i = activeBases.Count - 1; i >= 0; i--)
            {
                CommanderFortData data = activeBases[i];
                if (data == null)
                {
                    activeBases.RemoveAt(i);
                    continue;
                }

                data.reinforcementManager?.Tick();

                Pawn commander = data.reinforcementManager?.Commander;
                bool commanderDeadOrGone = commander == null || commander.Dead || commander.Destroyed || !commander.Spawned;

                if (commanderDeadOrGone && !data.commanderDeathHandled)
                {
                    data.commanderDeathHandled = true;
                    HandleCommanderDeath(data, commander);
                }

                data.PruneDeadEngineers();
                bool hasEngineer = data.HasLivingEngineer();

                if (!hasEngineer && !data.blueprintsCleanedUp)
                {
                    CleanupUnfinishedBlueprints(data);
                    data.blueprintsCleanedUp = true;
                }

                if (commanderDeadOrGone && !hasEngineer)
                {
                    activeBases.RemoveAt(i);
                    continue;
                }

                // Breach raids do not hold/build a static command post
                if (data.isBreachRaid || !hasEngineer || !RaidCommandersMod.Settings.enableFortifications)
                    continue;

                if (data.state == FortState.WaitingForMaterials)
                {
                    data.waitTicks--;
                    if (data.waitTicks <= 0)
                    {
                        PlacePlannedBlueprints(data);
                        data.state = FortState.BuildingFrames;
                        Messages.Message("RC_MsgFortConstructionStarted".Translate(), new TargetInfo(data.baseCenter, map), MessageTypeDefOf.NeutralEvent);
                    }
                    continue;
                }

                if (now % FortCheckIntervalTicks != 0)
                    continue;

                UpdateFortificationState(data);
            }
        }

        private void ProcessPendingRaids()
        {
            if (pendingRaids == null || pendingRaids.Count == 0)
                return;

            for (int i = pendingRaids.Count - 1; i >= 0; i--)
            {
                PendingRaidData pending = pendingRaids[i];
                if (pending == null || pending.faction == null)
                {
                    pendingRaids.RemoveAt(i);
                    continue;
                }

                pending.currentSquad.RemoveAll(p => p == null || p.Dead || p.Destroyed);
                if (pending.currentSquad.Count == 0)
                {
                    pendingRaids.RemoveAt(i);
                    continue;
                }

                bool anySpawned = false;
                for (int j = 0; j < pending.currentSquad.Count; j++)
                {
                    Pawn p = pending.currentSquad[j];
                    if (p.Spawned && p.Position.IsValid)
                    {
                        anySpawned = true;
                        break;
                    }
                }

                if (anySpawned)
                {
                    ExecuteRaidPromotion(pending);
                    pendingRaids.RemoveAt(i);
                }
            }
        }

        private void ExecuteRaidPromotion(PendingRaidData pending)
        {
            // Exclude drop-pod raids (if spawned far from map edge while raid just entered)
            IntVec3 squadCenter = ComputeSpawnedSquadCenter(pending.currentSquad);
            if (!pending.isSiegeRaid && squadCenter.DistanceToEdge(map) > 28)
            {
                RaidCommandersUtility.DebugLog($"Skipped raid at {squadCenter} (likely drop-pod insertion, edgeDist={squadCenter.DistanceToEdge(map)}).");
                return;
            }

            List<Pawn> pool = new List<Pawn>();
            for (int i = 0; i < pending.currentSquad.Count; i++)
            {
                Pawn p = pending.currentSquad[i];
                if (p != null && !p.Dead && p.Spawned && p.RaceProps?.Humanlike == true && !RaidCommandersUtility.HasAnySpecialRole(p))
                {
                    pool.Add(p);
                }
            }

            if (pool.Count < 2)
                return;

            RoleQuota quota = UnitPromoter.ComputeQuota(pending.raidPoints, pending.isSiegeRaid);
            int cursor = 0;

            // 1. 指挥官 (1)
            Pawn commander = pool[cursor++];
            UnitPromoter.PromoteToRole(commander, UnitRole.Commander, 1, pending.faction);

            // 2. 警卫员 (固定 3 名，受限于可用人数)
            List<Pawn> guards = new List<Pawn>();
            for (int i = 1; i <= quota.Guards && cursor < pool.Count; i++)
            {
                Pawn g = pool[cursor++];
                UnitPromoter.PromoteToRole(g, UnitRole.Guard, i, pending.faction);
                guards.Add(g);
            }

            // 3. 工程兵 (1~3)
            List<Pawn> engineers = new List<Pawn>();
            for (int i = 1; i <= quota.Engineers && cursor < pool.Count; i++)
            {
                Pawn e = pool[cursor++];
                UnitPromoter.PromoteToRole(e, UnitRole.Engineer, i, pending.faction);
                engineers.Add(e);
            }

            // 4. 医疗兵 (1~5)
            int medicCount = 0;
            for (int i = 1; i <= quota.Medics && cursor < pool.Count; i++)
            {
                Pawn m = pool[cursor++];
                UnitPromoter.PromoteToRole(m, UnitRole.Medic, i, pending.faction);
                medicCount++;
            }

            // 5. 狙击手 (1~5)
            int sniperCount = 0;
            for (int i = 1; i <= quota.Snipers && cursor < pool.Count; i++)
            {
                Pawn s = pool[cursor++];
                UnitPromoter.PromoteToRole(s, UnitRole.Sniper, i, pending.faction);
                sniperCount++;
            }

            // 6. 侦查员 (仅迫击炮袭击)
            int scoutCount = 0;
            for (int i = 1; i <= quota.Scouts && cursor < pool.Count; i++)
            {
                Pawn sc = pool[cursor++];
                UnitPromoter.PromoteToRole(sc, UnitRole.Scout, i, pending.faction);
                scoutCount++;
            }

            // 解析指挥模式
            RaidCommandMode configured = RaidCommandersMod.Settings.commandMode;
            RaidCommandMode resolvedMode = configured == RaidCommandMode.Random
                ? (RaidCommandMode)Rand.RangeInclusive(0, 2)
                : configured;

            IntVec3 baseCenter = FindSuitableCommandPostNearRaidDirection(squadCenter);

            // 非破墙袭击：指挥官、警卫员、工程兵先在阵地建立防卫 Lord；破墙袭击直接随主部队破墙进攻
            if (!pending.isBreachRaid)
            {
                List<Pawn> commandGroup = new List<Pawn> { commander };
                commandGroup.AddRange(guards);
                commandGroup.AddRange(engineers);

                for (int i = 0; i < commandGroup.Count; i++)
                {
                    Pawn p = commandGroup[i];
                    Lord existingLord = p.GetLord();
                    existingLord?.RemovePawn(p);
                }

                LordJob_DefendPoint defendJob = new LordJob_DefendPoint(
                    baseCenter,
                    wanderRadius: 5f,
                    isCaravanSendable: false,
                    addFleeToil: false
                );
                LordMaker.MakeNewLord(pending.faction, defendJob, map, commandGroup);
            }

            // 剩余普通袭击者用于伤亡比监控
            List<Pawn> frontlineRaiders = new List<Pawn>();
            for (int i = 0; i < pending.currentSquad.Count; i++)
            {
                Pawn p = pending.currentSquad[i];
                if (p != null && p != commander && !guards.Contains(p))
                {
                    frontlineRaiders.Add(p);
                }
            }

            CommanderFortData fort = new CommanderFortData
            {
                engineers = engineers,
                guards = guards,
                baseCenter = baseCenter,
                fortFaction = pending.faction,
                resolvedMode = resolvedMode,
                isSiegeRaid = pending.isSiegeRaid,
                isBreachRaid = pending.isBreachRaid,
                state = (!pending.isBreachRaid && engineers.Count > 0) ? FortState.Moving : FortState.BreachingOrFinished
            };
            fort.reinforcementManager.parentFort = fort;
            fort.reinforcementManager.Activate(
                commander,
                map,
                pending.faction,
                pending.targetLord,
                frontlineRaiders,
                pending.raidPoints,
                resolvedMode
            );

            activeBases.Add(fort);

            string rosterSummary = $"{guards.Count} {"RC_RoleGuard".Translate()} / {engineers.Count} {"RC_RoleEngineer".Translate()} / {medicCount} {"RC_RoleMedic".Translate()} / {sniperCount} {"RC_RoleSniper".Translate()}"
                + (scoutCount > 0 ? $" / {scoutCount} {"RC_RoleScout".Translate()}" : string.Empty);

            Find.LetterStack.ReceiveLetter(
                "RC_LetterCommanderArrivedTitle".Translate(),
                "RC_LetterCommanderArrivedDesc".Translate(
                    pending.faction.Name,
                    commander.LabelShort,
                    rosterSummary,
                    RaidCommandersMod.GetCommandModeLabel(resolvedMode)
                ),
                LetterDefOf.ThreatBig,
                commander
            );
        }

        private void HandleCommanderDeath(CommanderFortData data, Pawn commander)
        {
            string cmdName = commander != null ? commander.LabelShort : "RC_RoleCommander".Translate().ToString();

            if (data.reinforcementManager != null && data.reinforcementManager.IsWaiting)
            {
                data.reinforcementManager.CancelPendingReinforcements();
                Messages.Message("RC_MsgCommanderKilledCancelled".Translate(cmdName), MessageTypeDefOf.PositiveEvent);
            }

            // 指挥官阵亡：30% 概率剩余部队直接撤退，10% 概率发动全员死亡冲锋
            float roll = Rand.Value;
            if (roll < 0.30f)
            {
                ForceFactionRaidersRetreat(data.fortFaction);
                Messages.Message("RC_MsgCommanderKilledRetreat".Translate(cmdName), MessageTypeDefOf.PositiveEvent);
            }
            else if (roll < 0.40f)
            {
                ForceFactionRaidersDeathCharge(data.fortFaction);
                Messages.Message("RC_MsgCommanderKilledCharge".Translate(cmdName), MessageTypeDefOf.ThreatBig);
            }
        }

        private void ForceFactionRaidersRetreat(Faction faction)
        {
            if (faction == null || map?.mapPawns == null)
                return;

            List<Pawn> survivors = CollectLivingFactionHumanlikes(faction);
            if (survivors.Count == 0)
                return;

            DetachFromLords(survivors);
            LordJob_ExitMapBest exitJob = new LordJob_ExitMapBest(LocomotionUrgency.Sprint, canDig: false, canDefendSelf: true);
            LordMaker.MakeNewLord(faction, exitJob, map, survivors);
        }

        private void ForceFactionRaidersDeathCharge(Faction faction)
        {
            if (faction == null || map?.mapPawns == null)
                return;

            List<Pawn> survivors = CollectLivingFactionHumanlikes(faction);
            if (survivors.Count == 0)
                return;

            DetachFromLords(survivors);
            LordJob_AssaultColony chargeJob = new LordJob_AssaultColony(
                faction,
                canKidnap: false,
                canTimeoutOrFlee: false,
                sappers: false,
                useAvoidGridSmart: true,
                canSteal: false
            );
            LordMaker.MakeNewLord(faction, chargeJob, map, survivors);
        }

        private List<Pawn> CollectLivingFactionHumanlikes(Faction faction)
        {
            List<Pawn> list = new List<Pawn>();
            IReadOnlyList<Pawn> all = map.mapPawns.AllPawnsSpawned;
            for (int i = 0; i < all.Count; i++)
            {
                Pawn p = all[i];
                if (p != null && !p.Dead && !p.Downed && p.Faction == faction && p.RaceProps?.Humanlike == true)
                {
                    list.Add(p);
                }
            }
            return list;
        }

        private void DetachFromLords(List<Pawn> pawns)
        {
            for (int i = 0; i < pawns.Count; i++)
            {
                Pawn p = pawns[i];
                Lord lord = p.GetLord();
                lord?.RemovePawn(p);
                p.jobs?.StopAll(false);
            }
        }

        private void UpdateFortificationState(CommanderFortData data)
        {
            if (data.state == FortState.Moving)
            {
                Pawn leadEng = data.GetFirstActiveEngineer();
                if (leadEng != null && leadEng.Position.DistanceTo(data.baseCenter) <= 12f)
                {
                    data.plan = FortificationPlanner.CreateCommandPostPlan(data.baseCenter, map);
                    if (data.plan != null && data.plan.isValid)
                    {
                        DropForbiddenConstructionSupplies(data);
                        data.state = FortState.WaitingForMaterials;
                        data.waitTicks = MaterialDropWaitTicks;
                        Messages.Message("RC_MsgMaterialsCalled".Translate(), leadEng, MessageTypeDefOf.NeutralEvent);
                    }
                    else
                    {
                        TransitionEngineersToBreachAssault(data);
                    }
                }
                return;
            }

            if (data.state == FortState.BuildingFrames)
            {
                AssignDutyToEngineers(data, DutyDefOf.Build, IntVec3.Invalid);

                if (!HasRemainingPlannedWork(data))
                {
                    Messages.Message("RC_MsgFortConstructionFinished".Translate(), new TargetInfo(data.baseCenter, map), MessageTypeDefOf.ThreatSmall);
                    TransitionEngineersToBreachAssault(data);
                }
            }
        }

        /// <summary>
        /// Once the 13x13 command post is complete, engineers stop building and switch
        /// to sapping/breaching walls (avoiding friendly fort, targeting walls or turrets).
        /// </summary>
        private void TransitionEngineersToBreachAssault(CommanderFortData data)
        {
            data.state = FortState.BreachingOrFinished;

            // Siege raids keep engineers near the command post while bombardment is active
            if (data.isSiegeRaid)
            {
                AssignDutyToEngineers(data, DutyDefOf.Defend, data.baseCenter);
                return;
            }

            List<Pawn> readyEngineers = new List<Pawn>();
            for (int i = 0; i < data.engineers.Count; i++)
            {
                Pawn e = data.engineers[i];
                if (e != null && !e.Dead && !e.Downed && e.Spawned)
                {
                    e.GetLord()?.RemovePawn(e);
                    readyEngineers.Add(e);
                }
            }

            if (readyEngineers.Count > 0 && data.fortFaction != null)
            {
                LordJob_AssaultColony breachJob = new LordJob_AssaultColony(
                    data.fortFaction,
                    canKidnap: false,
                    canTimeoutOrFlee: true,
                    sappers: true,
                    useAvoidGridSmart: true,
                    canSteal: false,
                    breachers: true
                );
                LordMaker.MakeNewLord(data.fortFaction, breachJob, map, readyEngineers);
            }
        }

        private void DropForbiddenConstructionSupplies(CommanderFortData data)
        {
            if (data.plan == null || data.plan.structures.Count == 0)
                return;

            Dictionary<ThingDef, int> totals = new Dictionary<ThingDef, int>();
            for (int i = 0; i < data.plan.structures.Count; i++)
            {
                PlannedStructure s = data.plan.structures[i];
                ThingDef buildingDef = DefDatabase<ThingDef>.GetNamedSilentFail(s.thingDefName);
                if (buildingDef == null)
                    continue;

                if (buildingDef.MadeFromStuff && buildingDef.CostStuffCount > 0)
                {
                    ThingDef stuff = DefDatabase<ThingDef>.GetNamedSilentFail(s.stuffDefName) ?? ThingDefOf.Steel;
                    AccumulateCost(totals, stuff, buildingDef.CostStuffCount);
                }

                if (buildingDef.costList != null)
                {
                    for (int c = 0; c < buildingDef.costList.Count; c++)
                    {
                        ThingDefCountClass cost = buildingDef.costList[c];
                        if (cost?.thingDef != null && cost.count > 0)
                            AccumulateCost(totals, cost.thingDef, cost.count);
                    }
                }
            }

            // 策划要求：材料充足、低性能开销，且默认禁止玩家小人拾取
            foreach (KeyValuePair<ThingDef, int> kv in totals)
            {
                int remaining = Mathf.CeilToInt(kv.Value * 1.25f);
                int maxStack = Mathf.Max(1, kv.Key.stackLimit);
                while (remaining > 0)
                {
                    int batch = Mathf.Min(remaining, maxStack);
                    Thing item = ThingMaker.MakeThing(kv.Key);
                    item.stackCount = batch;
                    item.SetForbidden(true, warnOnFail: false);

                    IntVec3 dropCell = CellFinder.StandableCellNear(data.baseCenter, map, 4f);
                    if (dropCell.IsValid)
                    {
                        GenPlace.TryPlaceThing(item, dropCell, map, ThingPlaceMode.Near);
                        item.SetForbidden(true, warnOnFail: false);
                    }
                    remaining -= batch;
                }
            }
        }

        private void PlacePlannedBlueprints(CommanderFortData data)
        {
            if (data.plan == null || data.plan.structures == null)
                return;

            for (int i = 0; i < data.plan.structures.Count; i++)
            {
                PlannedStructure s = data.plan.structures[i];
                if (!s.position.InBounds(map))
                {
                    s.state = StructureBuildState.Failed;
                    continue;
                }

                ThingDef def = DefDatabase<ThingDef>.GetNamedSilentFail(s.thingDefName);
                if (def == null)
                {
                    s.state = StructureBuildState.Failed;
                    continue;
                }

                ThingDef stuff = def.MadeFromStuff
                    ? (DefDatabase<ThingDef>.GetNamedSilentFail(s.stuffDefName) ?? GenStuff.DefaultStuffFor(def))
                    : null;

                if (!GenConstruct.CanPlaceBlueprintAt(def, s.position, s.rotation, map).Accepted)
                {
                    s.state = StructureBuildState.Failed;
                    continue;
                }

                Blueprint_Build bp = GenConstruct.PlaceBlueprintForBuild(def, s.position, map, s.rotation, data.fortFaction, stuff);
                s.state = bp != null ? StructureBuildState.BlueprintPlaced : StructureBuildState.Failed;
            }
        }

        private bool HasRemainingPlannedWork(CommanderFortData data)
        {
            if (data.plan == null || data.plan.structures == null)
                return false;

            for (int i = 0; i < data.plan.structures.Count; i++)
            {
                PlannedStructure s = data.plan.structures[i];
                if (s.state == StructureBuildState.Failed || !s.position.InBounds(map))
                    continue;

                List<Thing> things = s.position.GetThingList(map);
                for (int j = 0; j < things.Count; j++)
                {
                    Thing t = things[j];
                    if (t != null && t.Faction == data.fortFaction && (t is Blueprint || t is Frame))
                        return true;
                }
            }

            return false;
        }

        private void CleanupUnfinishedBlueprints(CommanderFortData data)
        {
            if (data.plan == null || data.plan.structures == null)
                return;

            for (int i = 0; i < data.plan.structures.Count; i++)
            {
                IntVec3 pos = data.plan.structures[i].position;
                if (!pos.InBounds(map))
                    continue;

                List<Thing> things = pos.GetThingList(map);
                for (int j = things.Count - 1; j >= 0; j--)
                {
                    Thing t = things[j];
                    if (t != null && !t.Destroyed && t.Faction == data.fortFaction && (t is Blueprint || t is Frame))
                    {
                        t.Destroy(DestroyMode.Cancel);
                    }
                }
            }
        }

        private static void AssignDutyToEngineers(CommanderFortData data, DutyDef dutyDef, IntVec3 focus)
        {
            for (int i = 0; i < data.engineers.Count; i++)
            {
                Pawn eng = data.engineers[i];
                if (eng == null || eng.Dead || eng.Downed || !eng.Spawned || eng.mindState == null)
                    continue;

                if (eng.mindState.duty == null || eng.mindState.duty.def != dutyDef)
                {
                    eng.mindState.duty = focus.IsValid
                        ? new PawnDuty(dutyDef, focus, radius: 5f)
                        : new PawnDuty(dutyDef);
                }
            }
        }

        private IntVec3 ComputeSpawnedSquadCenter(List<Pawn> squad)
        {
            int sumX = 0;
            int sumZ = 0;
            int count = 0;

            for (int i = 0; i < squad.Count; i++)
            {
                Pawn p = squad[i];
                if (p != null && p.Spawned && p.Position.IsValid)
                {
                    sumX += p.Position.x;
                    sumZ += p.Position.z;
                    count++;
                }
            }

            if (count == 0)
                return map.Center;

            IntVec3 avg = new IntVec3(sumX / count, 0, sumZ / count);
            if (!avg.InBounds(map) || !avg.Standable(map))
                avg = CellFinder.StandableCellNear(avg, map, 10f);

            return avg.IsValid ? avg : map.Center;
        }

        /// <summary>
        /// Places command post along the raid entry direction (slightly inward from edge
        /// so a 13x13 perimeter fits cleanly without drifting off the raid axis).
        /// </summary>
        private IntVec3 FindSuitableCommandPostNearRaidDirection(IntVec3 squadCenter)
        {
            Vector3 toCenter = (map.Center - squadCenter).ToVector3();
            toCenter.y = 0f;
            if (toCenter.sqrMagnitude > 1f)
                toCenter.Normalize();

            IntVec3 baseTarget = new IntVec3(
                Mathf.Clamp(squadCenter.x + Mathf.RoundToInt(toCenter.x * 10f), 10, map.Size.x - 11),
                0,
                Mathf.Clamp(squadCenter.z + Mathf.RoundToInt(toCenter.z * 10f), 10, map.Size.z - 11)
            );

            for (int attempt = 0; attempt < 36; attempt++)
            {
                IntVec3 candidate = baseTarget + new IntVec3(Rand.Range(-8, 9), 0, Rand.Range(-8, 9));
                if (!candidate.InBounds(map) || !candidate.Standable(map) || candidate.Roofed(map))
                    continue;

                if (candidate.DistanceToEdge(map) < 9)
                    continue;

                if (IsOpenArea(candidate, 5))
                    return candidate;
            }

            return baseTarget.Standable(map) ? baseTarget : CellFinder.StandableCellNear(baseTarget, map, 10f);
        }

        private bool IsOpenArea(IntVec3 center, int radius)
        {
            CellRect rect = CellRect.CenteredOn(center, radius);
            foreach (IntVec3 c in rect)
            {
                if (!c.InBounds(map) || c.Impassable(map))
                    return false;
            }
            return true;
        }

        private static void AccumulateCost(Dictionary<ThingDef, int> totals, ThingDef def, int amount)
        {
            if (totals.TryGetValue(def, out int cur))
                totals[def] = cur + amount;
            else
                totals[def] = amount;
        }

        public override void MapComponentUpdate()
        {
            base.MapComponentUpdate();

            for (int i = 0; i < activeBases.Count; i++)
            {
                CommanderFortData data = activeBases[i];
                if (data?.reinforcementManager == null || !data.reinforcementManager.IsWaiting)
                    continue;

                Pawn cmd = data.reinforcementManager.Commander;
                if (cmd == null || !cmd.Spawned || cmd.Dead || cmd.Fogged())
                    continue;

                Vector3 drawPos = cmd.DrawPos;
                drawPos.y = Altitudes.AltitudeFor(AltitudeLayer.MetaOverlays);
                drawPos.z += 1.2f;

                GenDraw.FillableBarRequest req = new GenDraw.FillableBarRequest
                {
                    center = drawPos,
                    size = new Vector2(0.85f, 0.14f),
                    fillPercent = data.reinforcementManager.GetReinforcementProgress(),
                    filledMat = BarFilledMat,
                    unfilledMat = BarUnfilledMat,
                    margin = 0.04f
                };
                GenDraw.DrawFillableBar(req);
            }
        }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Collections.Look(ref activeBases, "activeBases", LookMode.Deep);
            Scribe_Collections.Look(ref pendingRaids, "pendingRaids", LookMode.Deep);

            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                if (activeBases == null) activeBases = new List<CommanderFortData>();
                if (pendingRaids == null) pendingRaids = new List<PendingRaidData>();

                for (int i = 0; i < activeBases.Count; i++)
                {
                    if (activeBases[i]?.reinforcementManager != null)
                        activeBases[i].reinforcementManager.parentFort = activeBases[i];
                }
            }
        }
    }
}
