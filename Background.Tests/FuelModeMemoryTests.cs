using System.Linq;
using FNPlugin.Propulsion.Core;
using NUnit.Framework;

namespace Background.Tests
{
    /// <summary>The saved fuel of a thermal nozzle after Hydrazine left the list (todo/hydrazine-tz.md of the main project, Г2 п. 2).</summary>
    public class FuelModeMemoryTests
    {
        private static readonly string[] Old = { "LqdHydrogen", "LiquidFuel", "Diborane", "LqdMethane", "Hydrazine", "MonoPropellant", "LqdHelium", "LqdAmmonia" };
        private static readonly string[] New = { "LqdHydrogen", "LiquidFuel", "Diborane", "LqdMethane", "MonoPropellant", "LqdHelium", "LqdAmmonia" };
        private static readonly string[] OldAir = { "IntakeAir", "IntakeAirLqdMethane", "IntakeAirHydrazine", "IntakeAirLiquidFuel" };
        private static readonly string[] NewAir = { "IntakeAir", "IntakeAirLqdMethane", "IntakeAirMonoPropellant", "IntakeAirLiquidFuel" };

        private static string Now(string name) => name == "Hydrazine" ? "MonoPropellant" : name == "IntakeAirHydrazine" ? "IntakeAirMonoPropellant" : name;

        [Test]
        public void EveryFuelOfAnOldSaveStaysItself([Values(false, true)] bool withName, [Values(false, true)] bool jet, [Values(false, true)] bool improved)
        {
            var old = jet ? improved ? OldAir.Concat(Old).ToArray() : OldAir : Old;
            var now = jet ? improved ? NewAir.Concat(New).ToArray() : NewAir : New;
            for (var i = 0; i < old.Length; i++)
                Assert.That(now[FuelModeMemory.Find(now, withName ? old[i] : "", i, "Hydrazine", "MonoPropellant")], Is.EqualTo(Now(old[i])), old[i]);
        }

        [Test]
        public void ASaveOfThisVersionGoesByTheName()
        {
            for (var i = 0; i < New.Length; i++)
                Assert.That(FuelModeMemory.Find(New, New[i], 99, "Hydrazine", "MonoPropellant"), Is.EqualTo(i));
        }

        [Test]
        public void WithoutTheReplacementTheNumberStays()
        {
            for (var i = 0; i < Old.Length; i++)
            {
                Assert.That(FuelModeMemory.Find(Old, null, i, "Hydrazine", "MonoPropellant"), Is.EqualTo(i), "the list still has it");
                Assert.That(FuelModeMemory.Find(Old, "", i, "", ""), Is.EqualTo(i));
            }
        }

        [TestCase("Nothing", 3, 3)]
        [TestCase("Nothing", 50, 0)]
        [TestCase("", -1, 0)]
        [TestCase("", 50, 0)]
        public void AnUnknownFuelIsTheNumberWhileItIsInTheList(string name, int number, int now) =>
            Assert.That(FuelModeMemory.Find(New, name, number, "Hydrazine", "MonoPropellant"), Is.EqualTo(now));
    }
}
