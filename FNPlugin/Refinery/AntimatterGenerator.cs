using System;
using FNPlugin.Constants;

namespace FNPlugin.Refinery
{
    class AntimatterGenerator : RefineryActivity
    {
        public double ProductionRate => _current_rate;

        private readonly double _efficiency = 0.01149;   // base efficiency

        public double Efficiency => _efficiency;

        readonly PartResourceDefinition _antimatterDefinition;

        public AntimatterGenerator(Part part, double efficiencyMultiplier, PartResourceDefinition antimatterDefinition)
        {
            _efficiency *= efficiencyMultiplier;
            _part = part;
            _antimatterDefinition = antimatterDefinition;

            int techLevel = 0;
            if (PluginHelper.UpgradeAvailable("ScienceLabUpgradeA"))
                techLevel++;
            if (PluginHelper.UpgradeAvailable("ScienceLabUpgradeB"))
                techLevel++;
            if (PluginHelper.UpgradeAvailable("ScienceLabUpgradeC"))
                techLevel++;
            if (PluginHelper.UpgradeAvailable("ScienceLabUpgradeD"))
                techLevel++;
            if (PluginHelper.UpgradeAvailable("ScienceLabUpgradeE"))
                techLevel++;

            // one divisor per stage; upstream had no "else" after stage 5, so stage 5 also took the stage 0 divisor
            // (÷ 20 ÷ 50000), lower than stage 4 (todo/nuc-tz.md N2.7)
            if (techLevel >= 5)
                _efficiency /= 20;
            else if (techLevel == 4)
                _efficiency /= 100;
            else if (techLevel == 3)
                _efficiency /= 500;
            else if (techLevel == 2)
                _efficiency /= 2000;
            else if (techLevel == 1)
                _efficiency /= 10000;
            else
                _efficiency /= 50000;

            // physical ceiling of antimatter made per unit of electricity (nuc-tz N2.7, YaV3 A): without it the else
            // above lifts the free electron laser at stage 5 to 5.7e-2
            _efficiency = Math.Min(_efficiency, GameConstants.antimatter_production_efficiency_cap);
        }

        /// <summary>Units of antimatter this energy makes, MJ.</summary>
        public double UnitsOf(double energyInMegajoules) => _antimatterDefinition == null ? 0 :
            energyInMegajoules * 1E6 / GameConstants.lightSpeedSquared / 2000 / _antimatterDefinition.density * _efficiency;

        public void Produce(double energyProvidedInMegajoules)
        {
            if (energyProvidedInMegajoules <= 0)
                return;

            double antimatterUnits = UnitsOf(energyProvidedInMegajoules);

            _current_rate = -_part.RequestResource(_antimatterDefinition.id, -antimatterUnits, ResourceFlowMode.STAGE_PRIORITY_FLOW);
            Trial?.Add(TrialProcess, _antimatterDefinition.name, _current_rate);   // units stored
        }

        /// <summary>Field trials: the owner's counter (AntimatterFactory) and the process its output counts under; null — not counted.</summary>
        public TrialOutput Trial;
        public string TrialProcess;

        public override void UpdateFrame(double rateMultiplier, double powerFraction, double productionModifier, bool allowOverflow, double fixedDeltaTime, bool isStartup = false)
        {
            // do nothing
        }

        public override bool HasActivityRequirements()
        {
            return true;
        }

        public override void PrintMissingResources()
        {
            // do nothing
        }

        public override void Initialize(Part localPart, InterstellarRefineryController controller)
        {
            // do nothing
        }
    }
}
