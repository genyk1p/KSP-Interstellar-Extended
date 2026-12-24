using InterstellarFuelSwitch.Background;
using NUnit.Framework;

namespace Background.Tests
{
    /// <summary>Hydrazine — MonoPropellant (todo/hydrazine-tz.md of the main project, Г1, Г5): 1.004 kg a unit, 5 units a litre — 4 kg a unit, 1 a litre.</summary>
    public class ResourceReplacementTests
    {
        private static ResourceReplacement Rule() => new ResourceReplacement { From = "Hydrazine", To = "MonoPropellant", CapacityShare = 0.2, AmountShare = 0.251 };

        [TestCase(8000, 8000, 1600, 1600)]      // full: a fifth of the mass does not fit
        [TestCase(4000, 8000, 1600, 1004)]      // half: nothing is lost
        [TestCase(6374.501992, 8000, 1600, 1600)]   // 80 % by volume of the new one: exactly full
        [TestCase(6000, 8000, 1600, 1506)]
        [TestCase(0, 8000, 1600, 0)]
        [TestCase(0, 0, 0, 0)]
        [TestCase(5, 0, 0, 0)]
        [TestCase(-1, 100, 20, 0)]
        public void ATankKeepsItsMassWhileItFits(double amount, double max, double newMax, double now)
        {
            Assert.That(Rule().Capacity(max), Is.EqualTo(newMax).Within(1e-6));
            Assert.That(Rule().Amount(amount, max), Is.EqualTo(now).Within(1e-3));
        }

        [Test]
        public void TheMassIsTheSame()
        {
            Assert.That(Rule().Amount(1000, 8000) * 4, Is.EqualTo(1000 * 1.004).Within(1e-9));
            Assert.That(Rule().Amount(8000, 8000) * 4, Is.EqualTo(8000 * 1.004 * 0.8).Within(35), "a full tank: about a fifth less");
        }

        [TestCase("Hydrazine", "MonoPropellant")]
        [TestCase("Oxidizer;Hydrazine;LqdOxygen", "Oxidizer;MonoPropellant;LqdOxygen")]
        [TestCase("HydrazineX;LiquidFuel", "HydrazineX;LiquidFuel")]
        [TestCase("", "")]
        [TestCase(null, null)]
        public void OnlyTheNameItselfIsChanged(string names, string now) => Assert.That(Rule().Renamed(names, ';'), Is.EqualTo(now));

        [Test]
        public void ABrokenRuleReplacesNothing()
        {
            Assert.That(Rule().IsValid, Is.True);
            foreach (var broken in new[]
            {
                new ResourceReplacement(), new ResourceReplacement { From = "A", To = "A", CapacityShare = 1, AmountShare = 1 },
                new ResourceReplacement { From = "A", To = "B", CapacityShare = 0, AmountShare = 1 }, new ResourceReplacement { From = "A", To = "B", CapacityShare = 1, AmountShare = double.NaN },
                new ResourceReplacement { From = "A", CapacityShare = 1, AmountShare = 1 }
            }) Assert.That(broken.IsValid, Is.False);
        }
    }
}
