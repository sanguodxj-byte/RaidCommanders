using System.Collections.Generic;
using RaidCommanders.Core;
using RaidCommanders.Reinforcement;
using RimWorld;
using Verse;
using Verse.AI.Group;

namespace RaidCommanders.Fortification
{
    public class PendingRaidData : IExposable
    {
        public Faction faction;
        public Lord targetLord;
        public List<Pawn> currentSquad = new List<Pawn>();
        public float raidPoints;
        public bool isSiegeRaid;
        public bool isBreachRaid;

        public void ExposeData()
        {
            Scribe_References.Look(ref faction, "faction");
            Scribe_References.Look(ref targetLord, "targetLord");
            Scribe_Collections.Look(ref currentSquad, "currentSquad", LookMode.Reference);
            Scribe_Values.Look(ref raidPoints, "raidPoints", 0f);
            Scribe_Values.Look(ref isSiegeRaid, "isSiegeRaid", false);
            Scribe_Values.Look(ref isBreachRaid, "isBreachRaid", false);

            if (Scribe.mode == LoadSaveMode.PostLoadInit && currentSquad == null)
            {
                currentSquad = new List<Pawn>();
            }
        }
    }

    public class CommanderFortData : IExposable
    {
        public List<Pawn> engineers = new List<Pawn>();
        public List<Pawn> guards = new List<Pawn>();
        public FortState state = FortState.Moving;
        public IntVec3 baseCenter = IntVec3.Invalid;
        public Faction fortFaction;
        public RaidCommandMode resolvedMode = RaidCommandMode.Normal;
        public bool isSiegeRaid;
        public bool isBreachRaid;
        public bool commanderDeathHandled;
        public Lord commandLord;
        public Lord engineerLord;
        public FortificationPlan plan = new FortificationPlan();
        public ReinforcementManager reinforcementManager = new ReinforcementManager();
        public int waitTicks;
        public bool blueprintsCleanedUp;

        public bool HasLivingEngineer()
        {
            for (int i = 0; i < engineers.Count; i++)
            {
                Pawn e = engineers[i];
                if (e != null && !e.Dead && !e.Destroyed)
                    return true;
            }
            return false;
        }

        public Pawn GetFirstActiveEngineer()
        {
            for (int i = 0; i < engineers.Count; i++)
            {
                Pawn e = engineers[i];
                if (e != null && !e.Dead && !e.Destroyed && e.Spawned)
                    return e;
            }
            return null;
        }

        public void PruneDeadEngineers()
        {
            engineers.RemoveAll(e => e == null || e.Dead || e.Destroyed);
        }

        public void ExposeData()
        {
            Scribe_Collections.Look(ref engineers, "engineers", LookMode.Reference);
            Scribe_Collections.Look(ref guards, "guards", LookMode.Reference);
            Scribe_Values.Look(ref state, "state", FortState.BreachingOrFinished);
            Scribe_Values.Look(ref baseCenter, "baseCenter");
            Scribe_References.Look(ref fortFaction, "fortFaction");
            Scribe_Values.Look(ref resolvedMode, "resolvedMode", RaidCommandMode.Normal);
            Scribe_Values.Look(ref isSiegeRaid, "isSiegeRaid", false);
            Scribe_Values.Look(ref isBreachRaid, "isBreachRaid", false);
            Scribe_Values.Look(ref commanderDeathHandled, "commanderDeathHandled", false);
            Scribe_References.Look(ref commandLord, "commandLord");
            Scribe_References.Look(ref engineerLord, "engineerLord");
            Scribe_Deep.Look(ref plan, "plan");
            Scribe_Deep.Look(ref reinforcementManager, "reinforcementManager");
            Scribe_Values.Look(ref waitTicks, "waitTicks", 0);
            Scribe_Values.Look(ref blueprintsCleanedUp, "blueprintsCleanedUp", false);

            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                if (engineers == null) engineers = new List<Pawn>();
                if (guards == null) guards = new List<Pawn>();
                if (plan == null) plan = new FortificationPlan();
                if (reinforcementManager == null) reinforcementManager = new ReinforcementManager();
                reinforcementManager.parentFort = this;
            }
        }
    }
}
