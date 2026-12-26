using System;
using System.Collections.Generic;
using RimWorld;
using Verse;
using Verse.AI.Group;

namespace RaidCommanders.Core
{
    public static class RaidCommandersUtility
    {
        private static readonly string[] ExcludedFactionKeywords =
        {
            "mech", "insect", "bug", "entity", "horax",
            "ghoul", "shambler", "fleshbeast", "mutant", "anomaly", "animal"
        };

        /// <summary>
        /// Re-entrancy guard for all internal LordMaker.MakeNewLord calls
        /// (command post defend, engineer construction/breach, death charge, retreat, rally, reinforcements)
        /// so they NEVER re-trigger Patch_LordMaker_MakeNewLord or cause false commander succession.
        /// </summary>
        public static bool IsInternalLordCreation { get; private set; }

        public static Lord CreateInternalLord(Faction faction, LordJob lordJob, Map map, IEnumerable<Pawn> startingPawns = null)
        {
            bool prev = IsInternalLordCreation;
            try
            {
                IsInternalLordCreation = true;
                return LordMaker.MakeNewLord(faction, lordJob, map, startingPawns);
            }
            finally
            {
                IsInternalLordCreation = prev;
            }
        }

        public static void DebugLog(string message)
        {
            if (RaidCommandersMod.Settings != null && RaidCommandersMod.Settings.debugLogging)
            {
                Log.Message($"[RaidCommanders] {message}");
            }
        }

        public static bool IsEligibleHostileIndustrialHumanFaction(Faction faction)
        {
            if (faction == null || faction.IsPlayer || faction.Hidden)
                return false;

            if (faction.def == null || !faction.def.humanlikeFaction)
                return false;

            if (faction.def.techLevel < TechLevel.Industrial)
                return false;

            if (!faction.HostileTo(Faction.OfPlayer))
                return false;

            string defLower = faction.def.defName.ToLowerInvariant();
            for (int i = 0; i < ExcludedFactionKeywords.Length; i++)
            {
                if (defLower.Contains(ExcludedFactionKeywords[i]))
                    return false;
            }

            return true;
        }

        public static bool IsSupportedVanillaRaidJob(string jobTypeName, out bool isSiege, out bool isBreach)
        {
            isSiege = false;
            isBreach = false;
            if (string.IsNullOrEmpty(jobTypeName))
                return false;

            if (jobTypeName.IndexOf("Siege", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                isSiege = true;
                return true;
            }

            if (jobTypeName.IndexOf("Breach", StringComparison.OrdinalIgnoreCase) >= 0 ||
                jobTypeName.IndexOf("Sapper", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                isBreach = true;
                return true;
            }

            if (jobTypeName == "LordJob_AssaultColony" ||
                jobTypeName == "LordJob_StageThenAttack")
            {
                return true;
            }

            return false;
        }

        public static bool IsCommander(Pawn pawn)
        {
            return pawn?.health?.hediffSet != null
                && RaidCommandersDefOf.RC_CommanderBuff != null
                && pawn.health.hediffSet.HasHediff(RaidCommandersDefOf.RC_CommanderBuff);
        }

        public static bool IsGuard(Pawn pawn)
        {
            return pawn?.health?.hediffSet != null
                && RaidCommandersDefOf.RC_GuardBuff != null
                && pawn.health.hediffSet.HasHediff(RaidCommandersDefOf.RC_GuardBuff);
        }

        public static bool IsEngineer(Pawn pawn)
        {
            return pawn?.health?.hediffSet != null
                && RaidCommandersDefOf.RC_EngineerBuff != null
                && pawn.health.hediffSet.HasHediff(RaidCommandersDefOf.RC_EngineerBuff);
        }

        public static bool IsMedic(Pawn pawn)
        {
            return pawn?.health?.hediffSet != null
                && RaidCommandersDefOf.RC_MedicBuff != null
                && pawn.health.hediffSet.HasHediff(RaidCommandersDefOf.RC_MedicBuff);
        }

        public static bool IsSniper(Pawn pawn)
        {
            return pawn?.health?.hediffSet != null
                && RaidCommandersDefOf.RC_SniperTag != null
                && pawn.health.hediffSet.HasHediff(RaidCommandersDefOf.RC_SniperTag);
        }

        public static bool IsScout(Pawn pawn)
        {
            return pawn?.health?.hediffSet != null
                && RaidCommandersDefOf.RC_ScoutTag != null
                && pawn.health.hediffSet.HasHediff(RaidCommandersDefOf.RC_ScoutTag);
        }

        public static bool HasAnySpecialRole(Pawn pawn)
        {
            return IsCommander(pawn) || IsGuard(pawn) || IsEngineer(pawn)
                || IsMedic(pawn) || IsSniper(pawn) || IsScout(pawn);
        }

        public static bool HasActiveCommanderOnMap(Map map, Faction faction)
        {
            if (map?.mapPawns == null || faction == null)
                return false;

            IReadOnlyList<Pawn> allPawns = map.mapPawns.AllPawnsSpawned;
            for (int i = 0; i < allPawns.Count; i++)
            {
                Pawn p = allPawns[i];
                if (p != null && !p.Dead && !p.IsPrisoner && p.Faction == faction && IsCommander(p))
                    return true;
            }

            return false;
        }

        /// <summary>
        /// Updates pawn short label/nickname to role name (e.g. "医疗兵", "医疗兵2")
        /// while preserving NameTriple so vanilla relation workers casting to NameTriple never throw.
        /// </summary>
        public static void ApplyNumberedRoleName(Pawn pawn, string roleKey, int indexOneBased)
        {
            if (pawn == null)
                return;

            string baseTitle = roleKey.Translate();
            string finalName = indexOneBased <= 1 ? baseTitle : $"{baseTitle}{indexOneBased}";
            if (pawn.Name is NameTriple triple)
                pawn.Name = new NameTriple(triple.First, finalName, triple.Last);
            else
                pawn.Name = new NameSingle(finalName);
        }

        public static void AddHediffSafe(Pawn pawn, HediffDef def, float? severity = null)
        {
            if (pawn?.health == null || def == null)
                return;

            Hediff existing = pawn.health.hediffSet?.GetFirstHediffOfDef(def);
            if (existing != null)
            {
                if (severity.HasValue)
                    existing.Severity = severity.Value;
                return;
            }

            Hediff hediff = HediffMaker.MakeHediff(def, pawn);
            if (severity.HasValue)
                hediff.Severity = severity.Value;

            pawn.health.AddHediff(hediff);
        }
    }
}
