using System;
using InterstellarFuelSwitch.Background;
using NUnit.Framework;

namespace Background.Tests
{
    /// <summary>
    /// The converters of one Kerbalism step on a loaded vessel (the main project's todo/ifs-converter-loaded-warp-tz.md):
    /// Kerbalism gives every module the amounts of the step's start and applies all requests at once, so the tally carries
    /// what the earlier converters took, made and spent. Numbers of the build's LqdAmmonia / Ammonia module, as in
    /// ConverterStepTests.
    /// </summary>
    public class StepTallyTests
    {
        private const double LiquidDensity = 0.0007021;
        private const double GasDensity = 0.000000769;
        private const string Liquid = "LqdAmmonia";
        private const string Gas = "Ammonia";
        private const string Ec = "ElectricCharge";

        private static readonly ConverterPair Pair =
            ConverterPair.FromConfig(LiquidDensity, GasDensity, 0.5f, 0.001f, 0.001, 0.001, 10, 10, 1373, 356.5);

        private static double PerLiquid => ConverterStep.EnergyPerUnit(10, 1, Pair.PrimaryRate);
        private static double PerGas => ConverterStep.EnergyPerUnit(10, 1, Pair.SecondaryRate);

        /// <summary>One converter of the step, as ConverterLoaded.Step runs it: plan from the tally, then apply.</summary>
        private static ConverterPlan Convert(StepTally tally, double percentage, double storedEnergy, double seconds,
            StepTally.Stock liquidStart, StepTally.Stock gasStart)
        {
            var liquid = tally.StockOf(Liquid, _ => liquidStart);
            var gas = tally.StockOf(Gas, _ => gasStart);
            double energy = ConverterStep.EnergyAvailable(storedEnergy, 0, 0, tally.Claimed(Ec));
            var plan = ConverterStep.Plan(Pair, percentage, -100, 100, liquid.Amount, liquid.Max, gas.Amount, gas.Max,
                true, true, PerLiquid, PerGas, energy, energy, seconds);
            tally.Apply(plan, plan.PrimaryToSecondary ? liquid : gas, plan.PrimaryToSecondary ? gas : liquid, Ec);
            return plan;
        }

        private static StepTally.Stock Stock(double amount, double max) => new StepTally.Stock { Amount = amount, Max = max };

        [Test]
        public void TwoConvertersOfOnePairOnALongStepFillTheGasOnce()
        {
            var tally = new StepTally();
            tally.Begin("vessel", 1.0);
            var liquid = Stock(1000, 1000);
            var gas = Stock(0, 100000);
            var first = Convert(tally, 100, 1e12, 1e6, liquid, gas);
            var second = Convert(tally, 100, 1e12, 1e6, liquid, gas);

            Assert.That(first.TargetMade, Is.EqualTo(100000).Within(1e-6), "the first fills the gas to the share");
            Assert.That(second.IsEmpty, Is.True, "the second sees the gas full");
            Assert.That(gas.Amount, Is.EqualTo(100000).Within(1e-6));
        }

        [Test]
        public void TwoConvertersOnAShortStepTogetherStopAtTheShare()
        {
            // each converter limited by its rate; together they would pass a share that is nearly reached
            var tally = new StepTally();
            tally.Begin("vessel", 1.0);
            double seconds = 1;
            double oneStep = Pair.PrimaryRate * seconds * Pair.SecondaryPerPrimary; // gas one converter makes in a step
            var liquid = Stock(1000, 1000);
            var gas = Stock(100000 - 1.5 * oneStep, 100000);
            var first = Convert(tally, 100, 1e12, seconds, liquid, gas);
            var second = Convert(tally, 100, 1e12, seconds, liquid, gas);

            Assert.That(first.TargetMade, Is.EqualTo(oneStep).Within(1e-6));
            Assert.That(second.TargetMade, Is.EqualTo(0.5 * oneStep).Within(1e-6), "only the room left");
            Assert.That(gas.Amount, Is.EqualTo(100000).Within(1e-6));
        }

        [Test]
        public void MassIsKeptAcrossTheConvertersOfAStep()
        {
            var tally = new StepTally();
            tally.Begin("vessel", 1.0);
            var liquid = Stock(500, 1000);
            var gas = Stock(20000, 100000);
            double before = liquid.Amount * LiquidDensity + gas.Amount * GasDensity;
            Convert(tally, 100, 1e12, 600, liquid, gas);
            Convert(tally, 100, 1e12, 600, liquid, gas);
            Convert(tally, -100, 1e12, 600, liquid, gas); // a third, the other way
            double after = liquid.Amount * LiquidDensity + gas.Amount * GasDensity;

            Assert.That(after, Is.EqualTo(before).Within(1e-9));
            Assert.That(gas.Amount, Is.LessThanOrEqualTo(gas.Max));
            Assert.That(liquid.Amount, Is.GreaterThanOrEqualTo(0));
        }

        [Test]
        public void TheStoredEnergyIsSpentOnceAcrossConverters()
        {
            var tally = new StepTally();
            tally.Begin("vessel", 1.0);
            double stored = PerLiquid * 2; // pays for 2 units of liquid
            var liquid = Stock(1000, 1000);
            var gas = Stock(0, 1e9);
            var first = Convert(tally, 100, stored, 3600, liquid, gas);
            var second = Convert(tally, 100, stored, 3600, liquid, gas);

            Assert.That(first.SourceTaken, Is.EqualTo(2).Within(1e-9));
            Assert.That(second.IsEmpty, Is.True, "nothing on credit");
            Assert.That(tally.Claimed(Ec), Is.EqualTo(stored).Within(1e-9));
        }

        [Test]
        public void ANewTickOrVesselStartsAgain()
        {
            var tally = new StepTally();
            tally.Begin("vessel", 1.0);
            var liquid = Stock(1000, 1000);
            var gas = Stock(0, 100000);
            Convert(tally, 100, 1e12, 1e6, liquid, gas);
            Assert.That(tally.Claimed(Ec), Is.GreaterThan(0));

            tally.Begin("vessel", 1.0); // the same step: kept
            Assert.That(tally.Claimed(Ec), Is.GreaterThan(0));
            Assert.That(tally.StockOf(Gas, _ => Stock(0, 1)).Amount, Is.EqualTo(100000).Within(1e-6));

            tally.Begin("vessel", 1.02); // next physics tick: read again
            Assert.That(tally.Claimed(Ec), Is.EqualTo(0));
            Assert.That(tally.StockOf(Gas, _ => Stock(7, 100000)).Amount, Is.EqualTo(7));

            tally.Begin("other vessel", 1.02);
            Assert.That(tally.StockOf(Gas, _ => Stock(3, 100000)).Amount, Is.EqualTo(3));
        }

        [Test]
        public void GuidOwnersCompareByValue()
        {
            var tally = new StepTally();
            var id = Guid.NewGuid();
            tally.Begin(id, 5.0);
            tally.StockOf(Gas, _ => Stock(1, 10));
            tally.Begin(new Guid(id.ToByteArray()), 5.0); // the same vessel id, boxed again by the next module
            Assert.That(tally.StockOf(Gas, _ => Stock(9, 10)).Amount, Is.EqualTo(1));
        }
    }
}
