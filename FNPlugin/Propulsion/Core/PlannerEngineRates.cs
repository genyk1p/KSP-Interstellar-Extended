using System.Collections.Generic;

namespace FNPlugin.Propulsion.Core
{
    /// <summary>One propellant of an engine, as the Kerbalism planner reads it.</summary>
    public struct PlannerPropellant
    {
        public string Name;
        public float Ratio;
        /// <summary>Density of the resource definition, t per unit; 0 when the resource is not defined.</summary>
        public float Density;
        public bool IsElectricCharge;

        public PlannerPropellant(string name, float ratio, float density, bool isElectricCharge)
        {
            Name = name;
            Ratio = ratio;
            Density = density;
            IsElectricCharge = isElectricCharge;
        }
    }

    /// <summary>
    /// What the Kerbalism 3.43 planner (VAB/SPH) counts for a stock ModuleEngines / ModuleEnginesFX with its part's planner
    /// toggle on: Kerbalism's ResourceSimulator.ConsumeEnginePropellants and ConsumeElectricPropellants, copied step by step
    /// (float where Kerbalism uses float). Kerbalism picks engines by module name, so an engine whose ModuleEnginesFX was
    /// turned into ModuleEnginesWarp by a patch drops out of the planner; ModuleEnginesWarp.PlannerUpdate gives it back these
    /// numbers. References no KSP assembly (tested in Background.Tests).
    /// </summary>
    public static class PlannerEngineRates
    {
        /// <summary>Kerbalism's planner category of engine consumption.</summary>
        public const string Category = "engines";

        private const double PlannerGravity = 9.81;

        /// <summary>The only propellants Kerbalism's planner shows (ConsumeTrackedPropellant); others still count in the EC share.</summary>
        private static readonly HashSet<string> Tracked = new HashSet<string>
            { "ElectricCharge", "LqdHydrogen", "Lithium", "XenonGas", "ArgonGas" };

        /// <summary>
        /// Units per second the planner consumes, by resource.
        /// maxThrust in kN, ispVacuum = atmosphereCurve at 0 atm, thrustPercentage 0..100 (the thrust limiter),
        /// electricMaxFuelFlow = the engine's getMaxFuelFlow of its (last) ElectricCharge propellant, or 0.
        /// </summary>
        public static List<KeyValuePair<string, double>> Compute(IList<PlannerPropellant> propellants, float maxThrust,
            float ispVacuum, float thrustPercentage, float electricMaxFuelFlow)
        {
            var rates = new List<KeyValuePair<string, double>>();
            if (propellants == null || propellants.Count == 0 || thrustPercentage <= 0f)
                return rates;
            float throttle = thrustPercentage / 100f;
            if (ispVacuum <= float.Epsilon)
                return rates;
            double massFlowTotal = maxThrust / (PlannerGravity * ispVacuum);
            if (throttle <= 0f || massFlowTotal <= 0.0)
                return rates;

            double electricRatio = 0;
            bool hasElectric = false;
            double densitySum = 0;
            double ratioSum = 0;
            foreach (var p in propellants)
            {
                if (p.IsElectricCharge)
                {
                    hasElectric = true;
                    electricRatio = p.Ratio;
                    continue;
                }
                ratioSum += p.Ratio;
                densitySum += p.Ratio * p.Density;
            }
            if (ratioSum <= double.Epsilon)
                return rates;

            double averageDensity = densitySum / ratioSum;
            double massPropellantUnits = 0;
            foreach (var p in propellants)
            {
                if (p.IsElectricCharge)
                    continue;
                double units = massFlowTotal / averageDensity * p.Ratio / ratioSum;
                massPropellantUnits += units;
                if (Tracked.Contains(p.Name))
                    rates.Add(new KeyValuePair<string, double>(p.Name, units * throttle));
            }

            if (!hasElectric)
                return rates;
            if (electricMaxFuelFlow > 0f)
                rates.Add(new KeyValuePair<string, double>("ElectricCharge", electricMaxFuelFlow * throttle));
            else
                rates.Add(new KeyValuePair<string, double>("ElectricCharge", electricRatio / ratioSum * massPropellantUnits * throttle));
            return rates;
        }
    }
}
