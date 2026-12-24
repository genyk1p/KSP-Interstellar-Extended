using KSP.Localization;

namespace FNPlugin.Refinery
{
    /// <summary>
    /// The difficulty setting of the gas scoop (todo/scoop-tz.md К5 of the main project, СГ19): on — above the air the big dish collects only while an engine
    /// keeps the orbit (ScoopOrbitKeeping); off — it collects by itself, as in the original Interstellar. A save from before it reads as on.
    /// </summary>
    public class ScoopParameters : GameParameters.CustomParameterNode
    {
        public override string Title => Localizer.Format("#LOC_KSPIE_Scoop_SettingsTitle");
        public override string DisplaySection => "KSP Interstellar";
        public override string Section => "KspInterstellar";
        public override int SectionOrder => 1;
        public override GameParameters.GameMode GameMode => GameParameters.GameMode.ANY;
        public override bool HasPresets => false;

        [GameParameters.CustomParameterUI("#LOC_KSPIE_Scoop_SettingsHonest", toolTip = "#LOC_KSPIE_Scoop_SettingsHonestTip")]
        public bool honestDrag = true;

        /// <summary>On when there is no game to ask (the main menu).</summary>
        public static bool Honest => HighLogic.CurrentGame?.Parameters?.CustomParams<ScoopParameters>()?.honestDrag ?? true;
    }
}
