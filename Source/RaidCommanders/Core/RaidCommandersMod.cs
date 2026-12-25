using UnityEngine;
using Verse;

namespace RaidCommanders.Core
{
    public class RaidCommandersMod : Mod
    {
        public static RaidCommandersSettings Settings { get; private set; }

        private Vector2 _scrollPosition = Vector2.zero;

        public RaidCommandersMod(ModContentPack content) : base(content)
        {
            Settings = GetSettings<RaidCommandersSettings>();
        }

        public override string SettingsCategory()
        {
            return "RC_SettingsCategory".Translate();
        }

        public static string GetCommandModeLabel(RaidCommandMode mode)
        {
            switch (mode)
            {
                case RaidCommandMode.Normal: return "RC_CommandMode_Normal".Translate();
                case RaidCommandMode.Firm: return "RC_CommandMode_Firm".Translate();
                case RaidCommandMode.FightToDeath: return "RC_CommandMode_FightToDeath".Translate();
                default: return "RC_CommandMode_Random".Translate();
            }
        }

        public override void DoSettingsWindowContents(Rect inRect)
        {
            Rect viewRect = new Rect(0f, 0f, inRect.width - 20f, 760f);
            Widgets.BeginScrollView(inRect, ref _scrollPosition, viewRect);

            Listing_Standard list = new Listing_Standard();
            list.Begin(viewRect);

            list.CheckboxLabeled("RC_SettingsEnableMod".Translate(), ref Settings.enableMod);
            list.GapLine();

            list.Label("RC_SettingsSpawnPoints".Translate(Mathf.RoundToInt(Settings.commanderSpawnPoints)));
            Color prevColor = GUI.color;
            GUI.color = Color.gray;
            list.Label("RC_SettingsSpawnPointsHint".Translate());
            GUI.color = prevColor;
            Settings.commanderSpawnPoints = Mathf.Round(list.Slider(Settings.commanderSpawnPoints, RaidCommandersSettings.MinSpawnPoints, RaidCommandersSettings.MaxSpawnPoints) / 250f) * 250f;

            if (list.ButtonText("RC_SettingsCommandMode".Translate(GetCommandModeLabel(Settings.commandMode))))
            {
                int next = ((int)Settings.commandMode + 1) % 4;
                Settings.commandMode = (RaidCommandMode)next;
            }

            list.GapLine();
            Text.Font = GameFont.Medium;
            list.Label("RC_SettingsHeaderReinforcement".Translate());
            Text.Font = GameFont.Small;

            list.Label("RC_SettingsCasualtyRatio".Translate(Mathf.RoundToInt(Settings.casualtyTriggerRatio * 100f)));
            Settings.casualtyTriggerRatio = Mathf.Round(list.Slider(Settings.casualtyTriggerRatio, 0.15f, 0.75f) * 20f) / 20f;

            string minWaveStr = Settings.minReinforcementWaves >= RaidCommandersSettings.InfiniteWavesValue
                ? "RC_SettingsWavesMaxInfinite".Translate().ToString()
                : Settings.minReinforcementWaves.ToString();
            list.Label("RC_SettingsWavesMin".Translate(minWaveStr));
            Settings.minReinforcementWaves = Mathf.RoundToInt(list.Slider(Settings.minReinforcementWaves, 1f, RaidCommandersSettings.InfiniteWavesValue));

            string maxWaveStr = Settings.maxReinforcementWaves >= RaidCommandersSettings.InfiniteWavesValue
                ? "RC_SettingsWavesMaxInfinite".Translate().ToString()
                : Settings.maxReinforcementWaves.ToString();
            list.Label("RC_SettingsWavesMax".Translate(maxWaveStr));
            Settings.maxReinforcementWaves = Mathf.RoundToInt(list.Slider(Settings.maxReinforcementWaves, 1f, RaidCommandersSettings.InfiniteWavesValue));
            if (Settings.maxReinforcementWaves < Settings.minReinforcementWaves)
                Settings.maxReinforcementWaves = Settings.minReinforcementWaves;

            list.Label("RC_SettingsPointsMin".Translate(Mathf.RoundToInt(Settings.minReinforcementPointsRatio * 100f)));
            Settings.minReinforcementPointsRatio = Mathf.Round(list.Slider(Settings.minReinforcementPointsRatio, 0.30f, 1.00f) * 20f) / 20f;

            list.Label("RC_SettingsPointsMax".Translate(Mathf.RoundToInt(Settings.maxReinforcementPointsRatio * 100f)));
            Settings.maxReinforcementPointsRatio = Mathf.Round(list.Slider(Settings.maxReinforcementPointsRatio, 0.30f, 1.00f) * 20f) / 20f;
            if (Settings.maxReinforcementPointsRatio < Settings.minReinforcementPointsRatio)
                Settings.maxReinforcementPointsRatio = Settings.minReinforcementPointsRatio;

            list.CheckboxLabeled("RC_SettingsFirstWaveImmediate".Translate(), ref Settings.firstWaveImmediate);

            list.Label("RC_SettingsDelayMin".Translate(Settings.minReinforcementDelayHours.ToString("0.0")));
            Settings.minReinforcementDelayHours = Mathf.Round(list.Slider(Settings.minReinforcementDelayHours, 0f, 6f) * 2f) / 2f;

            list.Label("RC_SettingsDelayMax".Translate(Settings.maxReinforcementDelayHours.ToString("0.0")));
            Settings.maxReinforcementDelayHours = Mathf.Round(list.Slider(Settings.maxReinforcementDelayHours, 0f, 6f) * 2f) / 2f;
            if (Settings.maxReinforcementDelayHours < Settings.minReinforcementDelayHours)
                Settings.maxReinforcementDelayHours = Settings.minReinforcementDelayHours;

            list.GapLine();
            Text.Font = GameFont.Medium;
            list.Label("RC_SettingsHeaderTactics".Translate());
            Text.Font = GameFont.Small;

            list.CheckboxLabeled("RC_SettingsEnableFortifications".Translate(), ref Settings.enableFortifications);
            list.CheckboxLabeled("RC_SettingsEnableTacticalAI".Translate(), ref Settings.enableTacticalAI);
            list.CheckboxLabeled("RC_SettingsDebugLogging".Translate(), ref Settings.debugLogging);

            list.Gap(10f);
            if (list.ButtonText("RC_SettingsResetDefaults".Translate()))
            {
                Settings.ResetToDefaults();
            }

            list.End();
            Widgets.EndScrollView();

            base.DoSettingsWindowContents(inRect);
        }
    }
}
