using UnityEngine;
using Verse;

namespace RaidCommanders.Core
{
    public enum RaidCommandMode
    {
        Normal = 0,
        Firm = 1,
        FightToDeath = 2,
        Random = 3
    }

    public class RaidCommandersSettings : ModSettings
    {
        public const int InfiniteWavesValue = 11;
        public const float MinSpawnPoints = 4000f;
        public const float MaxSpawnPoints = 30000f;

        public bool enableMod = true;
        public float commanderSpawnPoints = 5000f;
        public RaidCommandMode commandMode = RaidCommandMode.Normal;

        // Reinforcements
        public float casualtyTriggerRatio = 0.30f;
        public int minReinforcementWaves = 1;
        public int maxReinforcementWaves = 3; // 1..10, 11 = MAX (infinite)
        public float minReinforcementPointsRatio = 0.40f;
        public float maxReinforcementPointsRatio = 0.40f;
        public bool firstWaveImmediate = true;
        public float minReinforcementDelayHours = 1f;
        public float maxReinforcementDelayHours = 6f;

        // Tactics & Fortifications
        public bool enableFortifications = true;
        public bool enableTacticalAI = true;
        public bool debugLogging = false;

        public bool IsInfiniteWaves => maxReinforcementWaves >= InfiniteWavesValue;

        public void ResetToDefaults()
        {
            enableMod = true;
            commanderSpawnPoints = 5000f;
            commandMode = RaidCommandMode.Normal;
            casualtyTriggerRatio = 0.30f;
            minReinforcementWaves = 1;
            maxReinforcementWaves = 3;
            minReinforcementPointsRatio = 0.40f;
            maxReinforcementPointsRatio = 0.40f;
            firstWaveImmediate = true;
            minReinforcementDelayHours = 1f;
            maxReinforcementDelayHours = 6f;
            enableFortifications = true;
            enableTacticalAI = true;
            debugLogging = false;
        }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Values.Look(ref enableMod, "enableMod", true);
            Scribe_Values.Look(ref commanderSpawnPoints, "commanderSpawnPoints", 5000f);
            Scribe_Values.Look(ref commandMode, "commandMode", RaidCommandMode.Normal);
            Scribe_Values.Look(ref casualtyTriggerRatio, "casualtyTriggerRatio", 0.30f);
            Scribe_Values.Look(ref minReinforcementWaves, "minReinforcementWaves", 1);
            Scribe_Values.Look(ref maxReinforcementWaves, "maxReinforcementWaves", 3);
            Scribe_Values.Look(ref minReinforcementPointsRatio, "minReinforcementPointsRatio", 0.40f);
            Scribe_Values.Look(ref maxReinforcementPointsRatio, "maxReinforcementPointsRatio", 0.40f);
            Scribe_Values.Look(ref firstWaveImmediate, "firstWaveImmediate", true);
            Scribe_Values.Look(ref minReinforcementDelayHours, "minReinforcementDelayHours", 1f);
            Scribe_Values.Look(ref maxReinforcementDelayHours, "maxReinforcementDelayHours", 6f);
            Scribe_Values.Look(ref enableFortifications, "enableFortifications", true);
            Scribe_Values.Look(ref enableTacticalAI, "enableTacticalAI", true);
            Scribe_Values.Look(ref debugLogging, "debugLogging", false);

            commanderSpawnPoints = Mathf.Clamp(commanderSpawnPoints, MinSpawnPoints, MaxSpawnPoints);
        }
    }
}
