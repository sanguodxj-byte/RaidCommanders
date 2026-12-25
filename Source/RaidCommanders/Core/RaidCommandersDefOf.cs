using RimWorld;
using Verse;

namespace RaidCommanders.Core
{
    [DefOf]
    public static class RaidCommandersDefOf
    {
        public static HediffDef RC_CommanderBuff;
        public static HediffDef RC_GuardBuff;
        public static HediffDef RC_EngineerBuff;
        public static HediffDef RC_MedicBuff;
        public static HediffDef RC_SniperTag;
        public static HediffDef RC_ScoutTag;

        static RaidCommandersDefOf()
        {
            DefOfHelper.EnsureInitializedInCtor(typeof(RaidCommandersDefOf));
        }
    }
}
