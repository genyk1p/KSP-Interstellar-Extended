using System.Collections.Generic;
using System.Linq;
using FNPlugin.Propulsion.Core;
using NUnit.Framework;

namespace Background.Tests
{
    /// <summary>
    /// The Kerbalism planner's numbers for a stock engine turned into ModuleEnginesWarp (the main project's
    /// todo/ion-warp-thrust-tz.md): the stock ion engine «Dawn» — 2 kN, Isp 4200 s in vacuum, XenonGas 0.1 (0.0001 t per unit)
    /// and ElectricCharge 1.8 — known in game as ≈ 0.485 Xe/s and 8.74 EC/s at full thrust.
    /// </summary>
    public class PlannerEngineRatesTests
    {
        private const float XenonDensity = 0.0001f;

        private static List<PlannerPropellant> Ion() => new List<PlannerPropellant>
        {
            new PlannerPropellant("ElectricCharge", 1.8f, 0f, true),
            new PlannerPropellant("XenonGas", 0.1f, XenonDensity, false),
        };

        private static double Rate(List<KeyValuePair<string, double>> rates, string name) =>
            rates.Where(r => r.Key == name).Sum(r => r.Value);

        private static readonly double XenonFull = 2 / (9.81 * 4200) / XenonDensity;

        [Test]
        public void IonEngineAtFullThrust()
        {
            var rates = PlannerEngineRates.Compute(Ion(), 2, 4200, 100, 0);
            Assert.That(Rate(rates, "XenonGas"), Is.EqualTo(XenonFull).Within(1e-6 * XenonFull));
            Assert.That(XenonFull, Is.EqualTo(0.4854).Within(1e-4));
            // no stock flow given: EC by the ratio, 1.8 / 0.1 of the xenon units
            Assert.That(Rate(rates, "ElectricCharge"), Is.EqualTo(18 * XenonFull).Within(1e-5 * XenonFull));
        }

        [Test]
        public void StockElectricFlowIsUsedWhenGiven()
        {
            var rates = PlannerEngineRates.Compute(Ion(), 2, 4200, 100, 8.74f);
            Assert.That(Rate(rates, "ElectricCharge"), Is.EqualTo(8.74).Within(1e-6));
        }

        [Test]
        public void ThrustLimiterScalesEverything()
        {
            var rates = PlannerEngineRates.Compute(Ion(), 2, 4200, 50, 8.74f);
            Assert.That(Rate(rates, "XenonGas"), Is.EqualTo(XenonFull / 2).Within(1e-6 * XenonFull));
            Assert.That(Rate(rates, "ElectricCharge"), Is.EqualTo(4.37).Within(1e-6));
        }

        [Test]
        public void ThrustLimiterScalesTheElectricShareWithoutStockFlow()
        {
            // the ratio branch (no stock flow given): EC 18 × xenon, both halved once
            var rates = PlannerEngineRates.Compute(Ion(), 2, 4200, 50, 0);
            Assert.That(Rate(rates, "XenonGas"), Is.EqualTo(XenonFull / 2).Within(1e-6 * XenonFull));
            Assert.That(Rate(rates, "ElectricCharge"), Is.EqualTo(9 * XenonFull).Within(1e-5 * XenonFull));
        }

        [TestCase(0f, 4200f)]
        [TestCase(-5f, 4200f)]
        [TestCase(100f, 0f)]
        public void NothingWithoutThrustOrIsp(float thrustPercentage, float isp)
        {
            Assert.That(PlannerEngineRates.Compute(Ion(), 2, isp, thrustPercentage, 8.74f), Is.Empty);
        }

        [Test]
        public void NothingWithoutMaxThrust()
        {
            // no mass flow: no EC either, even with a stock EC flow given
            Assert.That(PlannerEngineRates.Compute(Ion(), 0, 4200, 100, 8.74f), Is.Empty);
        }

        [Test]
        public void NothingWithoutPropellants()
        {
            Assert.That(PlannerEngineRates.Compute(new List<PlannerPropellant>(), 2, 4200, 100, 0), Is.Empty);
            Assert.That(PlannerEngineRates.Compute(null, 2, 4200, 100, 0), Is.Empty);
            // only electricity: Kerbalism has no mass propellant to divide the flow by
            var onlyEc = new List<PlannerPropellant> { new PlannerPropellant("ElectricCharge", 1, 0f, true) };
            Assert.That(PlannerEngineRates.Compute(onlyEc, 2, 4200, 100, 5), Is.Empty);
        }

        [Test]
        public void UntrackedPropellantIsNotShownButCountsInTheElectricShare()
        {
            var props = new List<PlannerPropellant>
            {
                new PlannerPropellant("LiquidFuel", 0.9f, 0.005f, false),
                new PlannerPropellant("XenonGas", 0.1f, XenonDensity, false),
                new PlannerPropellant("ElectricCharge", 1f, 0f, true),
            };
            var rates = PlannerEngineRates.Compute(props, 2, 4200, 100, 0);
            Assert.That(rates.Any(r => r.Key == "LiquidFuel"), Is.False);
            double massFlow = 2 / (9.81 * 4200);
            double averageDensity = (0.9 * 0.005 + 0.1 * 0.0001) / 1.0;
            double allUnits = massFlow / averageDensity;
            Assert.That(Rate(rates, "XenonGas"), Is.EqualTo(allUnits * 0.1).Within(1e-5 * allUnits));
            Assert.That(Rate(rates, "ElectricCharge"), Is.EqualTo(allUnits).Within(1e-5 * allUnits));
        }

        [Test]
        public void WithoutElectricChargeOnlyTheMassPropellants()
        {
            var props = new List<PlannerPropellant> { new PlannerPropellant("XenonGas", 0.1f, XenonDensity, false) };
            var rates = PlannerEngineRates.Compute(props, 2, 4200, 100, 0);
            Assert.That(rates.Select(r => r.Key), Is.EqualTo(new[] { "XenonGas" }));
            Assert.That(Rate(rates, "XenonGas"), Is.EqualTo(XenonFull).Within(1e-6 * XenonFull));
        }
    }
}
