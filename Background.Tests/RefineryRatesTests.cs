using FNPlugin.Background.Core;
using NUnit.Framework;

namespace Background.Tests
{
    /// <summary>The refinery's output goes with the power it gets (todo/kspie-refinery-slider.md).</summary>
    public class RefineryRatesTests
    {
        private const double FullMW = 20, Size = 0.5;

        /// <summary>What the two kinds of activities make of the three parameters, as a share of the full output of this refinery.</summary>
        private static void BothGroupsGive(RefineryRates rates, double size, double share)
        {
            Assert.That(rates.RateMultiplier / size, Is.EqualTo(share).Within(1e-12), "by the rate multiplier (Sabatier reactor...)");
            Assert.That(rates.PowerFraction * rates.ProductionModifier / size, Is.EqualTo(share).Within(1e-12), "by power and size (water electrolysis...)");
        }

        [TestCase(1.0)]
        [TestCase(0.5)]
        [TestCase(0.15)]
        [TestCase(0.005)]
        public void OutputIsTheSliderWhenThePowerIsThere(double slider)
        {
            var received = FullMW * slider; // all it asked for
            BothGroupsGive(new RefineryRates(received / FullMW, Size), Size, slider);
        }

        [TestCase(1.0, 5.0, 0.25)]
        [TestCase(0.5, 5.0, 0.25)] // asked for 10 MW, got 5
        [TestCase(0.5, 10.0, 0.5)]
        public void OutputIsTheReceivedPowerWhenItIsShort(double slider, double receivedMW, double share)
        {
            Assert.That(receivedMW, Is.LessThanOrEqualTo(FullMW * slider));
            BothGroupsGive(new RefineryRates(receivedMW / FullMW, Size), Size, share);
        }

        /// <summary>At full slider KSPIE 1.29.6 was right, its numbers stay: UpdateFrame(s r pm, s r, s pm) with s = 1.</summary>
        [TestCase(1.0)]
        [TestCase(0.37)]
        public void FullSliderIsAsBefore(double received)
        {
            var rates = new RefineryRates(received, Size);
            Assert.That(rates.RateMultiplier, Is.EqualTo(received * Size));
            Assert.That(rates.PowerFraction, Is.EqualTo(received));
            Assert.That(rates.ProductionModifier, Is.EqualTo(Size));
        }

        [TestCase(double.NaN)]
        [TestCase(double.PositiveInfinity)]
        [TestCase(-0.5)]
        [TestCase(0)]
        public void NoPowerOrGarbageMakesNothing(double received)
        {
            var rates = new RefineryRates(received, Size);
            Assert.That(rates.RateMultiplier, Is.EqualTo(0));
            Assert.That(rates.PowerFraction, Is.EqualTo(0));
        }
    }
}
