using System.Collections.Generic;
using Verse;

namespace RaidCommanders.Fortification
{
    public enum FortState
    {
        Moving,
        WaitingForMaterials,
        BuildingFrames,
        BreachingOrFinished
    }

    public enum StructureBuildState
    {
        Pending,
        BlueprintPlaced,
        Completed,
        Failed
    }

    public class PlannedStructure : IExposable
    {
        public IntVec3 position;
        public string thingDefName;
        public string stuffDefName;
        public Rot4 rotation;
        public StructureBuildState state;

        public PlannedStructure()
        {
        }

        public PlannedStructure(IntVec3 pos, string thingDef, string stuffDef, Rot4 rot)
        {
            position = pos;
            thingDefName = thingDef;
            stuffDefName = stuffDef;
            rotation = rot;
            state = StructureBuildState.Pending;
        }

        public void ExposeData()
        {
            Scribe_Values.Look(ref position, "position");
            Scribe_Values.Look(ref thingDefName, "thingDefName");
            Scribe_Values.Look(ref stuffDefName, "stuffDefName");
            Scribe_Values.Look(ref rotation, "rotation", Rot4.North);
            Scribe_Values.Look(ref state, "state", StructureBuildState.Pending);
        }
    }

    public class FortificationPlan : IExposable
    {
        public IntVec3 anchorPoint;
        public int halfSize = 6; // 13x13 => -6..+6
        public List<PlannedStructure> structures = new List<PlannedStructure>();
        public bool isValid;

        public void ExposeData()
        {
            Scribe_Values.Look(ref anchorPoint, "anchorPoint");
            Scribe_Values.Look(ref halfSize, "halfSize", 6);
            Scribe_Collections.Look(ref structures, "structures", LookMode.Deep);
            Scribe_Values.Look(ref isValid, "isValid", false);

            if (Scribe.mode == LoadSaveMode.PostLoadInit && structures == null)
            {
                structures = new List<PlannedStructure>();
            }
        }
    }
}
