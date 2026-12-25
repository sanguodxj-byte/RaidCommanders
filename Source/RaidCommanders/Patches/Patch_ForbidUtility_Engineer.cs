using HarmonyLib;
using RaidCommanders.Core;
using RimWorld;
using Verse;

namespace RaidCommanders.Patches
{
    /// <summary>
    /// Allows hostile Combat Engineers to haul & build with sandbag supplies that are
    /// marked Forbidden (so player colonists and player lifter mechs never run out to pick them up).
    /// </summary>
    [HarmonyPatch(typeof(ForbidUtility), nameof(ForbidUtility.IsForbidden), new[] { typeof(Thing), typeof(Pawn) })]
    public static class Patch_ForbidUtility_Engineer
    {
        public static void Postfix(Thing t, Pawn pawn, ref bool __result)
        {
            if (!__result || pawn == null || pawn.Faction == null || pawn.Faction.IsPlayer)
                return;

            if (RaidCommandersUtility.IsEngineer(pawn))
            {
                __result = false;
            }
        }
    }
}
