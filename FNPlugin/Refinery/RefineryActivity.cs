using System;
using FNPlugin.Constants;
using UnityEngine;

namespace FNPlugin.Refinery
{
    public enum RefineryType { None = 0, Heating = 1, Cryogenics = 2, Electrolysis = 4, Synthesize = 8 }

    abstract class RefineryActivity: PartModule, IRefineryActivity
    {
        [KSPField(guiActiveEditor = true, guiName = "Size Multiplier")]
        public double sizeModifier = 1;

        public static int labelWidth = 180;
        public static int valueWidth = 180;

        protected Part _part;
        /// <summary>The part's vessel now: a docking or an undocking gives the part another one (upstream kept the one it started on).</summary>
        protected Vessel _vessel => _resources?.Vessel;
        /// <summary>
        /// Every resource read and request of the activity goes here: the part's vessel when loaded, the background
        /// step's ledger on an unloaded vessel (<see cref="InitializeForBackground"/>).
        /// </summary>
        protected RefineryResources _resources;
        protected GUIStyle _bold_label;
        protected GUIStyle _value_label;
        protected GUIStyle _value_label_green;
        protected GUIStyle _value_label_red;
        protected GUIStyle _value_label_number;

        protected string _status = "";
        protected bool _allowOverflow;
        protected double _current_power;
        protected double _current_rate;
        protected double _effectiveMaxPower;

        private BaseEvent _toggleEvent;

        private InterstellarRefineryController _refineryController;

        public double CurrentPower => _current_power;

        /// <summary>
        /// The part of a step's work that what there is (a feed's stock, the room for a product) is enough for, 0..1. Every process
        /// first finds the least of these shares and then takes its feeds: nothing is spent on what cannot be made.
        /// </summary>
        protected static double Share(double has, double needs) => needs > 0 ? Math.Max(0, Math.Min(1, has / needs)) : 1;

        /// <summary>Whether the part's menu offers to start this activity now.</summary>
        protected virtual bool OffersToggle => true;

        public string ActivityName { get; protected set; }
        public string Formula { get; protected set; }

        public double PowerRequirements { get; protected set; }
        public double EnergyPerTon { get; protected set; }

        public virtual RefineryType RefineryType { get; } = RefineryType.None;
        public virtual string Status { get; } = "";

        [KSPEvent(groupDisplayName = InterstellarRefineryController.GroupTitle, groupName = InterstellarRefineryController.Group, guiActive = false, guiName = "Toggle", active = true)]//Toggle RefineryActivity
        public void ToggleWindow()
        {
            if (_refineryController == null)
                return;

            _refineryController.ToggleRefinery(this);
        }

        public abstract void UpdateFrame(double rateMultiplier, double powerFraction, double productionModifier,
            bool allowOverflow, double fixedDeltaTime, bool isStartup = false);

        public abstract bool HasActivityRequirements();

        public abstract void PrintMissingResources();

        public virtual void Initialize(Part localPart, InterstellarRefineryController controller)
        {
            _part = localPart;
            if (_resources == null)
                _resources = new PartRefineryResources(localPart);
            // field trials (TrialOutput): what this activity stores counts under its class name — on a loaded vessel in
            // the controller's counter; in the background the consumer gave _resources its step's own
            _resources.Process = GetType().Name;
            if (controller != null)
                _resources.Trial = controller.Trial;
            _refineryController = controller;

            if (Events != null)
            {
                _toggleEvent = Events[nameof(ToggleWindow)];
                _toggleEvent.guiActive = true;
            }
        }

        /// <summary>
        /// Sets up a fresh instance for an unloaded vessel (Background/BackgroundConsumers): the part is the prefab
        /// (no vessel, no window), resources go through <paramref name="resources"/>.
        /// </summary>
        public void InitializeForBackground(Part prefab, RefineryResources resources)
        {
            _resources = resources;
            Initialize(prefab, null);
        }

        public override void OnUpdate()
        {
            if (_toggleEvent == null || _refineryController == null)
                return;

            var isActive = _refineryController.IsActive(this);

            _toggleEvent.guiActive = isActive || OffersToggle;
            _toggleEvent.guiName = (isActive ? "Stop " : "Start ") + ActivityName;
        }

        public virtual void UpdateGUI()
        {
            if (_bold_label == null)
                _bold_label = new GUIStyle(GUI.skin.label) { fontStyle = FontStyle.Bold, font = PluginHelper.MainFont };
            if (_value_label == null)
                _value_label = new GUIStyle(GUI.skin.label) { font = PluginHelper.MainFont };
            if (_value_label_green == null)
                _value_label_green = new GUIStyle(GUI.skin.label) { font = PluginHelper.MainFont, normal = {textColor = Color.green}};
            if (_value_label_red == null)
                _value_label_red = new GUIStyle(GUI.skin.label) { font = PluginHelper.MainFont, normal = {textColor = Color.red}};
            if (_value_label_number == null)
                _value_label_number = new GUIStyle(GUI.skin.label) { font = PluginHelper.MainFont, alignment = TextAnchor.MiddleRight };
        }

        public override string ToString()
        {
            return ActivityName;
        }

        public override string GetInfo()
        {
            var sb = StringBuilderCache.Acquire();
            sb.AppendLine(ActivityName);

            if (!string.IsNullOrEmpty(Formula))
                sb.AppendLine(Formula);

            double capacity = sizeModifier * PowerRequirements;
            if (capacity > 0)
            {
                sb.Append("Power: ").AppendLine(PluginHelper.GetFormattedPowerString(capacity));

                if (EnergyPerTon > 0.0)
                {
                    sb.Append("Energy: ").Append(PluginHelper.GetFormattedPowerString(EnergyPerTon)).AppendLine("/t");
                    sb.Append("Energy: ").Append((1.0 / EnergyPerTon).ToString("F3")).AppendLine(" t/MW");

                    double production = capacity / EnergyPerTon;
                    sb.Append("Production: ").Append(production.ToString("F3")).AppendLine(" t/sec");
                    sb.Append("Production: ").Append((production * 60.0).ToString("F1")).AppendLine(" t/min");
                    sb.Append("Production: ").Append((production * GameConstants.SECONDS_IN_HOUR).ToString("F0")).AppendLine(" t/hr");
                }
            }

            return sb.ToStringAndRelease();
        }
    }
}
