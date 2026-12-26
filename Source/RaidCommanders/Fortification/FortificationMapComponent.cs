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
        private const int ActiveBuildIntervalTicks = 10;
        private const int MaterialDropWaitTicks = 120;

        private static readonly Material BarFilledMat = SolidColorMaterials.SimpleSolidColorMaterial(new Color(1f, 0.8f, 0.1f));
        private static readonly Material BarUnfilledMat = SolidColorMaterials.SimpleSolidColorMaterial(new Color(0.15f, 0.15f, 0.15f, 0.8f));

        public List<CommanderFortData> activeBases = new List<CommanderFortData>();
        private List<PendingRaidData> pendingRaids = new List<PendingRaidData>();

        public FortificationMapComponent(Map map) : base(map)
        {
        }

        public bool HasPendingOrActiveCommanderForFaction(Faction faction)
        {
            if (faction == null)
                return false;

            if (pendingRaids != null)
            {
                for (int i = 0; i < pendingRaids.Count; i++)
                {
                    if (pendingRaids[i]?.faction == faction)
                        return true;
                }
            }

            if (activeBases != null)
            {
                for (int i = 0; i < activeBases.Count; i++)
                {
                    CommanderFortData b = activeBases[i];
                    if (b?.fortFaction == faction)
                    {
                        Pawn cmd = b.reinforcementManager?.Commander;
                        if (cmd != null && !cmd.Dead && !cmd.Destroyed && cmd.Spawned && !cmd.IsPrisoner)
                            return true;
                    }
                }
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
                bool commanderGone = commander == null || commander.Dead || commander.Destroyed || !commander.Spawned || commander.IsPrisoner;

                if (commanderGone && !data.commanderDeathHandled)
                {
                    data.commanderDeathHandled = true;
                    HandleCommanderDeath(data, commander);
                }

                data.PruneDeadEngineers();
                bool hasEngineer = data.HasLivingEngineer();
                bool hasActiveOrDownedEngineer = false;
                for (int e = 0; e < data.engineers.Count; e++)
                {
                    Pawn eng = data.engineers[e];
                    if (eng != null && !eng.Dead && !eng.Destroyed && eng.Spawned && !eng.IsPrisoner)
                    {
                        hasActiveOrDownedEngineer = true;
                        break;
                    }
                }

                if ((!hasEngineer || !hasActiveOrDownedEngineer) && !data.blueprintsCleanedUp)
                {
                    CleanupUnfinishedBlueprints(data);
                    data.blueprintsCleanedUp = true;
                }

                if (commanderGone && !hasActiveOrDownedEngineer)
                {
                    RemoveLordIfEmpty(data.commandLord);
                    RemoveLordIfEmpty(data.engineerLord);
                    activeBases.RemoveAt(i);
                    continue;
                }

                if (data.isBreachRaid || !hasActiveOrDownedEngineer || !RaidCommandersMod.Settings.enableFortifications)
                    continue;

                if (data.state == FortState.WaitingForMaterials)
                {
                    data.waitTicks--;
                    if (data.waitTicks <= 0)
                    {
                        PlacePlannedBlueprints(data);
                        data.state = FortState.BuildingFrames;
                        Messages.Message("RC_MsgFortConstructionStarted".Translate(), new TargetInfo(data.baseCenter, map), MessageTypeDefOf.NeutralEvent);
                        DriveEngineersConstruction(data);
                    }
                    continue;
                }

                int interval = data.state == FortState.BuildingFrames ? ActiveBuildIntervalTicks : FortCheckIntervalTicks;
                if (now % interval != 0)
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

                // Sync pawns from targetLord in case pawns were added after MakeNewLord
                if (pending.targetLord?.ownedPawns != null)
                {
                    for (int k = 0; k < pending.targetLord.ownedPawns.Count; k++)
                    {
                        Pawn lp = pending.targetLord.ownedPawns[k];
                        if (lp != null && !lp.Dead && lp.RaceProps?.Humanlike == true && !pending.currentSquad.Contains(lp))
                        {
                            pending.currentSquad.Add(lp);
                        }
                    }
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
            float summedCombatPower = 0f;
            List<Pawn> pool = new List<Pawn>();
            for (int i = 0; i < pending.currentSquad.Count; i++)
            {
                Pawn p = pending.currentSquad[i];
                if (p != null && !p.Dead && p.Spawned && p.RaceProps?.Humanlike == true && !RaidCommandersUtility.HasAnySpecialRole(p))
                {
                    pool.Add(p);
                    if (p.kindDef != null)
                        summedCombatPower += p.kindDef.combatPower;
                }
            }

            // Use exact IncidentParms.points when available; fallback to summed combat power only if bypassed
            float effectivePoints = pending.raidPoints > 0f ? pending.raidPoints : summedCombatPower;
            float threshold = Mathf.Max(RaidCommandersSettings.MinSpawnPoints, RaidCommandersMod.Settings.commanderSpawnPoints);
            if (pool.Count < 2 || effectivePoints < threshold)
            {
                RaidCommandersUtility.DebugLog($"Skipped raid ({pending.faction?.Name}): effectivePts={effectivePoints:F0} < threshold={threshold:F0} (sumPower={summedCombatPower:F0}, pool={pool.Count}).");
                return;
            }

            IntVec3 squadCenter = ComputeSpawnedSquadCenter(pool);

            RoleQuota quota = UnitPromoter.ComputeQuota(effectivePoints, pending.isSiegeRaid);
            List<Pawn> unassigned = new List<Pawn>(pool);

            Pawn commander = PopBestCandidate(unassigned, p => !p.WorkTagIsDisabled(WorkTags.Violent));
            if (commander == null)
                return;
            UnitPromoter.PromoteToRole(commander, UnitRole.Commander, 1, pending.faction);

            List<Pawn> guards = new List<Pawn>();
            for (int i = 1; i <= quota.Guards && unassigned.Count > 0; i++)
            {
                Pawn g = PopBestCandidate(unassigned, p => !p.WorkTagIsDisabled(WorkTags.Violent));
                UnitPromoter.PromoteToRole(g, UnitRole.Guard, i, pending.faction);
                guards.Add(g);
            }

            List<Pawn> engineers = new List<Pawn>();
            for (int i = 1; i <= quota.Engineers && unassigned.Count > 0; i++)
            {
                Pawn e = PopBestCandidate(unassigned,
                    p => !p.WorkTypeIsDisabled(WorkTypeDefOf.Construction) && !p.WorkTypeIsDisabled(WorkTypeDefOf.Hauling),
                    p => !p.WorkTypeIsDisabled(WorkTypeDefOf.Construction));
                UnitPromoter.PromoteToRole(e, UnitRole.Engineer, i, pending.faction);
                engineers.Add(e);
            }

            int medicCount = 0;
            for (int i = 1; i <= quota.Medics && unassigned.Count > 0; i++)
            {
                Pawn m = PopBestCandidate(unassigned, p => !p.WorkTypeIsDisabled(WorkTypeDefOf.Doctor));
                UnitPromoter.PromoteToRole(m, UnitRole.Medic, i, pending.faction);
                medicCount++;
            }

            int sniperCount = 0;
            for (int i = 1; i <= quota.Snipers && unassigned.Count > 0; i++)
            {
                Pawn s = PopBestCandidate(unassigned, p => !p.WorkTagIsDisabled(WorkTags.Violent));
                UnitPromoter.PromoteToRole(s, UnitRole.Sniper, i, pending.faction);
                sniperCount++;
            }

            int scoutCount = 0;
            for (int i = 1; i <= quota.Scouts && unassigned.Count > 0; i++)
            {
                Pawn sc = PopBestCandidate(unassigned, p => !p.WorkTagIsDisabled(WorkTags.Violent));
                UnitPromoter.PromoteToRole(sc, UnitRole.Scout, i, pending.faction);
                scoutCount++;
            }

            RaidCommandMode configured = RaidCommandersMod.Settings.commandMode;
            RaidCommandMode resolvedMode = configured == RaidCommandMode.Random
                ? (RaidCommandMode)Rand.RangeInclusive(0, 2)
                : configured;

            IntVec3 baseCenter = FindSuitableCommandPostNearRaidDirection(squadCenter);

            Lord createdCommandLord = null;
            Lord createdEngineerLord = null;

            // 非破墙袭击：指挥官+警卫员进入独立防卫 Lord，工程兵进入独立施工 Lord（避免与 DefendPoint 冲突）
            if (!pending.isBreachRaid)
            {
                List<Pawn> commandGroup = new List<Pawn> { commander };
                commandGroup.AddRange(guards);
                DetachFromLords(commandGroup);

                LordJob_DefendPoint defendJob = new LordJob_DefendPoint(
                    baseCenter,
                    wanderRadius: 4.5f,
                    isCaravanSendable: false,
                    addFleeToil: false
                );
                createdCommandLord = RaidCommandersUtility.CreateInternalLord(pending.faction, defendJob, map, commandGroup);

                if (engineers.Count > 0 && RaidCommandersMod.Settings.enableFortifications)
                {
                    DetachFromLords(engineers);
                    LordJob_DefendPoint engMoveJob = new LordJob_DefendPoint(
                        baseCenter,
                        wanderRadius: 6f,
                        isCaravanSendable: false,
                        addFleeToil: false
                    );
                    createdEngineerLord = RaidCommandersUtility.CreateInternalLord(pending.faction, engMoveJob, map, engineers);
                }
            }

            List<Pawn> frontlineRaiders = new List<Pawn>();
            for (int i = 0; i < pool.Count; i++)
            {
                Pawn p = pool[i];
                if (p != null && p != commander && !guards.Contains(p))
                    frontlineRaiders.Add(p);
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
                commandLord = createdCommandLord,
                engineerLord = createdEngineerLord,
                state = (!pending.isBreachRaid && engineers.Count > 0) ? FortState.Moving : FortState.BreachingOrFinished
            };
            fort.reinforcementManager.parentFort = fort;
            fort.reinforcementManager.Activate(
                commander,
                map,
                pending.faction,
                pending.targetLord,
                frontlineRaiders,
                effectivePoints,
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

            float roll = Rand.Value;
            if (roll < 0.30f)
            {
                data.state = FortState.BreachingOrFinished;
                if (!data.blueprintsCleanedUp)
                {
                    CleanupUnfinishedBlueprints(data);
                    data.blueprintsCleanedUp = true;
                }
                ForceFactionRaidersRetreat(data.fortFaction);
                Messages.Message("RC_MsgCommanderKilledRetreat".Translate(cmdName), MessageTypeDefOf.PositiveEvent);
            }
            else if (roll < 0.40f)
            {
                data.state = FortState.BreachingOrFinished;
                if (!data.blueprintsCleanedUp)
                {
                    CleanupUnfinishedBlueprints(data);
                    data.blueprintsCleanedUp = true;
                }
                ForceFactionRaidersDeathCharge(data.fortFaction);
                Messages.Message("RC_MsgCommanderKilledCharge".Translate(cmdName), MessageTypeDefOf.ThreatBig);
            }
        }

        private static Pawn PopBestCandidate(
            List<Pawn> pool,
            System.Func<Pawn, bool> primaryPredicate,
            System.Func<Pawn, bool> fallbackPredicate = null)
        {
            if (pool == null || pool.Count == 0)
                return null;

            for (int i = 0; i < pool.Count; i++)
            {
                if (primaryPredicate(pool[i]))
                {
                    Pawn p = pool[i];
                    pool.RemoveAt(i);
                    return p;
                }
            }

            if (fallbackPredicate != null)
            {
                for (int i = 0; i < pool.Count; i++)
                {
                    if (fallbackPredicate(pool[i]))
                    {
                        Pawn p = pool[i];
                        pool.RemoveAt(i);
                        return p;
                    }
                }
            }

            Pawn fallback = pool[0];
            pool.RemoveAt(0);
            return fallback;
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
            RaidCommandersUtility.CreateInternalLord(faction, exitJob, map, survivors);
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
            RaidCommandersUtility.CreateInternalLord(faction, chargeJob, map, survivors);
        }

        private List<Pawn> CollectLivingFactionHumanlikes(Faction faction)
        {
            List<Pawn> list = new List<Pawn>();
            IReadOnlyList<Pawn> all = map.mapPawns.AllPawnsSpawned;
            for (int i = 0; i < all.Count; i++)
            {
                Pawn p = all[i];
                if (p != null && !p.Dead && !p.Downed && !p.IsPrisoner && p.Faction == faction && p.RaceProps?.Humanlike == true)
                    list.Add(p);
            }
            return list;
        }

        private void DetachFromLords(List<Pawn> pawns)
        {
            HashSet<Lord> touched = new HashSet<Lord>();
            for (int i = 0; i < pawns.Count; i++)
            {
                Pawn p = pawns[i];
                Lord lord = p.GetLord();
                if (lord != null)
                {
                    lord.RemovePawn(p);
                    touched.Add(lord);
                }
                p.jobs?.StopAll(false);
            }
            foreach (Lord l in touched)
            {
                RemoveLordIfEmpty(l);
            }
        }

        private void RemoveLordIfEmpty(Lord lord)
        {
            if (lord != null && map?.lordManager != null && (lord.ownedPawns == null || lord.ownedPawns.Count == 0))
            {
                if (map.lordManager.lords.Contains(lord))
                    map.lordManager.RemoveLord(lord);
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
                        TransitionEngineersToBreachAssault(data, forceSiegeHold: data.isSiegeRaid);
                    }
                }
                return;
            }

            if (data.state == FortState.BuildingFrames)
            {
                DriveEngineersConstruction(data);

                if (!HasRemainingPlannedWork(data))
                {
                    Messages.Message("RC_MsgFortConstructionFinished".Translate(), new TargetInfo(data.baseCenter, map), MessageTypeDefOf.ThreatSmall);
                    TransitionEngineersToBreachAssault(data, forceSiegeHold: data.isSiegeRaid);
                }
                return;
            }

            // Siege engineers hold near command post until siege shifts to assault, then join breach assault
            if (data.state == FortState.BreachingOrFinished && data.isSiegeRaid && HasSiegeShiftedToAssault(data.fortFaction))
            {
                data.isSiegeRaid = false;
                TransitionEngineersToBreachAssault(data, forceSiegeHold: false);
            }
        }

        private bool HasSiegeShiftedToAssault(Faction faction)
        {
            if (faction == null || map?.lordManager == null)
                return true;

            List<Lord> lords = map.lordManager.lords;
            for (int i = 0; i < lords.Count; i++)
            {
                Lord l = lords[i];
                if (l != null && l.faction == faction && l.CurLordToil != null)
                {
                    string toilName = l.CurLordToil.GetType().Name;
                    if (toilName.IndexOf("Siege", System.StringComparison.OrdinalIgnoreCase) >= 0)
                        return false;
                }
            }

            return true;
        }

        /// <summary>
        /// Directly drives idle engineers to haul supplies and finish planned blueprints/frames
        /// so LordToil_DefendPoint never stalls construction.
        /// </summary>
        private void DriveEngineersConstruction(CommanderFortData data)
        {
            if (data.plan == null || data.plan.structures == null)
                return;

            bool anyCapableBuilder = false;
            bool anyLivingUnprisonedEngineer = false;
            for (int i = 0; i < data.engineers.Count; i++)
            {
                Pawn eng = data.engineers[i];
                if (eng == null || eng.Dead || eng.Destroyed || !eng.Spawned || eng.IsPrisoner || eng.mindState == null)
                    continue;

                anyLivingUnprisonedEngineer = true;
                if (eng.WorkTypeIsDisabled(WorkTypeDefOf.Construction))
                    continue;

                anyCapableBuilder = true;

                if (eng.Downed)
                {
                    if (GenTicks.TicksGame % 300 == 0)
                        RaidCommandersUtility.DebugLog($"Eng {eng.LabelShort} skipped: Downed at {eng.Position}.");
                    continue;
                }

                if (eng.mindState.duty == null || eng.mindState.duty.def != DutyDefOf.Build || eng.mindState.duty.focus.Cell != data.baseCenter)
                {
                    eng.mindState.duty = new PawnDuty(DutyDefOf.Build, data.baseCenter, radius: 16f);
                }

                // If already hauling, building, clearing a blocker, or mid-shot, let them finish cleanly
                JobDef curDef = eng.CurJobDef;
                if (curDef == JobDefOf.FinishFrame || curDef == JobDefOf.HaulToContainer || curDef == JobDefOf.CutPlant || curDef == JobDefOf.HaulToCell)
                    continue;
                if (eng.stances?.curStance is Stance_Warmup or Stance_Cooldown)
                    continue;

                Thing workTarget = FindNearestPlannedBlueprintOrFrame(data, eng);
                if (workTarget == null)
                {
                    if (GenTicks.TicksGame % 300 == 0)
                        RaidCommandersUtility.DebugLog($"Eng {eng.LabelShort} at {eng.Position}: workTarget=null (curJob={curDef?.defName}).");
                    continue;
                }

                if (!eng.CanReserve(workTarget))
                {
                    if (GenTicks.TicksGame % 300 == 0)
                        RaidCommandersUtility.DebugLog($"Eng {eng.LabelShort}: cannot reserve {workTarget.LabelShort} at {workTarget.Position}.");
                    continue;
                }

                Thing blocker = GenConstruct.FirstBlockingThing(workTarget, eng);
                if (blocker != null)
                {
                    Job unblockJob = GenConstruct.HandleBlockingThingJob(workTarget, eng, forced: true);
                    if (unblockJob != null)
                    {
                        eng.jobs?.TryTakeOrderedJob(unblockJob, JobTag.Misc);
                        continue;
                    }
                }

                if (workTarget is IConstructible constructible)
                {
                    ThingDef neededDef = null;
                    int neededCount = 0;
                    List<ThingDefCountClass> costs = constructible.TotalMaterialCost();
                    if (costs != null)
                    {
                        for (int c = 0; c < costs.Count; c++)
                        {
                            ThingDefCountClass cost = costs[c];
                            if (cost?.thingDef == null)
                                continue;
                            int rem = constructible is IHaulEnroute enroute
                                ? enroute.GetSpaceRemainingWithEnroute(cost.thingDef, eng)
                                : constructible.ThingCountNeeded(cost.thingDef);
                            if (rem > 0)
                            {
                                neededDef = cost.thingDef;
                                neededCount = rem;
                                break;
                            }
                        }
                    }

                    if (neededDef != null && neededCount > 0)
                    {
                        Thing supply = GenClosest.ClosestThingReachable(
                            eng.Position,
                            map,
                            ThingRequest.ForDef(neededDef),
                            PathEndMode.ClosestTouch,
                            TraverseParms.For(eng, Danger.Deadly),
                            maxDistance: 60f,
                            validator: t => t != null && !t.IsForbidden(eng) && eng.CanReserve(t)
                        );

                        if (supply != null)
                        {
                            int maxCarry = eng.carryTracker != null ? Mathf.Max(neededCount, eng.carryTracker.MaxStackSpaceEver(neededDef)) : neededCount;
                            int haulCap = Mathf.Min(supply.stackCount, maxCarry);
                            int totalNeeded = neededCount;

                            Job haulJob = JobMaker.MakeJob(JobDefOf.HaulToContainer, supply, workTarget);
                            haulJob.targetC = workTarget;
                            haulJob.haulMode = HaulMode.ToContainer;
                            haulJob.ignoreForbidden = true;

                            // Batch nearby unreserved blueprints/frames needing the same material so one trip supplies many sandbags
                            if (totalNeeded < haulCap && data.plan?.structures != null)
                            {
                                List<LocalTargetInfo> extraTargets = null;
                                for (int sIdx = 0; sIdx < data.plan.structures.Count && totalNeeded < haulCap; sIdx++)
                                {
                                    IntVec3 pPos = data.plan.structures[sIdx].position;
                                    if (!pPos.InBounds(map))
                                        continue;
                                    List<Thing> pThings = pPos.GetThingList(map);
                                    for (int tIdx = 0; tIdx < pThings.Count && totalNeeded < haulCap; tIdx++)
                                    {
                                        Thing cand = pThings[tIdx];
                                        if (cand == null || cand == workTarget || cand.Destroyed || cand.Faction != data.fortFaction)
                                            continue;
                                        if (cand is not Blueprint_Build && cand is not Frame)
                                            continue;
                                        if (!(cand is IConstructible candConst) || !eng.CanReserve(cand))
                                            continue;
                                        int candRem = candConst is IHaulEnroute candEnroute
                                            ? candEnroute.GetSpaceRemainingWithEnroute(neededDef, eng)
                                            : candConst.ThingCountNeeded(neededDef);
                                        if (candRem <= 0)
                                            continue;
                                        if (extraTargets == null)
                                            extraTargets = new List<LocalTargetInfo>();
                                        extraTargets.Add(cand);
                                        totalNeeded += candRem;
                                    }
                                }
                                if (extraTargets != null)
                                    haulJob.targetQueueB = extraTargets;
                            }

                            haulJob.count = Mathf.Min(haulCap, totalNeeded);
                            bool tookHaul = eng.jobs?.TryTakeOrderedJob(haulJob, JobTag.Misc) == true;
                            if (!tookHaul && GenTicks.TicksGame % 300 == 0)
                                RaidCommandersUtility.DebugLog($"Eng {eng.LabelShort}: TryTakeOrderedJob(HaulToContainer) FAILED for {workTarget.LabelShort} supply={supply.LabelShort} count={haulJob.count} qB={haulJob.targetQueueB?.Count ?? 0}.");
                        }
                        else if (GenTicks.TicksGame % 300 == 0)
                        {
                            RaidCommandersUtility.DebugLog($"Eng {eng.LabelShort} at {eng.Position}: supply=null for {neededDef.defName} x{neededCount} (target={workTarget.Position}).");
                        }
                    }
                    else if (workTarget is Frame readyFrame && GenConstruct.CanConstruct(readyFrame, eng, checkSkills: true, forced: true))
                    {
                        Job buildJob = JobMaker.MakeJob(JobDefOf.FinishFrame, readyFrame);
                        bool tookBuild = eng.jobs?.TryTakeOrderedJob(buildJob, JobTag.Misc) == true;
                        if (!tookBuild && GenTicks.TicksGame % 300 == 0)
                            RaidCommandersUtility.DebugLog($"Eng {eng.LabelShort}: TryTakeOrderedJob(FinishFrame) FAILED for {readyFrame.LabelShort}.");
                    }
                    else if (GenTicks.TicksGame % 300 == 0)
                    {
                        RaidCommandersUtility.DebugLog($"Eng {eng.LabelShort}: idle on {workTarget.LabelShort} needed={neededDef?.defName}x{neededCount} canConstruct={(workTarget is Frame rf ? GenConstruct.CanConstruct(rf, eng, checkSkills: true, forced: true).ToString() : "notFrame")} curJob={curDef?.defName}.");
                    }
                }
            }

            if (anyLivingUnprisonedEngineer && !anyCapableBuilder)
            {
                CleanupUnfinishedBlueprints(data);
                data.blueprintsCleanedUp = true;
                TransitionEngineersToBreachAssault(data, forceSiegeHold: data.isSiegeRaid);
            }
        }

        private Thing FindNearestPlannedBlueprintOrFrame(CommanderFortData data, Pawn eng)
        {
            Thing bestFrame = null;
            float bestFrameDistSq = float.MaxValue;
            Thing bestBp = null;
            float bestBpDistSq = float.MaxValue;

            for (int i = 0; i < data.plan.structures.Count; i++)
            {
                IntVec3 pos = data.plan.structures[i].position;
                if (!pos.InBounds(map))
                    continue;

                List<Thing> things = pos.GetThingList(map);
                for (int j = 0; j < things.Count; j++)
                {
                    Thing t = things[j];
                    if (t != null && !t.Destroyed && t.Faction == data.fortFaction && (t is Frame || t is Blueprint_Build))
                    {
                        if (!eng.CanReserve(t))
                            continue;
                        float dSq = (pos - eng.Position).LengthHorizontalSquared;
                        if (t is Frame && dSq < bestFrameDistSq && eng.CanReach(t, PathEndMode.Touch, Danger.Deadly))
                        {
                            bestFrameDistSq = dSq;
                            bestFrame = t;
                        }
                        else if (t is Blueprint_Build && dSq < bestBpDistSq && eng.CanReach(t, PathEndMode.Touch, Danger.Deadly))
                        {
                            bestBpDistSq = dSq;
                            bestBp = t;
                        }
                    }
                }
            }

            return bestFrame ?? bestBp;
        }

        private void TransitionEngineersToBreachAssault(CommanderFortData data, bool forceSiegeHold)
        {
            data.state = FortState.BreachingOrFinished;
            if (!data.blueprintsCleanedUp)
            {
                CleanupUnfinishedBlueprints(data);
                data.blueprintsCleanedUp = true;
            }

            if (forceSiegeHold)
            {
                for (int i = 0; i < data.engineers.Count; i++)
                {
                    Pawn eng = data.engineers[i];
                    if (eng?.mindState != null && !eng.Dead && !eng.Downed)
                    {
                        eng.mindState.duty = new PawnDuty(DutyDefOf.Defend, data.baseCenter, radius: 5f);
                    }
                }
                return;
            }

            List<Pawn> readyEngineers = new List<Pawn>();
            HashSet<Lord> oldLords = new HashSet<Lord>();
            for (int i = 0; i < data.engineers.Count; i++)
            {
                Pawn e = data.engineers[i];
                if (e != null && !e.Dead && !e.Downed && e.Spawned)
                {
                    Lord old = e.GetLord();
                    if (old != null)
                    {
                        old.RemovePawn(e);
                        oldLords.Add(old);
                    }
                    e.jobs?.StopAll(false);
                    readyEngineers.Add(e);
                }
            }
            foreach (Lord ol in oldLords)
            {
                RemoveLordIfEmpty(ol);
            }
            RemoveLordIfEmpty(data.engineerLord);
            data.engineerLord = null;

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
                RaidCommandersUtility.CreateInternalLord(data.fortFaction, breachJob, map, readyEngineers);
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

        private IntVec3 FindSuitableCommandPostNearRaidDirection(IntVec3 squadCenter)
        {
            Vector3 toCenter = (map.Center - squadCenter).ToVector3();
            toCenter.y = 0f;
            if (toCenter.sqrMagnitude > 1f)
                toCenter.Normalize();

            IntVec3 baseTarget = new IntVec3(
                Mathf.Clamp(squadCenter.x + Mathf.RoundToInt(toCenter.x * 10f), 14, map.Size.x - 15),
                0,
                Mathf.Clamp(squadCenter.z + Mathf.RoundToInt(toCenter.z * 10f), 14, map.Size.z - 15)
            );

            for (int attempt = 0; attempt < 36; attempt++)
            {
                IntVec3 candidate = baseTarget + new IntVec3(Rand.Range(-8, 9), 0, Rand.Range(-8, 9));
                if (!candidate.InBounds(map) || !candidate.Standable(map) || candidate.Roofed(map))
                    continue;

                if (candidate.DistanceToEdge(map) < 12)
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
                if (cmd == null || !cmd.Spawned || cmd.Dead || cmd.Downed || cmd.Fogged())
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
