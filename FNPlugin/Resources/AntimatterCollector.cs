using FNPlugin.Constants;
using FNPlugin.Extensions;
using FNPlugin.Powermanagement;
using System;
using System.Collections.Generic;
using System.Linq;

namespace FNPlugin.Resources
{
    class AntimatterCollector : ResourceSuppliableModule
    {
        public const string Group = "AntimatterCollector";
        public const string GroupTitle = "#LOC_KSPIE_AntimatterCollector_groupName";

        [KSPField(groupName = Group, groupDisplayName = GroupTitle, isPersistant = true, guiActive = true, guiActiveEditor = true, guiName = "#LOC_KSPIE_AntimatterCollector_Collecting"), UI_Toggle(disabledText = "#LOC_KSPIE_AntimatterCollector_Collecting_Off", enabledText = "#LOC_KSPIE_AntimatterCollector_Collecting_On")]//Collecting--Off--On
        public bool active = true;
        [KSPField(groupName = Group, groupDisplayName = GroupTitle, isPersistant = false, guiActive = true, guiName = "#LOC_KSPIE_AntimatterCollector_ParticleFlux")]//Antimatter Flux
        public string ParticleFlux;
        [KSPField(groupName = Group, groupDisplayName = GroupTitle, isPersistant = false, guiActive = true, guiName = "#LOC_KSPIE_AntimatterCollector_CollectionRate", guiFormat = "F4", guiUnits = " mg/hour")]//Rate
        public double collectionRate;
        [KSPField(groupName = Group, groupDisplayName = GroupTitle, isPersistant = false, guiActiveEditor = true, guiName = "#LOC_KSPIE_AntimatterCollector_CollectionMultiplier")]//Collection Multiplier
        public double collectionMultiplier = 1;
        [KSPField(groupName = Group, groupDisplayName = GroupTitle, isPersistant = false, guiActive = true, guiName = "#LOC_KSPIE_AntimatterCollector_CelestrialBodyFieldStrengthMod", guiFormat = "F2")]//Field Strength Multiplier
        public double celestrialBodyFieldStrengthMod = 1;
        [KSPField(isPersistant = true)]
        public double last_active_time;
        [KSPField(groupName = Group, groupDisplayName = GroupTitle, isPersistant = true, guiActive = true, guiName = "#LOC_KSPIE_AntimatterCollector_CanCollect")]//Can collect
        public bool canCollect = true;
        [KSPField(groupName = Group, groupDisplayName = GroupTitle, isPersistant = true, guiActive = true, guiName = "#LOC_KSPIE_AntimatterCollector_PowerReqKW", guiUnits = " KW")]//Power Usage
        public double powerReqKW;
        [KSPField(isPersistant = true, guiActive = false)]
        public double flux;

        private PartResourceDefinition _antimatterDef;
        private ModuleAnimateGeneric _moduleAnimateGeneric;
        private CelestialBody _homeworld;

        private double _effectiveFlux;
        private double _offlineResource;

        public override void OnStart(PartModule.StartState state)
        {
            _antimatterDef = PartResourceLibrary.Instance.GetDefinition(ResourceSettings.Config.AntiProtium);

            _moduleAnimateGeneric = part.FindModuleImplementing<ModuleAnimateGeneric>();

            powerReqKW = Math.Pow(collectionMultiplier, 0.9);

            if (state == StartState.Editor) return;

            _homeworld = FlightGlobals.fetch.bodies.First(m => m.isHomeWorld == true);

            if (last_active_time == 0 || !(vessel.orbit.eccentricity < 1) || !active || !canCollect) return;

            var vesselAvgAlt = (vessel.orbit.ApA + vessel.orbit.PeA) / 2;
            flux = collectionMultiplier * 0.5 * (vessel.mainBody.GetBeltAntiparticles(_homeworld, vesselAvgAlt, vessel.orbit.inclination) + vessel.mainBody.GetBeltAntiparticles(_homeworld, vesselAvgAlt, 0.0));
            var timeDiff = Planetarium.GetUniversalTime() - last_active_time;
            _offlineResource = timeDiff * flux;
        }

        public override void OnUpdate()
        {
            var lat = vessel.mainBody.GetLatitude(this.vessel.GetWorldPos3D());
            celestrialBodyFieldStrengthMod = MagneticFieldDefinitionsHandler.GetMagneticFieldDefinitionForBody(vessel.mainBody).StrengthMult;
            flux = collectionMultiplier * vessel.mainBody.GetBeltAntiparticles(_homeworld, vessel.altitude, lat);
            ParticleFlux = flux.ToString("E");
            collectionRate = _effectiveFlux * PluginSettings.Config.SecondsInHour;
            canCollect = _moduleAnimateGeneric == null ? true :  _moduleAnimateGeneric.GetScalar == 1;
        }

        // background (Background/BackgroundConsumers, todo/kspie-rails-warp.md A2): values kept from load until the
        // collector has run in this flight
        private ConfigNode _loadedBackgroundValues;
        private bool _backgroundReady;
        private bool _backgroundErrorLogged;

        public override void OnLoad(ConfigNode node)
        {
            base.OnLoad(node);
            _loadedBackgroundValues = Background.BackgroundSnapshot.CopyBackgroundValues(node);
        }

        public override void OnSave(ConfigNode node)
        {
            base.OnSave(node);
            if (HighLogic.LoadedSceneIsFlight)
                Background.BackgroundSnapshot.Save(this, node, _backgroundReady, _loadedBackgroundValues, SaveBackgroundValues, ref _backgroundErrorLogged);
        }

        /// <summary>
        /// Antimatter collected per second at full power, averaged over the orbit as the catch-up in OnStart does it
        /// (mean altitude, half at the orbit's inclination, half at the equator).
        /// </summary>
        private void SaveBackgroundValues(ConfigNode node)
        {
            var outputs = new List<KeyValuePair<string, double>>();
            var active = this.active && canCollect && _antimatterDef != null && _homeworld != null && vessel.orbit.eccentricity < 1;
            if (active)
            {
                var vesselAvgAlt = (vessel.orbit.ApA + vessel.orbit.PeA) / 2;
                var averageFlux = collectionMultiplier * 0.5 * (vessel.mainBody.GetBeltAntiparticles(_homeworld, vesselAvgAlt, vessel.orbit.inclination)
                    + vessel.mainBody.GetBeltAntiparticles(_homeworld, vesselAvgAlt, 0.0));
                if (averageFlux > 0 && !double.IsInfinity(averageFlux))
                    outputs.Add(new KeyValuePair<string, double>(_antimatterDef.name, averageFlux));
            }
            // FixedUpdate: ConsumeMegawatts with ElectricCharge allowed
            Background.BackgroundConsumers.WriteRecipe(node, active && outputs.Count > 0, powerReqKW / GameConstants.ecPerMJ,
                getPowerPriority(), 0, 0, true, null, outputs, nameof(last_active_time));
        }

        public void FixedUpdate()
        {
            if (!HighLogic.LoadedSceneIsFlight) return;
            _backgroundReady = true;

            if (!active || !canCollect)
            {
                _effectiveFlux = 0;
                return;
            }

            // fork: nowhere to put it — no power taken; the time away is not carried over to when there is room
            var share = RoomShare(_antimatterDef, ResourceFlowMode.STACK_PRIORITY_SEARCH, flux * TimeWarp.fixedDeltaTime + _offlineResource);
            if (share <= 0)
            {
                _effectiveFlux = 0;
                _offlineResource = 0;
                last_active_time = Planetarium.GetUniversalTime();
                return;
            }

            double receivedPowerKW = ConsumeMegawatts(powerReqKW * share / GameConstants.ecPerMJ, true, false, true) * GameConstants.ecPerMJ;
            double powerRatio = powerReqKW > 0.0 ? receivedPowerKW / powerReqKW : 0.0;

            _effectiveFlux = powerRatio * flux;
            part.RequestResource(_antimatterDef.id, -_effectiveFlux * TimeWarp.fixedDeltaTime - _offlineResource, ResourceFlowMode.STACK_PRIORITY_SEARCH);
            _offlineResource = 0;
            last_active_time = Planetarium.GetUniversalTime();
        }

        public override int getPowerPriority()
        {
            return 4;
        }

        public override string getResourceManagerDisplayName()
        {
            // use identical names so it will be grouped together
            return part.partInfo.title;
        }

    }
}
