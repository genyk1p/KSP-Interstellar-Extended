using System;
using InterstellarFuelSwitch.Background;
using NUnit.Framework;

namespace Background.Tests
{
    /// <summary>
    /// The IFS liquid ↔ gas converter in the background (the main project's todo/ifs-converter-background-tz.md). Numbers of
    /// the build's LqdAmmonia / Ammonia module: densities 0.0007021 and 0.000000769 t per unit, maxPower 10 kW both ways,
    /// evaporation 1373 kJ/kg, liquefaction 356.5 kJ/kg (zzz_ChemLiquefaction). The unit costs passed are placeholders:
    /// with both densities known they do not count.
    /// </summary>
    public class ConverterStepTests
    {
        private const double LiquidDensity = 0.0007021;
        private const double GasDensity = 0.000000769;

        private static ConverterPair Ammonia() =>
            ConverterPair.FromConfig(LiquidDensity, GasDensity, 0.5f, 0.001f, 0.001, 0.001, 10, 10, 1373, 356.5);

        private static double PerLiquid(ConverterPair p) => ConverterStep.EnergyPerUnit(10, 1, p.PrimaryRate);
        private static double PerGas(ConverterPair p) => ConverterStep.EnergyPerUnit(10, 1, p.SecondaryRate);

        private static ConverterPlan Plan(double percentage, double liquid, double liquidMax, double gas, double gasMax,
            double energy = 1e12, double seconds = 3600, double min = -100, double max = 100)
        {
            var p = Ammonia();
            return ConverterStep.Plan(p, percentage, min, max, liquid, liquidMax, gas, gasMax, true, true,
                PerLiquid(p), PerGas(p), energy, energy, seconds);
        }

        [Test]
        public void PairFromTheDensities()
        {
            var p = Ammonia();
            Assert.That(p.SecondaryPerPrimary, Is.EqualTo(LiquidDensity / GasDensity).Within(1e-9));
            // kg/s = kW / (kJ/kg): 10 / 1373 kg/s of liquid, 10 / 356.5 kg/s of gas
            Assert.That(p.PrimaryRate * LiquidDensity * 1000, Is.EqualTo(10 / 1373.0).Within(1e-12));
            Assert.That(p.SecondaryRate * GasDensity * 1000, Is.EqualTo(10 / 356.5).Within(1e-12));
        }

        [Test]
        public void EnergyPerKgIsTheConfiguredCost()
        {
            var p = Ammonia();
            // charge per unit / kg per unit = kJ per kg
            Assert.That(PerLiquid(p) / (LiquidDensity * 1000), Is.EqualTo(1373).Within(1e-9));
            Assert.That(PerGas(p) / (GasDensity * 1000), Is.EqualTo(356.5).Within(1e-9));
        }

        [Test]
        public void PairWithoutDensitiesUsesCostsThenNormalizedDensitiesThenOne()
        {
            var byCost = ConverterPair.FromConfig(0, 0, 2f, 0.5f, 0.001, 0.001, 10, 10, 1, 1);
            Assert.That(byCost.SecondaryPerPrimary, Is.EqualTo(4).Within(1e-12));
            var byNormalized = ConverterPair.FromConfig(0, 0, 0f, 0f, 0.004, 0.001, 10, 10, 1, 1);
            Assert.That(byNormalized.SecondaryPerPrimary, Is.EqualTo(4).Within(1e-12));
            var one = ConverterPair.FromConfig(0, 0, 0f, 0f, 0, 0, 10, 10, 1, 1);
            Assert.That(one.SecondaryPerPrimary, Is.EqualTo(1));
            Assert.That(one.IsValid, Is.False, "no density at all: the full-power rate is infinite");
        }

        [Test]
        public void GasIsRefilledToTheShareExactlyOnALongStep()
        {
            // about a year of Earth time (3e7 s) in one step: no overshoot past 100 %
            var plan = Plan(100, 800, 800, 300_000, 730_000, seconds: 3e7);
            Assert.That(plan.PrimaryToSecondary, Is.True);
            Assert.That(plan.TargetMade, Is.EqualTo(430_000).Within(1e-6));
            Assert.That(plan.SourceTaken * LiquidDensity, Is.EqualTo(plan.TargetMade * GasDensity).Within(1e-12), "mass kept");
            Assert.That(plan.Energy, Is.EqualTo(plan.SourceTaken * PerLiquid(Ammonia())).Within(1e-9));
        }

        [Test]
        public void ShortStepIsLimitedByTheFullPowerRate()
        {
            var p = Ammonia();
            var plan = Plan(100, 800, 800, 0, 730_000, seconds: 10);
            Assert.That(plan.SourceTaken, Is.EqualTo(p.PrimaryRate * 10).Within(1e-12));
            // 10 kW for 10 s
            Assert.That(plan.Energy, Is.EqualTo(100).Within(1e-9));
        }

        [Test]
        public void SourceRunsOut()
        {
            var plan = Plan(100, 0.01, 800, 0, 730_000);
            Assert.That(plan.SourceTaken, Is.EqualTo(0.01).Within(1e-15));
        }

        [Test]
        public void NoEnergyNoConversion()
        {
            Assert.That(Plan(100, 800, 800, 0, 730_000, energy: 0).IsEmpty, Is.True);
        }

        [Test]
        public void PartialEnergyConvertsWhatItPays()
        {
            var p = Ammonia();
            var plan = Plan(100, 800, 800, 0, 730_000, energy: 50);
            Assert.That(plan.Energy, Is.EqualTo(50).Within(1e-9));
            Assert.That(plan.SourceTaken, Is.EqualTo(50 / PerLiquid(p)).Within(1e-12));
        }

        [Test]
        public void FullGasTankDoesNothing()
        {
            Assert.That(Plan(100, 800, 800, 730_000, 730_000).IsEmpty, Is.True);
        }

        [Test]
        public void GasAboveTheShareIsLiquefiedBackWhenTheSliderCanGoNegative()
        {
            // slider 50 %, gas at 60 % of 1000: 100 units back to liquid
            var p = Ammonia();
            var plan = Plan(50, 0, 800, 600, 1000);
            Assert.That(plan.PrimaryToSecondary, Is.False);
            Assert.That(plan.SourceTaken, Is.EqualTo(100).Within(1e-9));
            Assert.That(plan.TargetMade, Is.EqualTo(100 / p.SecondaryPerPrimary).Within(1e-12));
            Assert.That(plan.Energy, Is.EqualTo(100 * PerGas(p)).Within(1e-9));
        }

        [Test]
        public void NoWayBackWhenTheSliderCannotGoNegative()
        {
            Assert.That(Plan(50, 0, 800, 600, 1000, min: 0).IsEmpty, Is.True);
        }

        [Test]
        public void NegativeSliderHoldsTheLiquidShare()
        {
            // liquid at 10 % of 800, slider −30 %: 160 l of liquid wanted, from gas (a day: the rate does not limit)
            var up = Plan(-30, 80, 800, 1e9, 1e9, seconds: 86400);
            Assert.That(up.PrimaryToSecondary, Is.False);
            Assert.That(up.TargetMade, Is.EqualTo(160).Within(1e-6));
            // liquid at 50 %: 160 l evaporated
            var down = Plan(-30, 400, 800, 0, 1e9, seconds: 86400);
            Assert.That(down.PrimaryToSecondary, Is.True);
            Assert.That(down.SourceTaken, Is.EqualTo(160).Within(1e-9));
            Assert.That(Plan(-30, 400, 800, 0, 1e9, max: 0).IsEmpty, Is.True);
        }

        [Test]
        public void TargetSpaceLimitsTheConversion()
        {
            // slider −1 % (liquid kept at 1 %), liquid full: evaporating, but the gas tank has room for 1000 units only
            var p = Ammonia();
            var plan = Plan(-1, 800, 800, 0, 1000);
            Assert.That(plan.TargetMade, Is.EqualTo(1000).Within(1e-6));
            Assert.That(plan.SourceTaken, Is.EqualTo(1000 / p.SecondaryPerPrimary).Within(1e-12));
        }

        [TestCase(0)]
        [TestCase(double.NaN)]
        public void SliderAtZeroDoesNothing(double percentage)
        {
            Assert.That(Plan(percentage, 800, 800, 0, 730_000).IsEmpty, Is.True);
        }

        [TestCase(0, 730_000, 3600)]
        [TestCase(800, 0, 3600)]
        [TestCase(800, 730_000, 0)]
        [TestCase(800, 730_000, double.PositiveInfinity)]
        [TestCase(800, double.NaN, 3600)]
        public void BadInputsDoNothing(double liquidMax, double gasMax, double seconds)
        {
            Assert.That(Plan(100, 800, liquidMax, 0, gasMax, seconds: seconds).IsEmpty, Is.True);
        }

        [Test]
        public void FreeConversionWhenTheModuleCostsNoEnergy()
        {
            var p = Ammonia();
            var plan = ConverterStep.Plan(p, 100, -100, 100, 800, 800, 0, 730_000, false, false, PerLiquid(p), PerGas(p), 0, 0, 3e7);
            Assert.That(plan.TargetMade, Is.EqualTo(730_000).Within(1e-6));
            Assert.That(plan.Energy, Is.EqualTo(0));
        }

        [Test]
        public void EnergyAvailableKeepsTheReserveAndTheClaims()
        {
            Assert.That(ConverterStep.EnergyAvailable(800, 1000, 0, 0), Is.EqualTo(800));
            // power slider at 60 %: 40 % of the capacity stays
            Assert.That(ConverterStep.EnergyAvailable(800, 1000, 0.4, 0), Is.EqualTo(400).Within(1e-12));
            Assert.That(ConverterStep.EnergyAvailable(800, 1000, 0.4, 300), Is.EqualTo(100).Within(1e-12));
            Assert.That(ConverterStep.EnergyAvailable(300, 1000, 0.4, 0), Is.EqualTo(0));
            Assert.That(ConverterStep.EnergyAvailable(double.NaN, 1000, 0, 0), Is.EqualTo(0));
        }
    }
}
