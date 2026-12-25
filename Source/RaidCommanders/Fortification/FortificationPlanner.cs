using RaidCommanders.Core;
using RimWorld;
using UnityEngine;
using Verse;

namespace RaidCommanders.Fortification
{
    /// <summary>
    /// Plans a 13x13 sandbag command post perimeter with 3-cell openings centered on each
    /// of the 4 sides. Adapts halfSize (6 -> 5 -> 4) if nearby terrain/edges are tight.
    /// </summary>
    public static class FortificationPlanner
    {
        public static FortificationPlan CreateCommandPostPlan(IntVec3 anchor, Map map)
        {
            FortificationPlan plan = new FortificationPlan
            {
                anchorPoint = anchor,
                halfSize = 6
            };

            if (map == null || !anchor.IsValid || !anchor.InBounds(map))
                return plan;

            ThingDef coverDef = DefDatabase<ThingDef>.GetNamedSilentFail("Sandbags")
                ?? DefDatabase<ThingDef>.GetNamedSilentFail("Barricade");
            if (coverDef == null)
                return plan;

            string stuffDefName = coverDef.MadeFromStuff
                ? (coverDef.defName == "Sandbags" ? "Cloth" : "Steel")
                : null;

            // Choose largest feasible square size up to 13x13 (halfSize 6)
            int chosenHalf = ChooseBestHalfSize(anchor, map, coverDef);
            plan.halfSize = chosenHalf;

            for (int dx = -chosenHalf; dx <= chosenHalf; dx++)
            {
                for (int dz = -chosenHalf; dz <= chosenHalf; dz++)
                {
                    bool onBorder = Mathf.Abs(dx) == chosenHalf || Mathf.Abs(dz) == chosenHalf;
                    if (!onBorder)
                        continue;

                    // Leave a 3-cell opening centered on each of the 4 sides (dx in -1..1 or dz in -1..1)
                    bool isNorthSouthOpening = Mathf.Abs(dz) == chosenHalf && Mathf.Abs(dx) <= 1;
                    bool isEastWestOpening = Mathf.Abs(dx) == chosenHalf && Mathf.Abs(dz) <= 1;
                    if (isNorthSouthOpening || isEastWestOpening)
                        continue;

                    IntVec3 cell = new IntVec3(anchor.x + dx, 0, anchor.z + dz);
                    if (CanPlaceCoverAt(cell, coverDef, map))
                    {
                        plan.structures.Add(new PlannedStructure(cell, coverDef.defName, stuffDefName, Rot4.North));
                    }
                }
            }

            plan.isValid = plan.structures.Count >= 8;
            RaidCommandersUtility.DebugLog($"13x13 Command Post plan at {anchor} (half={chosenHalf}): {plan.structures.Count} sandbags, valid={plan.isValid}.");
            return plan;
        }

        private static int ChooseBestHalfSize(IntVec3 anchor, Map map, ThingDef coverDef)
        {
            int[] candidates = { 6, 5, 4 };
            for (int c = 0; c < candidates.Length; c++)
            {
                int half = candidates[c];
                int buildable = 0;
                int totalBorder = 0;

                for (int dx = -half; dx <= half; dx++)
                {
                    for (int dz = -half; dz <= half; dz++)
                    {
                        if (Mathf.Abs(dx) != half && Mathf.Abs(dz) != half)
                            continue;
                        if ((Mathf.Abs(dz) == half && Mathf.Abs(dx) <= 1) || (Mathf.Abs(dx) == half && Mathf.Abs(dz) <= 1))
                            continue;

                        totalBorder++;
                        IntVec3 cell = new IntVec3(anchor.x + dx, 0, anchor.z + dz);
                        if (CanPlaceCoverAt(cell, coverDef, map))
                            buildable++;
                    }
                }

                if (totalBorder > 0 && (float)buildable / totalBorder >= 0.60f)
                    return half;
            }

            return 4;
        }

        private static bool CanPlaceCoverAt(IntVec3 pos, ThingDef def, Map map)
        {
            if (!pos.InBounds(map) || !pos.Standable(map) || pos.Fogged(map))
                return false;

            if (pos.GetEdifice(map) != null)
                return false;

            return GenConstruct.CanPlaceBlueprintAt(def, pos, Rot4.North, map).Accepted;
        }
    }
}
