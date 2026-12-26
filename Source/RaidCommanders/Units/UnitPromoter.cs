using System.Collections.Generic;
using RaidCommanders.Core;
using RimWorld;
using UnityEngine;
using Verse;

namespace RaidCommanders.Units
{
    public struct RoleQuota
    {
        public int Commanders;
        public int Guards;
        public int Engineers;
        public int Medics;
        public int Snipers;
        public int Scouts;
    }

    /// <summary>
    /// Promotes existing humanlike raid pawns into tactical roles so special units
    /// strictly occupy normal raid points without inflating enemy headcount.
    /// </summary>
    public static class UnitPromoter
    {
        public static RoleQuota ComputeQuota(float raidPoints, bool isSiegeRaid)
        {
            RoleQuota q = new RoleQuota
            {
                Commanders = 1,
                Guards = 3
            };

            // 工程兵：5000点1名，每增加2000点增加1名，最高3名
            int engExtra = raidPoints > 5000f ? Mathf.FloorToInt((raidPoints - 5000f) / 2000f) : 0;
            q.Engineers = Mathf.Clamp(1 + engExtra, 1, 3);

            // 医疗兵：5000点1名；7000点2名；8000点3名；10000点4名；之后每+2000点+1名，最高5名
            if (raidPoints >= 12000f) q.Medics = 5;
            else if (raidPoints >= 10000f) q.Medics = 4;
            else if (raidPoints >= 8000f) q.Medics = 3;
            else if (raidPoints >= 7000f) q.Medics = 2;
            else q.Medics = 1;

            // 狙击手：5000点1名；8000点2名；9000~10000点3名；之后每+2000点+1名，最高5名
            if (raidPoints >= 14000f) q.Snipers = 5;
            else if (raidPoints >= 12000f) q.Snipers = 4;
            else if (raidPoints >= 9000f) q.Snipers = 3;
            else if (raidPoints >= 8000f) q.Snipers = 2;
            else q.Snipers = 1;

            // 侦查员：仅出现在迫击炮袭击
            q.Scouts = isSiegeRaid ? 1 : 0;

            return q;
        }

        public static void PromoteToRole(Pawn pawn, UnitRole role, int indexOneBased, Faction faction)
        {
            if (pawn == null || pawn.Dead)
                return;

            switch (role)
            {
                case UnitRole.Commander:
                    ConfigureCommander(pawn, indexOneBased, faction);
                    break;
                case UnitRole.Guard:
                    ConfigureGuard(pawn, indexOneBased);
                    break;
                case UnitRole.Engineer:
                    ConfigureEngineer(pawn, indexOneBased);
                    break;
                case UnitRole.Medic:
                    ConfigureMedic(pawn, indexOneBased);
                    break;
                case UnitRole.Sniper:
                    ConfigureSniper(pawn, indexOneBased, faction);
                    break;
                case UnitRole.Scout:
                    ConfigureScout(pawn, indexOneBased);
                    break;
            }
        }

        private static void ConfigureCommander(Pawn pawn, int idx, Faction faction)
        {
            RaidCommandersUtility.ApplyNumberedRoleName(pawn, "RC_RoleCommander", idx);
            SetMinSkill(pawn, SkillDefOf.Shooting, 20);
            SetMinSkill(pawn, SkillDefOf.Melee, 20);
            SetUnrecruitable(pawn);
            RaidCommandersUtility.AddHediffSafe(pawn, RaidCommandersDefOf.RC_CommanderBuff);

            // 确保至少拥有一把远程枪械
            EnsureRangedGun(pawn, "Gun_AssaultRifle");

            // 背包配发近战武器（默认单分子剑，若无 Royalty 则回退至玻璃钢长剑）
            ThingDef meleeDef = DefDatabase<ThingDef>.GetNamedSilentFail("MeleeWeapon_MonoSword")
                ?? DefDatabase<ThingDef>.GetNamedSilentFail("MeleeWeapon_LongSword");
            if (meleeDef != null && pawn.inventory?.innerContainer != null)
            {
                ThingDef stuff = meleeDef.MadeFromStuff ? (DefDatabase<ThingDef>.GetNamedSilentFail("Plasteel") ?? ThingDefOf.Steel) : null;
                ThingWithComps sword = ThingMaker.MakeThing(meleeDef, stuff) as ThingWithComps;
                if (sword != null)
                {
                    sword.TryGetComp<CompQuality>()?.SetQuality(QualityCategory.Masterwork, ArtGenerationContext.Outsider);
                    sword.TryGetComp<CompBiocodable>()?.CodeFor(pawn);
                    pawn.inventory.innerContainer.TryAdd(sword);
                }
            }
        }

        private static void ConfigureGuard(Pawn pawn, int idx)
        {
            RaidCommandersUtility.ApplyNumberedRoleName(pawn, "RC_RoleGuard", idx);
            SetMinSkill(pawn, SkillDefOf.Shooting, 20);
            SetMinSkill(pawn, SkillDefOf.Melee, 20);
            SetUnrecruitable(pawn);
            RaidCommandersUtility.AddHediffSafe(pawn, RaidCommandersDefOf.RC_GuardBuff);
            EnsureRangedGun(pawn, "Gun_AssaultRifle");
        }

        private static void ConfigureEngineer(Pawn pawn, int idx)
        {
            RaidCommandersUtility.ApplyNumberedRoleName(pawn, "RC_RoleEngineer", idx);
            SetMinSkill(pawn, SkillDefOf.Construction, 20);
            if (pawn.workSettings != null)
            {
                pawn.workSettings.EnableAndInitialize();
                // Disable all unrelated work types (especially Firefighter) so Engineers focus strictly on construction
                List<WorkTypeDef> allWorkTypes = DefDatabase<WorkTypeDef>.AllDefsListForReading;
                for (int i = 0; i < allWorkTypes.Count; i++)
                {
                    WorkTypeDef wt = allWorkTypes[i];
                    if (wt != null && !pawn.WorkTypeIsDisabled(wt))
                        pawn.workSettings.SetPriority(wt, 0);
                }
                if (!pawn.WorkTypeIsDisabled(WorkTypeDefOf.Construction))
                    pawn.workSettings.SetPriority(WorkTypeDefOf.Construction, 1);
                if (!pawn.WorkTypeIsDisabled(WorkTypeDefOf.Hauling))
                    pawn.workSettings.SetPriority(WorkTypeDefOf.Hauling, 2);
            }
            RaidCommandersUtility.AddHediffSafe(pawn, RaidCommandersDefOf.RC_EngineerBuff);
            EnsureRangedGun(pawn, "Gun_HeavySMG");
        }

        private static void ConfigureMedic(Pawn pawn, int idx)
        {
            RaidCommandersUtility.ApplyNumberedRoleName(pawn, "RC_RoleMedic", idx);
            SetMinSkill(pawn, SkillDefOf.Medicine, 20);
            if (pawn.workSettings != null)
            {
                pawn.workSettings.EnableAndInitialize();
                if (!pawn.WorkTypeIsDisabled(WorkTypeDefOf.Doctor))
                    pawn.workSettings.SetPriority(WorkTypeDefOf.Doctor, 1);
            }
            RaidCommandersUtility.AddHediffSafe(pawn, RaidCommandersDefOf.RC_MedicBuff);
        }

        private static void ConfigureSniper(Pawn pawn, int idx, Faction faction)
        {
            RaidCommandersUtility.ApplyNumberedRoleName(pawn, "RC_RoleSniper", idx);
            SetMinSkill(pawn, SkillDefOf.Shooting, 20);
            // 策划要求：不给予特殊属性 BUFF，仅打身份标记
            RaidCommandersUtility.AddHediffSafe(pawn, RaidCommandersDefOf.RC_SniperTag);
            EquipSniperWeapon(pawn, faction);
        }

        private static void ConfigureScout(Pawn pawn, int idx)
        {
            RaidCommandersUtility.ApplyNumberedRoleName(pawn, "RC_RoleScout", idx);
            // 策划要求：其余与正常袭击者无异
            RaidCommandersUtility.AddHediffSafe(pawn, RaidCommandersDefOf.RC_ScoutTag);
        }

        private static void EnsureRangedGun(Pawn pawn, string fallbackDefName)
        {
            if (pawn.equipment == null)
                return;

            ThingWithComps primary = pawn.equipment.Primary;
            if (primary != null && primary.def != null && primary.def.IsRangedWeapon)
                return;

            ThingDef gunDef = DefDatabase<ThingDef>.GetNamedSilentFail(fallbackDefName)
                ?? DefDatabase<ThingDef>.GetNamedSilentFail("Gun_BoltActionRifle");
            if (gunDef == null)
                return;

            if (primary != null)
            {
                pawn.equipment.Remove(primary);
                primary.Destroy(DestroyMode.Vanish);
            }

            ThingWithComps gun = ThingMaker.MakeThing(gunDef) as ThingWithComps;
            if (gun != null)
            {
                gun.TryGetComp<CompQuality>()?.SetQuality(QualityCategory.Good, ArtGenerationContext.Outsider);
                pawn.equipment.AddEquipment(gun);
            }
        }

        private static void EquipSniperWeapon(Pawn pawn, Faction faction)
        {
            if (pawn.equipment == null)
                return;

            ThingWithComps current = pawn.equipment.Primary;
            if (current != null && current.def != null && current.def.IsRangedWeapon)
            {
                float curRange = current.def.Verbs != null && current.def.Verbs.Count > 0 ? current.def.Verbs[0].range : 0f;
                if (curRange >= 38f)
                    return; // Already carries a long-range sniper weapon from faction/race
            }

            ThingDef sniperDef = DefDatabase<ThingDef>.GetNamedSilentFail("Gun_SniperRifle");
            if (sniperDef == null)
                return;

            if (current != null)
            {
                pawn.equipment.Remove(current);
                current.Destroy(DestroyMode.Vanish);
            }

            ThingWithComps sniper = ThingMaker.MakeThing(sniperDef) as ThingWithComps;
            if (sniper != null)
            {
                sniper.TryGetComp<CompQuality>()?.SetQuality(QualityCategory.Good, ArtGenerationContext.Outsider);
                pawn.equipment.AddEquipment(sniper);
            }
        }

        private static void SetMinSkill(Pawn pawn, SkillDef skillDef, int minLevel)
        {
            if (pawn?.skills == null || skillDef == null)
                return;

            SkillRecord record = pawn.skills.GetSkill(skillDef);
            if (record != null && !record.TotallyDisabled)
            {
                record.Level = Mathf.Max(record.Level, minLevel);
            }
        }

        private static void SetUnrecruitable(Pawn pawn)
        {
            if (pawn?.guest != null)
            {
                pawn.guest.Recruitable = false;
            }
        }
    }
}
