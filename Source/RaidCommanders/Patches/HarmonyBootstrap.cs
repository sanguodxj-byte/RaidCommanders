using System;
using HarmonyLib;
using Verse;

namespace RaidCommanders.Patches
{
    [StaticConstructorOnStartup]
    public static class HarmonyBootstrap
    {
        public const string HarmonyId = "sanguo.raidcommanders";

        static HarmonyBootstrap()
        {
            try
            {
                Harmony harmony = new Harmony(HarmonyId);
                harmony.PatchAll(typeof(HarmonyBootstrap).Assembly);
                Log.Message("[RaidCommanders] RimWorld 1.7 Harmony patches initialized.");
            }
            catch (Exception ex)
            {
                Log.Error($"[RaidCommanders] Failed to apply Harmony patches: {ex}");
            }
        }
    }
}
