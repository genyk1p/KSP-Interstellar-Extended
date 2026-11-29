using System;

namespace InterstellarFuelSwitch.Background
{
    /// <summary>
    /// The numbers of one converter pair (one primary, one secondary resource), as InterstellarResourceConverter.OnStart
    /// derives them from the part config and the resource definitions.
    /// </summary>
    public struct ConverterPair
    {
        /// <summary>Secondary units made from one primary unit (and primary units per secondary unit is its inverse).</summary>
        public double SecondaryPerPrimary;
        /// <summary>Primary units the converter moves per second at full power.</summary>
        public double PrimaryRate;
        /// <summary>Secondary units the converter moves per second at full power.</summary>
        public double SecondaryRate;

        public bool IsValid =>
            SecondaryPerPrimary > 0 && !double.IsInfinity(SecondaryPerPrimary) &&
            PrimaryRate >= 0 && !double.IsInfinity(PrimaryRate) &&
            SecondaryRate >= 0 && !double.IsInfinity(SecondaryRate);

        /// <summary>
        /// Same as InterstellarResourceConverter.OnStart for a single pair: the ratio from the densities, else from the unit
        /// costs, else from the configured normalized densities, else 1; the full-power rates from maxPower / energy cost /
        /// 1000 / density.
        /// </summary>
        public static ConverterPair FromConfig(double primaryDensity, double secondaryDensity, float primaryUnitCost,
            float secondaryUnitCost, double primaryNormalizedDensity, double secondaryNormalizedDensity,
            double maxPowerPrimary, double maxPowerSecondary, double primaryConversionEnergyCost,
            double secondaryConversionEnergyCost)
        {
            double densityP = primaryDensity > 0 ? primaryDensity : 0;
            double densityS = secondaryDensity > 0 ? secondaryDensity : 0;
            double ratioP = 0, ratioS = 0;

            if (densityP > 0 && densityS > 0)
            {
                ratioP = densityS / densityP;
                ratioS = densityP / densityS;
            }
            else if (primaryUnitCost > 0 && secondaryUnitCost > 0)
            {
                ratioP = (double)(decimal)secondaryUnitCost / (double)(decimal)primaryUnitCost;
                ratioS = (double)(decimal)primaryUnitCost / (double)(decimal)secondaryUnitCost;
            }

            if (densityP == 0)
                densityP = primaryNormalizedDensity;
            if (densityS == 0)
                densityS = secondaryNormalizedDensity;

            if (ratioP == 0 && ratioS == 0)
            {
                if (densityP > 0 && densityS > 0)
                    ratioS = densityP / densityS;
                else
                    ratioS = 1;
            }

            return new ConverterPair
            {
                SecondaryPerPrimary = ratioS,
                PrimaryRate = maxPowerPrimary / primaryConversionEnergyCost / 1000 / densityP,
                SecondaryRate = maxPowerSecondary / secondaryConversionEnergyCost / 1000 / densityS,
            };
        }
    }

    /// <summary>What a converter's step does: units taken from the source, made in the target, energy used.</summary>
    public struct ConverterPlan
    {
        /// <summary>True: primary (liquid) is turned into secondary (gas); false: the other way.</summary>
        public bool PrimaryToSecondary;
        public double SourceTaken;
        public double TargetMade;
        public double Energy;

        public bool IsEmpty => !(SourceTaken > 0);
    }

    /// <summary>
    /// One background step of InterstellarResourceConverter on an unloaded vessel. The decision is the one FixedUpdate
    /// makes on a loaded vessel — a positive slider keeps the secondary at that share of its tanks, a negative one the
    /// primary, converting either way (back only when the slider's range allows it) — but over the whole step at once:
    /// never past the share (no overshoot and no swing on long steps), never more than the full-power rate × step, the
    /// source has or the target can hold, and never more than the stored energy pays for (nothing on credit).
    /// References no KSP assembly (tested in Background.Tests).
    /// </summary>
    public static class ConverterStep
    {
        public static ConverterPlan Plan(ConverterPair pair, double convertPercentage,
            double percentageMinValue, double percentageMaxValue,
            double primaryAmount, double primaryMax, double secondaryAmount, double secondaryMax,
            bool primaryCostsEnergy, bool secondaryCostsEnergy,
            double primaryEnergyPerUnit, double secondaryEnergyPerUnit,
            double primaryEnergyAvailable, double secondaryEnergyAvailable, double seconds)
        {
            var none = new ConverterPlan();
            if (!pair.IsValid || !(seconds > 0) || double.IsInfinity(seconds) || double.IsNaN(convertPercentage) || convertPercentage == 0)
                return none;
            if (!Finite(primaryAmount) || !Finite(secondaryAmount) || !(primaryMax > 0) || !(secondaryMax > 0)
                || double.IsInfinity(primaryMax) || double.IsInfinity(secondaryMax))
                return none;

            primaryAmount = Math.Max(0, Math.Min(primaryAmount, primaryMax));
            secondaryAmount = Math.Max(0, Math.Min(secondaryAmount, secondaryMax));
            double k = pair.SecondaryPerPrimary;
            double share = Math.Min(Math.Abs(convertPercentage) / 100d, 1);
            double shareP = primaryAmount / primaryMax;
            double shareS = secondaryAmount / secondaryMax;
            double primarySpace = primaryMax - primaryAmount;
            double secondarySpace = secondaryMax - secondaryAmount;

            bool toSecondary;
            double wanted; // in source units
            if (convertPercentage > 0)
            {
                if (share > shareS)
                {
                    toSecondary = true;
                    wanted = (share - shareS) * secondaryMax / k;
                }
                else if (percentageMinValue < 0)
                {
                    toSecondary = false;
                    wanted = (shareS - share) * secondaryMax;
                }
                else
                    return none;
            }
            else
            {
                if (share > shareP)
                {
                    toSecondary = false;
                    wanted = (share - shareP) * primaryMax * k;
                }
                else if (percentageMaxValue > 0)
                {
                    toSecondary = true;
                    wanted = (shareP - share) * primaryMax;
                }
                else
                    return none;
            }

            double x;
            double energyPerUnit;
            double energyAvailable;
            bool costsEnergy;
            if (toSecondary)
            {
                x = Min(wanted, pair.PrimaryRate * seconds, primaryAmount, secondarySpace / k);
                costsEnergy = primaryCostsEnergy;
                energyPerUnit = primaryEnergyPerUnit;
                energyAvailable = primaryEnergyAvailable;
            }
            else
            {
                x = Min(wanted, pair.SecondaryRate * seconds, secondaryAmount, primarySpace * k);
                costsEnergy = secondaryCostsEnergy;
                energyPerUnit = secondaryEnergyPerUnit;
                energyAvailable = secondaryEnergyAvailable;
            }

            double energy = 0;
            if (costsEnergy && energyPerUnit > 0 && !double.IsInfinity(energyPerUnit))
            {
                double paid = Finite(energyAvailable) ? Math.Max(0, energyAvailable) : 0;
                x = Math.Min(x, paid / energyPerUnit);
                energy = x * energyPerUnit;
            }

            if (!(x > 0) || double.IsInfinity(x))
                return none;

            return new ConverterPlan
            {
                PrimaryToSecondary = toSecondary,
                SourceTaken = x,
                TargetMade = toSecondary ? x * k : x / k,
                Energy = energy,
            };
        }

        /// <summary>
        /// Energy per source unit as FixedUpdate bills it when the stored charge covers the tick: the charge requested in
        /// a tick is maxPowerPrimary × multiplier × tick length × the share of the tick's full-power transfer
        /// (rate × tick), so a unit costs maxPowerPrimary × multiplier / rate. FixedUpdate uses maxPowerPrimary in both
        /// directions, so gas → liquid costs maxPowerPrimary / maxPowerSecondary × the configured kJ per kg — the
        /// configured number itself wherever the two powers are equal (every module the background runs).
        /// </summary>
        public static double EnergyPerUnit(double maxPowerPrimary, double multiplier, double rate) =>
            rate > 0 && !double.IsInfinity(rate) ? maxPowerPrimary * multiplier / rate : 0;

        /// <summary>
        /// Stored energy the converter may spend, as FixedUpdate leaves it: with the power slider shown, the share of the
        /// capacity the slider holds back stays; less what earlier converters of the same step have claimed.
        /// </summary>
        public static double EnergyAvailable(double stored, double capacity, double reserveShare, double claimed)
        {
            if (!Finite(stored))
                return 0;
            double reserve = Finite(capacity) && capacity > 0 && Finite(reserveShare) ? Math.Max(0, reserveShare) * capacity : 0;
            double claimedSoFar = Finite(claimed) ? Math.Max(0, claimed) : 0;
            return Math.Max(0, stored - reserve - claimedSoFar);
        }

        private static bool Finite(double v) => !double.IsNaN(v) && !double.IsInfinity(v);

        private static double Min(double a, double b, double c, double d) => Math.Min(Math.Min(a, b), Math.Min(c, d));
    }
}
