using System;
using System.Collections.Generic;
using System.Linq;
using FNPlugin.Powermanagement;
using KSP.Localization;

namespace FNPlugin.Resources
{
    class MetallicHydrogenFactory : ResourceSuppliableModule
    {
        public const string Group = "MetallicHydrogenFactory";
        public const string GroupTitle = "MetallicHydrogen Factory";

        [KSPField(isPersistant = true)] public double lastActiveTime;
        [KSPField(isPersistant = true)] public double megajoulesPerSecond;

        [KSPField] public string loopingAnimationName = null;
        [KSPField] public double efficiency = 0.001;
        [KSPField] public double productionRate;
        [KSPField] public string activateTitle = "#LOC_KSPIE_MetallicHydrogenFactory_produce";
        [KSPField] public string outputResourceName = "MtlHydrogen";
        [KSPField] public string inputResourceName = "LqdHydrogen";
        [KSPField] public double powerRequirementMultiplier = 1;

        [KSPField(groupName = Group, groupDisplayName = GroupTitle, guiActive = true, isPersistant = true),
         UI_Toggle(disabledText = "#LOC_KSPIE_MetallicHydrogenFactory_Off", enabledText = "#LOC_KSPIE_MetallicHydrogenFactory_On")]//OffOn
        public bool isActive = false;
        [KSPField(groupName = Group, groupDisplayName = GroupTitle, guiActive = true, isPersistant = true, guiName = "#LOC_KSPIE_MetallicHydrogenFactory_powerPecentage"),
         UI_FloatRange(stepIncrement = 0.5f, maxValue = 100, minValue = 1)]
        public float powerPercentage = 100;
        [KSPField(groupName = Group, groupDisplayName = GroupTitle, guiActive = true, guiName = "#LOC_KSPIE_MetallicHydrogenFactory_productionRate")]
        public string productionRateTxt;
        [KSPField(groupName = Group, groupDisplayName = GroupTitle, guiActive = true, guiActiveEditor = true,
            guiName = "#LOC_KSPIE_MetallicHydrogenFactory_MaximumPowercapacity", guiUnits = "#LOC_KSPIE_Reactor_megawattUnit")]//Maximum Power capacity
        public double powerCapacity = 1000;

        private PartResourceDefinition _liquidHydrogenDefinition;
        private PartResourceDefinition _metallicHydrogenDefinition;
        private ModuleAnimateGeneric _loopingAnimation;
        private string _disabledText;

        public override void OnStart(StartState state)
        {
            _liquidHydrogenDefinition = PartResourceLibrary.Instance.GetDefinition(inputResourceName);
            _metallicHydrogenDefinition = PartResourceLibrary.Instance.GetDefinition(outputResourceName);

            if (state == StartState.Editor)
                return;

            if (!string.IsNullOrEmpty(loopingAnimationName))
                _loopingAnimation = part.FindModulesImplementing<ModuleAnimateGeneric>().SingleOrDefault(m => m.animationName == loopingAnimationName);

            _disabledText = Localizer.Format("#LOC_KSPIE_MetallicHydrogenFactory_disabled");

            Fields[nameof(isActive)].guiName = Localizer.Format(activateTitle);

            // 0: it has not worked yet (a new part, or a ship out of Homestead's store: its craft has no time of the last work)
            if (!isActive || lastActiveTime <= 0)
                return;

            var deltaTime = Planetarium.GetUniversalTime() - lastActiveTime;

            Produce(megajoulesPerSecond, deltaTime);
        }

        public override void OnUpdate()
        {
            if (!isActive)
            {
                productionRateTxt = _disabledText;
                return;
            }

            lastActiveTime = Planetarium.GetUniversalTime();

            double ratePerDay = productionRate * PluginSettings.Config.SecondsInDay;

            if (ratePerDay > 0.1)
            {
                if (ratePerDay > 1000)
                    productionRateTxt = (ratePerDay / 1e3).ToString("0.0000") + " mt/" + Localizer.Format("#LOC_KSPIE_MetallicHydrogenFactory_perday");//day
                else
                    productionRateTxt = (ratePerDay).ToString("0.0000") + " kg/" + Localizer.Format("#LOC_KSPIE_MetallicHydrogenFactory_perday");//day
            }
            else
            {
                if (ratePerDay > 0.1e-3)
                    productionRateTxt = (ratePerDay * 1e3).ToString("0.0000") + " g/" + Localizer.Format("#LOC_KSPIE_MetallicHydrogenFactory_perday");//day
                else
                    productionRateTxt = (ratePerDay * 1e6).ToString("0.0000") + " mg/" + Localizer.Format("#LOC_KSPIE_MetallicHydrogenFactory_perday");//day
            }
        }

        // background (Background/BackgroundConsumers, todo/kspie-rails-warp.md A2): values kept from load until the
        // factory has run in this flight
        private ConfigNode _loadedBackgroundValues;
        private bool _backgroundReady;
        private bool _backgroundErrorLogged;

        private Refinery.TrialOutput _trial;

        /// <summary>Field trials: what the factory stored on this loaded vessel, until Homestead takes it (Refinery.TrialOutput).</summary>
        public Refinery.TrialOutput Trial => _trial ?? (_trial = new Refinery.TrialOutput(this));

        public override void OnLoad(ConfigNode node)
        {
            base.OnLoad(node);
            _loadedBackgroundValues = Background.BackgroundSnapshot.CopyBackgroundValues(node);
            Trial.Load(node);
        }

        public override void OnSave(ConfigNode node)
        {
            base.OnSave(node);
            if (HighLogic.LoadedSceneIsFlight)
                Background.BackgroundSnapshot.Save(this, node, _backgroundReady, _loadedBackgroundValues, SaveBackgroundValues, ref _backgroundErrorLogged);
            Trial.Save(node);   // empty outside flight: nothing written
        }

        /// <summary>
        /// Power at the slider, hydrogen in and metallic hydrogen out per second (FixedUpdate and Produce); all but
        /// the efficiency of the power becomes waste heat.
        /// </summary>
        private void SaveBackgroundValues(ConfigNode node)
        {
            var demand = powerPercentage * 0.01 * powerCapacity * powerRequirementMultiplier;
            var inputs = new List<KeyValuePair<string, double>>();
            var outputs = new List<KeyValuePair<string, double>>();
            if (_liquidHydrogenDefinition != null && _metallicHydrogenDefinition != null && powerRequirementMultiplier > 0
                && _liquidHydrogenDefinition.density > 0 && _metallicHydrogenDefinition.density > 0)
            {
                var tonsPerSecond = demand * efficiency / 1000 / 216 / powerRequirementMultiplier;
                inputs.Add(new KeyValuePair<string, double>(_liquidHydrogenDefinition.name, tonsPerSecond / _liquidHydrogenDefinition.density));
                outputs.Add(new KeyValuePair<string, double>(_metallicHydrogenDefinition.name, tonsPerSecond / _metallicHydrogenDefinition.density));
            }
            // megajoules only, no ElectricCharge (FixedUpdate: ConsumeFnResourcePerSecond)
            // FixedUpdate asks for powerPercentage × min(powerCapacity × multiplier, stable supply)
            Background.BackgroundConsumers.WriteRecipe(node, isActive && outputs.Count > 0, demand, getPowerPriority(),
                Math.Max(0, Math.Min(1, 1 - efficiency)), 0, false, inputs, outputs, nameof(lastActiveTime), powerPercentage * 0.01);
        }

        /// <summary>Fork: MW the factory takes at most at its slider, and the heat of it, for the editor's heat window.</summary>
        internal void EditorHeat(out double powerMW, out double heatMW)
        {
            powerMW = powerPercentage * 0.01 * powerCapacity * powerRequirementMultiplier;
            heatMW = powerMW * Math.Max(0, Math.Min(1, 1 - efficiency));
        }

        public void FixedUpdate()
        {
            if (HighLogic.LoadedSceneIsFlight)
                _backgroundReady = true;

            if (!isActive)
                return;

            if (_loopingAnimation != null && !_loopingAnimation.IsMoving())
                _loopingAnimation.Toggle();

            // first check available hydrogen, and the room for what it is made into
            // (fork: in the tanks Produce takes it from; upstream looked only at those joined to the part)
            part.GetConnectedResourceTotals(_liquidHydrogenDefinition.id, ResourceFlowMode.STAGE_PRIORITY_FLOW, out double amount, out double maxAmount);
            var fullStep = UnitsInTon(powerPercentage * 0.01 * powerCapacity * powerRequirementMultiplier * efficiency) * TimeWarp.fixedDeltaTime;
            var share = Math.Min(RoomShare(_metallicHydrogenDefinition, ResourceFlowMode.STAGE_PRIORITY_FLOW, fullStep / _metallicHydrogenDefinition.density),
                fullStep > 0 ? Math.Min(1, amount * _liquidHydrogenDefinition.density / fullStep) : 1);
            if (share <= 0)
            {
                megajoulesPerSecond = 0;
                productionRate = 0;
                return;
            }

            var availablePower = GetAvailableStableSupply(ResourceSettings.Config.ElectricPowerInMegawatt);
            var resourceBarRatio = GetResourceBarRatio(ResourceSettings.Config.ElectricPowerInMegawatt);

            var effectiveResourceThrottling = resourceBarRatio > 1d / 3d ? 1 : resourceBarRatio * 3;

            var requestedPower = powerPercentage * 0.01 * Math.Min(powerCapacity * powerRequirementMultiplier * share, effectiveResourceThrottling * availablePower);

            var receivedPower = CheatOptions.InfiniteElectricity
                ? requestedPower
                : ConsumeFnResourcePerSecond(requestedPower, ResourceSettings.Config.ElectricPowerInMegawatt);

            megajoulesPerSecond = receivedPower * efficiency;

            // produce wasteheat
            SupplyFnResourcePerSecond(receivedPower * (1 - efficiency), ResourceSettings.Config.WasteHeatInMegawatt);

            Produce(megajoulesPerSecond, TimeWarp.fixedDeltaTime);
        }

        /// <summary>Tonnes of hydrogen pressed a second by this effective power, MW.</summary>
        private double UnitsInTon(double effectivePowerMegajoulesPerSecond) => effectivePowerMegajoulesPerSecond / 1000 / 216 / powerRequirementMultiplier;

        private void Produce(double effectivePowerMegajoulesPerSecond, double fixedDeltaTime)
        {
            var unitsInTon = UnitsInTon(effectivePowerMegajoulesPerSecond);

            var inputResourceInLiter = unitsInTon / _liquidHydrogenDefinition.density * fixedDeltaTime;

            // fork: only as much hydrogen as its metal has room for (upstream took all of it, the rest was lost)
            var room = RoomFor(_metallicHydrogenDefinition, ResourceFlowMode.STAGE_PRIORITY_FLOW);
            inputResourceInLiter = Math.Min(inputResourceInLiter, room * _metallicHydrogenDefinition.density / _liquidHydrogenDefinition.density);

            var consumedResourceInLiters = part.RequestResource(_liquidHydrogenDefinition.id, inputResourceInLiter, ResourceFlowMode.STAGE_PRIORITY_FLOW);

            var consumedMass = consumedResourceInLiters * _liquidHydrogenDefinition.density;

            var outputResourceInLiter = consumedMass / _metallicHydrogenDefinition.density;

            var currentRate = -part.RequestResource(_metallicHydrogenDefinition.id, -outputResourceInLiter, ResourceFlowMode.STAGE_PRIORITY_FLOW);
            Trial.Add(nameof(MetallicHydrogenFactory), _metallicHydrogenDefinition.name, currentRate);   // units stored

            productionRate = 1000 * currentRate * _metallicHydrogenDefinition.density / fixedDeltaTime;
        }
    }
}
