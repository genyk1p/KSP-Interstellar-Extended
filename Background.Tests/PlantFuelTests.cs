using System;
using System.Collections.Generic;
using System.Linq;
using FNPlugin.Background.Core;
using NUnit.Framework;

namespace Background.Tests
{
    /// <summary>
    /// Reactors far from the player as near them (todo/testing-batch3-tz.md and testing-batch4-tz.md of the main project, part 1):
    /// one without fuel does not take a share of the demand, the fuel is chosen every step, each throttles by its own
    /// threshold, the minimum power reaches the battery.
    /// </summary>
    [TestFixture]
    public class PlantFuelTests
    {
        private const double StefanBoltzmann = 5.670374e-8;

        private static ReactorSpec Reactor(double thermalMW, double minimum, string fuel, double unitsPerMJ = 1e-6, bool own = false)
        {
            var reactor = new ReactorSpec { ThermalMW = thermalMW, HotBathK = 2500, MinimumThrottle = minimum };
            reactor.Fuels.Add(new ResourcePerMJ(fuel, unitsPerMJ, own));
            return reactor;
        }

        private static VesselSpec Plant(double radiatorAreaM2, params ReactorSpec[] reactors)
        {
            var spec = new VesselSpec();
            spec.Reactors.AddRange(reactors);
            for (var r = 0; r < reactors.Length; r++)
                spec.Generators.Add(new GeneratorSpec { Reactor = r, Mode = GeneratorMode.Thermal, MaxEfficiency = 0.6 });
            spec.Radiators.Add(new RadiatorSpec { StefanArea = StefanBoltzmann * radiatorAreaM2 * 1e-6, MaxTemperatureK = 2000, EnvironmentMaxK = 2000 });
            return spec;
        }

        private static SteadyState Solve(VesselSpec spec, double requestMW, IDictionary<string, double> stock, double elapsed, out string limiting)
        {
            double Amount(int r, ResourcePerMJ fuel) => stock.TryGetValue((fuel.Own ? r + ":" : "") + fuel.Resource, out var amount) ? amount : 0;
            var missing = PlantFuel.Begin(spec, Amount, null, false);
            var state = PlantFuel.Solve(spec, () => SteadyStateSolver.Solve(spec, requestMW), Amount, elapsed, false, out limiting);
            limiting = limiting ?? missing;
            return state;
        }

        private static double Burnt(VesselSpec spec, SteadyState state, int reactor, double elapsed) =>
            SteadyStateSolver.ReactorMegajoulesPerSecond(spec, state, reactor) * spec.Reactors[reactor].Fuels[0].UnitsPerMJ * elapsed;

        [Test]
        public void AnEmptyReactorLeavesTheWholeDemandToTheOther()
        {
            // the report's vessel: a pebble bed out of uranium nitride beside a full liquid metal reactor, 20 EC/s
            var spec = Plant(2000, Reactor(2000, 0.045, "UraniumNitride"), Reactor(220, 0.01, "EnrichedUranium"));
            var state = Solve(spec, 0.02, new Dictionary<string, double> { ["EnrichedUranium"] = 1000 }, 21000, out var limiting);

            Assert.That(state.ElectricMW, Is.EqualTo(0.02).Within(1e-9));
            Assert.That(state.ReactorPowerRatio[0], Is.EqualTo(0), "it neither runs nor heats");
            Assert.That(state.GeneratorElectricMW[1], Is.EqualTo(0.02).Within(1e-9));
            Assert.That(limiting, Is.EqualTo("UraniumNitride"));
            var alone = SteadyStateSolver.Solve(Plant(2000, Reactor(220, 0.01, "EnrichedUranium")), 0.02);
            Assert.That(state.WasteHeatMW, Is.EqualTo(alone.WasteHeatMW).Within(1e-9), "as the full one alone");
        }

        [Test]
        public void FuelForAPartOfTheStepIsBurntAndTheOtherReactorTakesTheRest()
        {
            var spec = Plant(20000, Reactor(1000, 0, "A"), Reactor(1000, 0, "B"));
            const double elapsed = 1000;
            var full = SteadyStateSolver.Solve(spec, 100);
            var need = SteadyStateSolver.ReactorMegajoulesPerSecond(spec, full, 0) * 1e-6 * elapsed;
            var state = Solve(spec, 100, new Dictionary<string, double> { ["A"] = need / 4, ["B"] = 1000 }, elapsed, out var limiting);

            Assert.That(limiting, Is.EqualTo("A"));
            Assert.That(state.ElectricMW, Is.EqualTo(100).Within(1e-6));
            Assert.That(Burnt(spec, state, 0, elapsed), Is.EqualTo(need / 4).Within(need * 1e-3), "what there was is burnt, no more");
            Assert.That(state.GeneratorElectricMW[1], Is.InRange(75.0, 100.0));
        }

        [Test]
        public void TheMinimumPowerBurnsTheLastOfTheFuel()
        {
            // the reactor holds 10 % whatever is asked; with fuel for a third of the step it burns that third, not a tenth of it
            var spec = Plant(20000, Reactor(1000, 0.1, "A"));
            const double elapsed = 1000;
            var state = Solve(spec, 0.001, new Dictionary<string, double> { ["A"] = 100 * 1e-6 * elapsed / 3 }, elapsed, out _);
            Assert.That(Burnt(spec, state, 0, elapsed), Is.EqualTo(100 * 1e-6 * elapsed / 3).Within(1e-9));
            Assert.That(spec.Reactors[0].FuelShare, Is.EqualTo(1 / 3.0).Within(1e-9));
        }

        [Test]
        public void ReactorsShareTheStockOfOneFuelByTheirNeed()
        {
            var spec = Plant(20000, Reactor(1000, 0, "A"), Reactor(500, 0, "A"));
            const double elapsed = 1000;
            var full = SteadyStateSolver.Solve(spec, 100);
            var need = (SteadyStateSolver.ReactorMegajoulesPerSecond(spec, full, 0) + SteadyStateSolver.ReactorMegajoulesPerSecond(spec, full, 1)) * 1e-6 * elapsed;
            var state = Solve(spec, 100, new Dictionary<string, double> { ["A"] = need / 2 }, elapsed, out _);

            Assert.That(Burnt(spec, state, 0, elapsed) + Burnt(spec, state, 1, elapsed), Is.LessThanOrEqualTo(need / 2 * (1 + 1e-6)));
            Assert.That(state.ElectricMW, Is.InRange(45.0, 60.0), "half the fuel, about half the power");
        }

        [Test]
        public void AFuelInsideTheReactorIsItsOwn()
        {
            // full cargo tanks do not feed a reactor that is refuelled by hand
            var spec = Plant(2000, Reactor(1000, 0, "UF4", own: true), Reactor(1000, 0, "UF4", own: true));
            var state = Solve(spec, 10, new Dictionary<string, double> { ["UF4"] = 1e6, ["1:UF4"] = 100 }, 1000, out var limiting);
            Assert.That(state.ReactorPowerRatio[0], Is.EqualTo(0));
            Assert.That(state.ElectricMW, Is.EqualTo(10).Within(1e-9));
            Assert.That(limiting, Is.EqualTo("UF4 inside the reactor"));
        }

        [Test]
        public void AStoppedReactorIsOutOfThePlant()
        {
            var spec = Plant(2000, Reactor(1000, 0.1, "A"), Reactor(1000, 0, "B"));
            Assert.That(PlantFuel.Begin(spec, (r, fuel) => 1000, r => r == 0, false), Is.Null);
            var state = SteadyStateSolver.Solve(spec, 10);
            Assert.That(state.ReactorPowerRatio[0], Is.EqualTo(0));
            Assert.That(state.ElectricMW, Is.EqualTo(10).Within(1e-9));
            PlantFuel.Begin(spec, (r, fuel) => 1000, null, false);
            Assert.That(spec.Reactors[0].PowerCap, Is.EqualTo(1), "the next step starts anew");
        }

        [Test]
        public void ATokamakWithFuelForAPartOfTheStepPaysItsPlasmaForThatPart()
        {
            VesselSpec Tokamak()
            {
                var reactor = Reactor(4000, 0, "D");
                reactor.Upkeep = new PlasmaUpkeep { FullMW = 60, Exponent = 1.5, MinimumShare = 0.1 };
                return Plant(20000, reactor, Reactor(1000, 0, "B"));
            }
            const double elapsed = 1000;
            var full = SteadyStateSolver.Solve(Tokamak(), 100);
            var need = full.ReactorPowerRatio[0] * 4000 * 1e-6 * elapsed;
            var spec = Tokamak();
            var state = Solve(spec, 100, new Dictionary<string, double> { ["D"] = need / 100, ["B"] = 1000 }, elapsed, out _);
            Assert.That(state.PlasmaUnsustained, Is.False, "a hundredth of the step does not stop the plant");
            Assert.That(state.ElectricMW, Is.EqualTo(100).Within(1e-6));
            Assert.That(state.ReactorUpkeepMW[0], Is.EqualTo(full.ReactorUpkeepMW[0] / 100).Within(full.ReactorUpkeepMW[0] * 0.005));
        }

        // ---------------------------------------------------------------- the fuel variant

        private static FuelVariant Variant(string name, params (string resource, double perMJ)[] fuels)
        {
            var variant = new FuelVariant { Name = name };
            variant.Fuels.AddRange(fuels.Select(f => new ResourcePerMJ(f.resource, f.perMJ)));
            return variant;
        }

        [Test]
        public void TheVariantWithTheBestSupplyIsBurnt_TheFirstAmongEquals()
        {
            var variants = new[] { Variant("gas", ("Deuterium", 1e-3)), Variant("liquid", ("LqdDeuterium", 1e-6)) };
            int Pick(double gas, double liquid, double elapsed) =>
                PlantFuel.Pick(variants, f => f.Resource == "Deuterium" ? gas : liquid, 1000, elapsed);

            Assert.That(Pick(5, 100, 1), Is.EqualTo(0), "both last for the step: the list's order");
            Assert.That(Pick(0, 100, 1), Is.EqualTo(1), "the gas has run out");
            Assert.That(Pick(5, 100, 20000), Is.EqualTo(1), "a long step: the gas lasts for a ten thousandth of it");
            Assert.That(Pick(0, 0, 1), Is.EqualTo(0), "nothing at all: the first");
            Assert.That(PlantFuel.Pick(new FuelVariant[0], f => 1, 1000, 1), Is.EqualTo(-1));
        }

        [Test]
        public void AVariantIsAsGoodAsItsScarcestFuel()
        {
            var variants = new[] { Variant("mixed", ("A", 1e-6), ("B", 1e-6)), Variant("other", ("C", 1e-6)) };
            var stock = new Dictionary<string, double> { ["A"] = 100, ["B"] = 0, ["C"] = 0.001 };
            Assert.That(PlantFuel.Pick(variants, f => stock[f.Resource], 1000, 1000), Is.EqualTo(1));
        }

        // ---------------------------------------------------------------- each reactor's own overheat threshold

        private static ReactorSpec GasCore(double thermalMW) => new ReactorSpec
        {
            ThermalMW = thermalMW, HotBathK = 9000, OverheatFill = 0.2, OverheatMultiplier = 2, OverheatExponent = 2, MinimumOverheat = 0.01
        };

        [TestCase(0.1, 1)]
        [TestCase(0.2, 1)]
        [TestCase(0.45, 0.75)]
        [TestCase(0.7, 0.01)]
        [TestCase(0.95, 0.01)]
        public void TheGasCoreReactorThrottlesSmoothly(double fill, double factor) =>
            Assert.That(GasCore(1000).OverheatFactor(fill), Is.EqualTo(factor).Within(1e-9));

        [Test]
        public void TheOrdinaryReactorAndAReceiverDoNotThrottleBelowTheirs()
        {
            var ordinary = new ReactorSpec { ThermalMW = 1000 };
            Assert.That(ordinary.OverheatFactor(0.95), Is.EqualTo(1));
            Assert.That(ordinary.OverheatFactor(1), Is.EqualTo(0.75).Within(1e-9), "as InterstellarReactor at a full bar");
            Assert.That(new ReactorSpec { ThrottlesOnOverheat = false }.OverheatFactor(1), Is.EqualTo(1));
        }

        [Test]
        public void AThresholdOfOneReactorDoesNotHoldTheOtherDown()
        {
            // the report's vessel: a molten salt reactor beside a gas core rocket never started (its reactor idles)
            var salt = Plant(1000, Reactor(450, 0.135, "UF4"));
            var both = Plant(1000, Reactor(450, 0.135, "UF4"), GasCore(3000));
            both.Generators.RemoveAt(1);
            var alone = SteadyStateSolver.Solve(salt, 100);
            var together = SteadyStateSolver.Solve(both, 100);
            Assert.That(alone.ElectricMW, Is.GreaterThan(0));
            Assert.That(together.ElectricMW, Is.EqualTo(alone.ElectricMW).Within(1e-6));
            Assert.That(SteadyStateSolver.MaximumFill(both), Is.EqualTo(0.95));
        }

        [Test]
        public void TheGasCoreReactorSettlesWhereItsThrottleMeetsTheRadiators()
        {
            var spec = Plant(1000, GasCore(1000));
            var most = SteadyStateSolver.MaximumElectricMW(spec);
            var state = SteadyStateSolver.Solve(spec, most);
            Assert.That(state.WasteHeatFill, Is.GreaterThan(0.2), "past the threshold, not at it");
            Assert.That(state.ElectricMW, Is.LessThan(most));
            Assert.That(state.HeatLimited, Is.True);
            Assert.That(state.Overheated, Is.False);
            Assert.That(state.ReactorPowerRatio[0], Is.LessThanOrEqualTo(spec.Reactors[0].OverheatFactor(state.WasteHeatFill) + 1e-6));
            Assert.That(SteadyStateSolver.Radiated(spec, state.WasteHeatFill), Is.EqualTo(state.WasteHeatMW).Within(1e-3 * state.WasteHeatMW));
        }

        // ---------------------------------------------------------------- the minimum power

        [Test]
        public void TheMinimumPowerIsSpareElectricity()
        {
            // a molten salt reactor at 13.5 % beside an asked 20 EC/s: hundreds of times more is converted anyway
            var spec = Plant(3000, Reactor(450, 0.135, "UF4"));
            var state = SteadyStateSolver.Solve(spec, 0.02);
            var made = 450 * 0.135 * state.GeneratorEfficiency[0];
            Assert.That(state.ElectricMW, Is.EqualTo(0.02).Within(1e-12));
            Assert.That(state.SpareElectricMW, Is.EqualTo(made - 0.02).Within(1e-9));
            Assert.That(SteadyStateSolver.Solve(spec, 100).SpareElectricMW, Is.EqualTo(0).Within(1e-9), "above the minimum nothing is spare");
        }
    }

    /// <summary>What the rest of an unloaded vessel takes: Kerbalism's account, the battery without it.</summary>
    [TestFixture]
    public class ElectricDemandAccountTests
    {
        [Test]
        public void TheAccountIsTheConsumption_AtOnce()
        {
            var demand = new ElectricDemand();
            // the first step after sunset: the battery is full, the account says 20 EC/s (the panels left out)
            Assert.That(demand.Request(1960, 2000, 10000, 20), Is.EqualTo(20).Within(1e-9));
            Assert.That(demand.ConsumptionPerSecond, Is.EqualTo(20));
        }

        [Test]
        public void TheAccountOfAnEmptyBatteryIsCut_TheNeedOfTheDayIsAsked()
        {
            // a base whose processes take 20 EC/s and are cut to the charge there is, 1 EC/s of direct use; panels of 60 by day
            var demand = new ElectricDemand();
            const double capacity = 2000, hour = 3600;
            double amount = capacity, made = 0, processes = 20;
            int Night(double firstStepLight)
            {
                var light = firstStepLight;
                for (var step = 1; step < 100; step++)
                {
                    // the panels are taken as whole: the light of a step the sun sets in is not known beforehand here
                    var panels = light > 0 ? 60 : 0;
                    made = demand.Request(amount, capacity, hour, processes + 1 - panels, processes + 1);
                    demand.Produced(amount, made, hour);
                    var have = amount + (made + 60 * light - 1) * hour;
                    processes = Math.Max(0, Math.Min(20, have / hour));
                    amount = Math.Max(0, Math.Min(capacity, have - processes * hour));
                    light = 0;
                    if (step > 1 && processes > 19.999) return step;
                }
                return 100;
            }
            demand.Request(amount, capacity, hour, 21 - 60, 21);
            demand.Produced(amount, 0, hour);
            Assert.That(Night(0.1), Is.LessThanOrEqualTo(2), "the step after the sunset runs the base whole");

            // nothing seen of it by day (the ship was just left): four times more every step
            demand = new ElectricDemand();
            amount = 0;
            processes = 0;
            demand.Request(amount, capacity, hour, 1, 1);
            demand.Produced(amount, 0, hour);
            Assert.That(Night(0), Is.LessThanOrEqualTo(5));
        }

        [Test]
        public void APlantThatGivesAllItCanIsNotAskedForMore()
        {
            var demand = new ElectricDemand();
            demand.Produced(100, 0, 3600);
            demand.Request(100, 2000, 3600, 20, 20);
            demand.Produced(100, 5, 3600);              // limited: 5 of 20
            Assert.That(demand.Request(0, 2000, 3600, 6, 6), Is.EqualTo(6 + 0.98 * 2000 / 3600).Within(1e-9));
        }

        [Test]
        public void ABatteryAgedBetweenStepsIsNotAConsumption()
        {
            var demand = new ElectricDemand();
            var request = 0.0;
            for (var i = 0; i < 50; i++)
            {
                var capacity = 4000 * Math.Pow(0.99, i);
                request = demand.Request(capacity * 0.98, capacity, 100, 5);
                demand.Produced(capacity * 0.98, request, 100);
            }
            Assert.That(request, Is.EqualTo(5).Within(1e-9));
        }

        [Test]
        public void WithoutTheAccount_AnEmptyBatteryAsksForTheMostEverSeen()
        {
            var demand = new ElectricDemand();
            void Step(double before, double after, double elapsed)
            {
                demand.Produced(before, demand.Request(before, 2000, elapsed), elapsed);
                _ = after;
            }
            // a night at 20 EC/s measured on short steps, then a day (the battery full), then dark again
            var amount = 1000.0;
            for (var i = 0; i < 10; i++)
            {
                var made = demand.Request(amount, 2000, 10);
                demand.Produced(amount, made, 10);
                amount = Math.Max(0, Math.Min(2000, amount + (made - 20) * 10));
            }
            Assert.That(demand.ConsumptionPerSecond, Is.EqualTo(20).Within(1e-6));
            for (var i = 0; i < 10; i++) Step(2000, 2000, 10000);
            Assert.That(demand.ConsumptionPerSecond, Is.LessThan(1));
            Step(2000, 0, 10000);
            Assert.That(demand.Request(0, 2000, 10000), Is.GreaterThanOrEqualTo(20), "not from zero again");
        }

        [Test]
        public void ConsumersGetTheSurplusAndTheBatteryDownToItsFloor()
        {
            var demand = new ElectricDemand();
            demand.Request(1000, 1000, 2000, -30);   // panels: 30 EC/s more than the vessel takes
            Assert.That(demand.ForConsumers(1000, 1000, 2000, 0.5), Is.EqualTo(30.25).Within(1e-9));
            Assert.That(demand.ForConsumers(250, 1000, 1000, 0.5), Is.EqualTo(29.75).Within(1e-9), "a battery below the floor is filled first");
            demand.Request(1000, 1000, 2000, 10);    // no surplus: the battery to a half, as before
            Assert.That(demand.ForConsumers(1000, 1000, 2000, 0.5), Is.EqualTo(0.25).Within(1e-9));
            Assert.That(demand.ForConsumers(400, 1000, 2000, 0.5), Is.EqualTo(0));
        }
    }
}
