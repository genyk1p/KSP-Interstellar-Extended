using CommNet;
using FNPlugin.Constants;
using FNPlugin.Powermanagement;
using FNPlugin.Resources;
using KSP.Localization;
using System;
using UnityEngine;

namespace FNPlugin.Science
{
    public class AIHome : PartModule
    {
        [KSPField(isPersistant = true)]
        public double AIMoveInTime;

        // Maximum loss of reputation from destroying the AI's home.
        [KSPField]
        public float destructionPenaltyMax = 15;

        private void OnJustAboutToBeDestroyed()
        {
            if (!HighLogic.LoadedSceneIsFlight) return;

            // Has the AI moved in yet?
            if (AIMoveInTime == 0) return;

            // Transfer the AI away from the ship, just in time for it to watch
            // it's home to be destroyed.

            DestroyAIsHome();
        }

        public override void OnStart(PartModule.StartState state)
        {
            if (state == StartState.Editor) return;

            // ensure it's called only once.
            part.OnJustAboutToBeDestroyed -= OnJustAboutToBeDestroyed;
            part.OnJustAboutToBeDestroyed += OnJustAboutToBeDestroyed;
        }

        public void DestroyAIsHome()
        {
            double delta = Planetarium.GetUniversalTime() - AIMoveInTime;
            float penalty = (float)Math.Min(destructionPenaltyMax, (delta * 0.01));

            // Destroying peoples homes is never a good look.

            Reputation.Instance.AddReputation(-penalty, TransactionReasons.VesselLoss);
            Debug.Log($"[KSPI]: Destroyed AI HOME: removing {penalty} points of reputation");
        }

        public void NewHome()
        {
            // Let's throw a welcoming party for the AI to his new home! Everyone is invited, and is at
            AIMoveInTime = Planetarium.GetUniversalTime();
        }
    }

    /// <summary>
    /// The mind of a vessel: control without a crew, the link, the relay and the control of the telescope. It collects no science: an upgraded core made up to 167 points at every body and in
    /// every situation by itself, also far away, past the science of Kerbalism (todo/kspie-instant-science-tz.md of the main project, 2026-12-31). So it is no container of data any more; what
    /// old saves keep of it is not read.
    /// </summary>
    class ComputerCore : ResourceSuppliableModule, ITelescopeController, IUpgradeableModule, CommNet.ICommNetControlSource, IRelayEnabler
    {
        // Persistent
        [KSPField(isPersistant = true, guiActive = true, guiName = "#LOC_KSPIE_ComputerCore_Name")]//Name
        public string nameStr = "";
        [KSPField(isPersistant = true, guiName = "#LOC_KSPIE_ComputerCore_AIOnline", guiActive = true, guiActiveEditor = true), UI_Toggle(disabledText = "#LOC_KSPIE_ComputerCore_AIOnline_Off", enabledText = "#LOC_KSPIE_ComputerCore_AIOnline_On", scene = UI_Scene.All)]//AI Online--Off--On
        public bool IsEnabled = false;
        [KSPField(isPersistant = true, guiName = "#LOC_KSPIE_ComputerCore_IsPowered", guiActive = true, guiActiveEditor = false)]//Powered
        public bool IsPowered;

        [KSPField(isPersistant = true)] public bool isupgraded;
        [KSPField(isPersistant = true)] public double electrical_power_ratio;
        [KSPField(isPersistant = true)] public bool coreInit = false;

        [KSPField] public string upgradeTechReq = null;
        [KSPField] public string upgradedName = "";
        [KSPField] public string originalName = "";
        [KSPField] public float upgradeCost = 100;
        [KSPField] public float megajouleRate = 1;
        [KSPField] public float upgradedMegajouleRate = 10;
        [KSPField] public double powerReqMult = 1;
        [KSPField] public double activeAIControlDistance = 1.0e+13; // Distance from the Large Multi Bandwidth Dish Transciever
        [KSPField] public double inactiveAIControlDistance = 100000;

        //Gui
        [KSPField(guiActive = true, guiName = "#LOC_KSPIE_ComputerCore_Type")]//Type
        public string computercoreType;
        [KSPField(guiActive = true, guiName = "#LOC_KSPIE_ComputerCore_Upgrade")]//Upgrade
        public string upgradeCostStr;

        // Privates
        double _effectivePowerRequirement;

        BaseField _nameStrField;
        BaseField _isEnabledField;
        BaseField _isPoweredField;
        BaseField _upgradeCostStrField;
        BaseEvent _retrofitCoreEvent;
        ModuleDataTransmitter _moduleDataTransmitter;

        //Properties
        public string UpgradeTechnology => upgradeTechReq;
        public bool CanProvideTelescopeControl => isupgraded && IsEnabled && IsPowered;

        // Events
        [KSPEvent(guiActive = true, guiName = "#LOC_KSPIE_ComputerCore_Retrofit", active = true)]//Retrofit
        public void RetrofitCore()
        {
            if (ResearchAndDevelopment.Instance == null) return;
            if (isupgraded || ResearchAndDevelopment.Instance.Science < upgradeCost) return;

            upgradePartModule();
            ResearchAndDevelopment.Instance.AddScience(-upgradeCost, TransactionReasons.RnDPartPurchase);
        }

        // Public Overrides
        public override void OnStart(StartState state)
        {
            if (!Kerbalism.IsLoaded)
                resourcesToSupply = new[] { ResourceSettings.Config.ElectricPowerInMegawatt };

            _isEnabledField = Fields[nameof(IsEnabled)];
            _isPoweredField = Fields[nameof(IsPowered)];
            _upgradeCostStrField = Fields[nameof(upgradeCostStr)];
            _retrofitCoreEvent = Events[nameof(RetrofitCore)];
            _nameStrField = Fields[nameof(nameStr)];

            if (state == StartState.Editor)
            {
                if (!this.HasTechsRequiredToUpgrade()) return;

                isupgraded = true;
                upgradePartModule();
                return;
            }

            Debug.Log("[KSPI]: ComputerCore on " + part.name + " was Force Activated");
            part.force_activate();

            _moduleDataTransmitter = part.FindModuleImplementing<ModuleDataTransmitter>();

            if (isupgraded || !PluginHelper.TechnologyIsInUse)
                upgradePartModule();
            else
                computercoreType = originalName;

            _effectivePowerRequirement = (isupgraded ? upgradedMegajouleRate : megajouleRate) * powerReqMult;
        }

        public override void OnUpdate()
        {
            if (_moduleDataTransmitter != null)
                _moduleDataTransmitter.antennaPower = IsEnabled && IsPowered ? activeAIControlDistance : inactiveAIControlDistance;

            if (ResearchAndDevelopment.Instance != null)
                _retrofitCoreEvent.active = !isupgraded && ResearchAndDevelopment.Instance.Science >= upgradeCost;
            else
                _retrofitCoreEvent.active = false;

            var isUpgradedOrNoActiveScience = isupgraded || !PluginHelper.TechnologyIsInUse;

            _isEnabledField.guiActive = isUpgradedOrNoActiveScience;
            _upgradeCostStrField.guiActive = !isupgraded;
            _nameStrField.guiActive = isUpgradedOrNoActiveScience;
            _isPoweredField.guiActive = isUpgradedOrNoActiveScience;

            if (ResearchAndDevelopment.Instance != null)
                upgradeCostStr = ResearchAndDevelopment.Instance.Science + "/" + upgradeCost.ToString("0") + " Science";//
        }

        public override void OnFixedUpdate()
        {
            base.OnFixedUpdate();

            if (part == null || vessel == null)
                return;

            if (isupgraded && IsEnabled)
            {
                var powerReturned = CheatOptions.InfiniteElectricity
                    ? _effectivePowerRequirement
                    : ConsumeFnResourcePerSecond(_effectivePowerRequirement, ResourceSettings.Config.ElectricPowerInMegawatt);

                electrical_power_ratio = powerReturned / _effectivePowerRequirement;
                IsPowered = electrical_power_ratio > 0.99;

                if (IsPowered)
                {
                    part.isControlSource = Vessel.ControlLevel.FULL;

                    if (vessel.connection != null)
                    {
                        vessel.connection.RegisterCommandSource(this);

                        part.isControlSource = Vessel.ControlLevel.FULL;

                        if (vessel.connection.Comm != null)
                        {
                            vessel.connection.Comm.isHome = true;
                            vessel.connection.Comm.isControlSource = true;
                        }
                    }
                }
                else
                {
                    if (vessel != null && vessel.connection != null)
                    {
                        vessel.connection.UnregisterCommandSource(this);

                        part.isControlSource = Vessel.ControlLevel.NONE;

                        if (vessel.connection.Comm != null)
                        {
                            vessel.connection.Comm.isHome = false;
                            vessel.connection.Comm.isControlSource = false;
                        }
                    }

                    part.RequestResource(ResourceSettings.Config.ElectricPowerInMegawatt, -powerReturned * TimeWarp.fixedDeltaTime);
                }
            }
            else
            {
                IsPowered = false;
                electrical_power_ratio = 0;
            }
        }

        public override void OnFixedUpdateResourceSuppliable(double fixedDeltaTime)
        {
        }

        public override int getPowerPriority()
        {
            return 2;
        }

        public override int GetSupplyPriority()
        {
            return 1;
        }

        public override string GetInfo()
        {
            return Localizer.Format("#LOC_KSPIE_ComputerCore_getInfo1") + " " + PluginHelper.GetFormattedPowerString(megajouleRate) + "\n" +
                Localizer.Format("#LOC_KSPIE_ComputerCore_getInfo2") + PluginHelper.GetFormattedPowerString(upgradedMegajouleRate);//"Upgraded Power Requirements: "
        }

        // IUpgradeableModule
        public void upgradePartModule()
        {
            computercoreType = upgradedName;
            if (nameStr == "")
            {
                ConfigNode[] nameList = GameDatabase.Instance.GetConfigNodes("AI_CORE_NAME");
                ConfigNode myName = nameList[new System.Random().Next(0, nameList.Length)];
                nameStr = myName.GetValue("name");
            }

            isupgraded = true;
        }

        // This implements the ICommNetControlSource interface, and is used for determining control of the vessel
        // in the CommNetVessel code.
        string ICommNetControlSource.name => "AI Control";
        public void UpdateNetwork()
        {
        }

        public VesselControlState GetControlSourceState()
        {
            return (IsEnabled && IsPowered) ? VesselControlState.ProbeFull : VesselControlState.None;
        }

        public bool IsCommCapable() => vessel.connection.IsConnected;


        // IRelayEnabler documentation:
        // Any module that implements this interface can make all antennae, not just those of type RELAY, work as a relay.

        // This allows f.e. the XFELT antennas to be used as a RELAY while in AI mode. This will be useful for Galaxies
        // Unbound and setting up Interstellar relay networks (under the stock commnet system, and maybe commnet constellations)

        public bool CanRelay() => IsEnabled && IsPowered;

        public bool CanRelayUnloaded(ProtoPartModuleSnapshot mSnap)
        {
            bool isPowered;

            var isEnabled = isPowered = false;

            if(!mSnap.moduleValues.TryGetValue(nameof(ComputerCore.IsEnabled), ref isEnabled)) return false;
            if(!mSnap.moduleValues.TryGetValue(nameof(ComputerCore.IsPowered), ref isPowered)) return false;

            return isEnabled && isPowered;
        }

    }
}

