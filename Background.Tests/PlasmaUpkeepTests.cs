using System;
using System.Linq;
using FNPlugin.Background.Core;
using NUnit.Framework;

namespace Background.Tests
{
    /// <summary>
    /// Step Т6-0 (todo/trials-tz.md): fusion reactors' plasma upkeep (PlasmaUpkeep) and MHD generators' own hot bath
    /// (GeneratorSpec.HotBathK) in the steady-state model.
    /// </summary>
    [TestFixture]
    public class PlasmaUpkeepTests
    {
        private const double StefanBoltzmann = 5.670374e-8;

        /// <summary>A charged power reactor with a direct converter (efficiency independent of the radiators) and big radiators.</summary>
        private static VesselSpec ChargedPlant(double chargedMW, double efficiency, PlasmaUpkeep upkeep, double radiatorAreaM2 = 1e5)
        {
            var spec = new VesselSpec();
            var reactor = new ReactorSpec { ThermalMW = 0, ChargedMW = chargedMW, HotBathK = 3000, Upkeep = upkeep };
            reactor.Fuels.Add(new ResourcePerMJ("Deuterium", 1e-6));
            spec.Reactors.Add(reactor);
            spec.Generators.Add(new GeneratorSpec { Reactor = 0, Mode = GeneratorMode.Charged, MaxEfficiency = efficiency });
            spec.Radiators.Add(new RadiatorSpec { StefanArea = StefanBoltzmann * radiatorAreaM2 * 1e-6, MaxTemperatureK = 3500, EnvironmentMaxK = 3500 });
            return spec;
        }

        private static PlasmaUpkeep Tokamak(double fullMW) =>
            new PlasmaUpkeep { FullMW = fullMW, Exponent = 1.5, MinimumShare = 0.1, WasteHeatShare = 0.1 };

        private static PlasmaUpkeep Inertial(double fullMW) =>
            new PlasmaUpkeep { FullMW = fullMW, Exponent = 1, MinimumShare = 0, WasteHeatShare = 0.1 };

        private static void AssertSane(VesselSpec spec, SteadyState state, double requested, string what = "")
        {
            Assert.That(double.IsNaN(state.ElectricMW) || double.IsInfinity(state.ElectricMW), Is.False, "electric power finite " + what);
            Assert.That(state.ElectricMW, Is.GreaterThanOrEqualTo(0), what);
            Assert.That(state.ElectricMW, Is.LessThanOrEqualTo(Math.Max(0, requested) * (1 + 1e-9) + 1e-12), what);
            Assert.That(state.ElectricMW, Is.EqualTo(state.GeneratorElectricMW.Sum()).Within(1e-9 * Math.Max(1, state.ElectricMW)), what);
            for (var r = 0; r < spec.Reactors.Count; r++)
            {
                Assert.That(state.ReactorPowerRatio[r], Is.InRange(0.0, 1.0), what);
                Assert.That(state.ReactorUpkeepMW[r], Is.GreaterThanOrEqualTo(0), what);
                Assert.That(double.IsNaN(state.ReactorUpkeepMW[r]), Is.False, what);
            }
            // what the vessel gets and what feeds the plasma together come from the generators: no power from nothing
            var gross = state.ElectricMW + state.ReactorUpkeepMW.Sum();
            // (the background step bills each generator's gross output and each plasma by its own reactor's fuel share)
            Assert.That(state.GeneratorGrossMW.Sum(), Is.EqualTo(gross).Within(1e-6 * Math.Max(1, gross)), "gross = delivered + upkeep " + what);
            var sources = 0.0;
            for (var r = 0; r < spec.Reactors.Count; r++)
                sources += state.ReactorPowerRatio[r] * (spec.Reactors[r].ThermalMW + spec.Reactors[r].ChargedMW);
            Assert.That(gross, Is.LessThanOrEqualTo(sources * (1 + 1e-9) + 1e-9), "no free power " + what);
            if (state.Overheated || state.PlasmaUnsustained)
            {
                Assert.That(state.ElectricMW, Is.EqualTo(0), what);
                Assert.That(state.ReactorPowerRatio.All(x => x == 0), Is.True, what);
                Assert.That(state.ReactorUpkeepMW.All(x => x == 0), Is.True, what);
            }
            else
                Assert.That(SteadyStateSolver.Radiated(spec, state.WasteHeatFill), Is.EqualTo(state.WasteHeatMW).Within(1e-5 * Math.Max(1, state.WasteHeatMW)), "heat balance " + what);
        }

        [Test]
        public void PowerMW_Tokamak_MinimumShareAndExponent()
        {
            var upkeep = Tokamak(100);
            Assert.That(upkeep.PowerMW(0), Is.EqualTo(10).Within(1e-12), "a fed plasma (ratio kept above 0 by its own demand) never needs less than the minimum share");
            Assert.That(upkeep.PowerMW(0.04), Is.EqualTo(10).Within(1e-12));
            Assert.That(upkeep.PowerMW(0.5), Is.EqualTo(100 * Math.Pow(0.5, 1.5)).Within(1e-9));
            Assert.That(upkeep.PowerMW(1), Is.EqualTo(100).Within(1e-12));

            upkeep.RatioCap = 0.5; // power slider at 50 %: KSPIE caps reactor_power_ratio there
            Assert.That(upkeep.PowerMW(1), Is.EqualTo(100 * Math.Pow(0.5, 1.5)).Within(1e-9));
            upkeep.MinimumRatio = 1; // minReactorRatio = 1 (cyclotron)
            Assert.That(upkeep.PowerMW(0), Is.EqualTo(100).Within(1e-12));
        }

        [Test]
        public void PowerMW_Inertial_Proportional()
        {
            var upkeep = Inertial(100);
            Assert.That(upkeep.PowerMW(0), Is.EqualTo(0));
            Assert.That(upkeep.PowerMW(0.3), Is.EqualTo(30).Within(1e-12));
            Assert.That(new PlasmaUpkeep().PowerMW(0.5), Is.EqualTo(0), "no upkeep without FullMW");
        }

        [Test]
        public void Inertial_GeneratorsFeedThePlasmaFirst()
        {
            // 1000 MW charged at 50 %: the converter draws 2G for a gross G and asks for k × 2G (k = 1.1), so
            // ρ = k × 2G / 1000, U = 100 ρ, G − U = 200 -> G = 200 / (1 − 0.2 k)
            var k = SteadyStateSolver.ChargedRequestFactor;
            var gross = 200 / (1 - 0.2 * k);
            var spec = ChargedPlant(1000, 0.5, Inertial(100));
            var state = SteadyStateSolver.Solve(spec, 200);

            AssertSane(spec, state, 200);
            Assert.That(state.ElectricMW, Is.EqualTo(200).Within(1e-9));
            Assert.That(state.ReactorPowerRatio[0], Is.EqualTo(k * 2 * gross / 1000).Within(1e-9));
            Assert.That(state.ReactorUpkeepMW[0], Is.EqualTo(gross - 200).Within(1e-9));
            // heat: the converter loses half of the 2G it draws, the plasma turns 10 % of its upkeep into heat
            Assert.That(state.WasteHeatMW, Is.EqualTo(gross + 0.1 * (gross - 200)).Within(1e-6));
            // fuel for the reactor's power: ρ × 1000 MW × 1e-6 per MJ
            Assert.That(SteadyStateSolver.ResourceRates(spec, state)["Deuterium"], Is.EqualTo(-k * 2 * gross * 1e-6).Within(1e-15));
        }

        [Test]
        public void Inertial_NetCapacityIsTheLimit()
        {
            // gross at most 500 MW, upkeep 100 MW at full power: the vessel gets at most 400
            var spec = ChargedPlant(1000, 0.5, Inertial(100));
            var state = SteadyStateSolver.Solve(spec, 10000);

            AssertSane(spec, state, 10000);
            Assert.That(state.ElectricMW, Is.EqualTo(400).Within(1e-6));
            Assert.That(state.ReactorPowerRatio[0], Is.EqualTo(1).Within(1e-9));
            Assert.That(state.HeatLimited, Is.False);
            Assert.That(state.CapacityMW, Is.EqualTo(500).Within(1e-9), "the generators' capacity is what they make in all, as KSPIE's stable supply");
        }

        [Test]
        public void Tokamak_IdleStillFeedsItsPlasma()
        {
            // nothing asked: the plasma alone takes 10 % of 100 MW; G = 10 MW, drawn 20, asked 22 -> ratio 0.022
            // (0.022^1.5 < 0.1)
            var spec = ChargedPlant(1000, 0.5, Tokamak(100));
            var state = SteadyStateSolver.Solve(spec, 0);

            AssertSane(spec, state, 0);
            Assert.That(state.ElectricMW, Is.EqualTo(0));
            Assert.That(state.ReactorUpkeepMW[0], Is.EqualTo(10).Within(1e-9));
            Assert.That(state.ReactorPowerRatio[0], Is.EqualTo(0.022).Within(1e-9));
            Assert.That(state.PlasmaUnsustained, Is.False);
            Assert.That(SteadyStateSolver.ResourceRates(spec, state)["Deuterium"], Is.EqualTo(-22 * 1e-6).Within(1e-15));
        }

        [Test]
        public void Tokamak_UpkeepAboveTheGenerators_PlasmaUnsustained()
        {
            // even idle the plasma needs 0.1 × 6000 = 600 MW, the generators make 500 at most
            var spec = ChargedPlant(1000, 0.5, Tokamak(6000));
            var state = SteadyStateSolver.Solve(spec, 100);

            AssertSane(spec, state, 100);
            Assert.That(state.PlasmaUnsustained, Is.True);
            Assert.That(state.Overheated, Is.False);
            Assert.That(state.WasteHeatFill, Is.EqualTo(0));
            Assert.That(SteadyStateSolver.ResourceRates(spec, state)["Deuterium"], Is.EqualTo(0), "a stopped plant burns nothing");
        }

        [Test]
        public void InfiniteElectricityCheat_UpkeepIsFree()
        {
            var spec = ChargedPlant(1000, 0.5, Tokamak(6000));
            spec.FreeElectricity = true;
            var state = SteadyStateSolver.Solve(spec, 100);

            AssertSane(spec, state, 100);
            Assert.That(state.PlasmaUnsustained, Is.False);
            Assert.That(state.ElectricMW, Is.EqualTo(100).Within(1e-9));
            Assert.That(state.ReactorUpkeepMW[0], Is.EqualTo(0));
            Assert.That(state.ReactorPowerRatio[0], Is.EqualTo(0.22).Within(1e-9));
        }

        [Test]
        public void Tokamak_UpkeepHeatCannotBeCooled_Overheated()
        {
            // the idle plasma takes 0.1 × 1000 = 100 MW, fed from 200 MW drawn: 100 MW of converter heat + 10 MW of
            // plasma heat; a 1 m² radiator at 3500 K sheds about 8.5 MW
            var spec = ChargedPlant(2000, 0.5, Tokamak(1000), radiatorAreaM2: 1);
            var state = SteadyStateSolver.Solve(spec, 0);

            AssertSane(spec, state, 0);
            Assert.That(state.Overheated, Is.True);
            Assert.That(state.PlasmaUnsustained, Is.False);
        }

        [Test]
        public void MhdGenerator_UsesItsOwnHotBath()
        {
            // a thermal reactor (hot bath 3000 K) with an MHD generator whose plasma hot bath is 6000 K
            var spec = new VesselSpec();
            var reactor = new ReactorSpec { ThermalMW = 500, ChargedMW = 500, HotBathK = 3000 };
            spec.Reactors.Add(reactor);
            spec.Generators.Add(new GeneratorSpec { Reactor = 0, Mode = GeneratorMode.Thermal, MaxEfficiency = 0.65, UsesChargedPower = true, HotBathK = 6000 });
            spec.Radiators.Add(new RadiatorSpec { StefanArea = StefanBoltzmann * 2000 * 1e-6, MaxTemperatureK = 3500, EnvironmentMaxK = 3500 });

            var state = SteadyStateSolver.Solve(spec, 100);
            AssertSane(spec, state, 100);
            var coldBath = SteadyStateSolver.VesselRadiatorTemperature(spec, state.WasteHeatFill);
            Assert.That(coldBath, Is.GreaterThan(0));
            Assert.That(state.GeneratorEfficiency[0], Is.EqualTo(0.65 * (1 - 0.75 * coldBath / 6000)).Within(1e-9));

            // the same generator on the reactor's hot bath is less efficient
            spec.Generators[0].HotBathK = 0;
            var reactorBath = SteadyStateSolver.Solve(spec, 100);
            Assert.That(reactorBath.GeneratorEfficiency[0], Is.LessThan(state.GeneratorEfficiency[0]));
        }

        [Test]
        public void TokamakWithMhd_FuelFollowsTheGrossPower()
        {
            // a thermal + charged fusion reactor feeding its plasma through an MHD generator
            var spec = new VesselSpec();
            var reactor = new ReactorSpec { ThermalMW = 200, ChargedMW = 800, HotBathK = 3000, Upkeep = Tokamak(50) };
            reactor.Fuels.Add(new ResourcePerMJ("Helium3", 2e-7));
            spec.Reactors.Add(reactor);
            spec.Generators.Add(new GeneratorSpec { Reactor = 0, Mode = GeneratorMode.Thermal, MaxEfficiency = 0.7, UsesChargedPower = true, HotBathK = 8000 });
            spec.Radiators.Add(new RadiatorSpec { StefanArea = StefanBoltzmann * 5000 * 1e-6, MaxTemperatureK = 3500, EnvironmentMaxK = 3500 });

            var state = SteadyStateSolver.Solve(spec, 150);
            AssertSane(spec, state, 150);
            Assert.That(state.ElectricMW, Is.EqualTo(150).Within(1e-6));
            // gross = what the generator makes from what it draws = net + upkeep
            var drawn = state.ReactorPowerRatio[0] * 1000;
            Assert.That(drawn * state.GeneratorEfficiency[0], Is.EqualTo(150 + state.ReactorUpkeepMW[0]).Within(1e-6));
            Assert.That(state.ReactorUpkeepMW[0], Is.EqualTo(Tokamak(50).PowerMW(state.ReactorPowerRatio[0])).Within(1e-9));
            Assert.That(SteadyStateSolver.ResourceRates(spec, state)["Helium3"], Is.EqualTo(-drawn * 2e-7).Within(1e-12));
        }

        [Test]
        public void UpkeepGrowingFasterThanOutput_PlantStillRuns()
        {
            // review (pr-test-analyzer): at full draw the upkeep (400) exceeds the generators' 300 MW, but the plasma is fed
            // lower down: idle G = 40 at ρ = 1.1 × G / 0.3 / 1000 = 0.1467 (0.1467^1.5 < 0.1, U = 40); 10 MW asked: G = 50
            var spec = ChargedPlant(1000, 0.3, Tokamak(400));
            var idle = SteadyStateSolver.Solve(spec, 0);
            AssertSane(spec, idle, 0, "idle");
            Assert.That(idle.PlasmaUnsustained, Is.False);
            Assert.That(idle.ReactorUpkeepMW[0], Is.EqualTo(40).Within(1e-6));
            Assert.That(idle.ReactorPowerRatio[0], Is.EqualTo(1.1 * 40 / 300).Within(1e-9));

            var asked = SteadyStateSolver.Solve(spec, 10);
            AssertSane(spec, asked, 10, "10 MW");
            Assert.That(asked.ElectricMW, Is.EqualTo(10).Within(1e-9));
            Assert.That(asked.ReactorPowerRatio[0], Is.EqualTo(1.1 * 50 / 300).Within(1e-9));

            // review (silent-failure-hunter): 600 MW at full, generators 500 MW; 20 MW asked: G = 80, ρ = 1.1 × 160 / 1000
            var second = ChargedPlant(1000, 0.5, Tokamak(600));
            var twenty = SteadyStateSolver.Solve(second, 20);
            AssertSane(second, twenty, 20, "20 MW");
            Assert.That(twenty.ElectricMW, Is.EqualTo(20).Within(1e-9));
            Assert.That(twenty.ReactorPowerRatio[0], Is.EqualTo(0.176).Within(1e-9));

            // review (code-reviewer): Mk1 direct converter (0.75), 700 MW at full; 30 MW asked: G = 100, ρ = 0.1467, not 1
            var third = ChargedPlant(1000, 0.75, Tokamak(700));
            var thirty = SteadyStateSolver.Solve(third, 30);
            AssertSane(third, thirty, 30, "30 MW");
            Assert.That(thirty.ReactorPowerRatio[0], Is.EqualTo(1.1 * 100 / 0.75 / 1000).Within(1e-9));
            Assert.That(thirty.ReactorUpkeepMW[0], Is.EqualTo(70).Within(1e-6));
        }

        [Test]
        public void SeveralFeedingPoints_TheLowestIsTaken()
        {
            // review: G − U(G) = 30 also at ρ ≈ 0.84; the plant settles at the lowest: G = 90, ρ = 0.198, U = 60
            var upkeep = new PlasmaUpkeep { FullMW = 600, Exponent = 1.5, MinimumShare = 0.1, RatioCap = 0.7 };
            var spec = ChargedPlant(1000, 0.5, upkeep);
            var state = SteadyStateSolver.Solve(spec, 30);

            AssertSane(spec, state, 30);
            Assert.That(state.ReactorPowerRatio[0], Is.EqualTo(0.198).Within(1e-9));
            Assert.That(state.ReactorUpkeepMW[0], Is.EqualTo(60).Within(1e-6));
        }

        [Test]
        public void ConsumerHeat_IsChargedOnTheDeliveredPower()
        {
            // the consumers turn what they get (200 MW) into heat, not the gross power that also feeds the plasma
            var k = SteadyStateSolver.ChargedRequestFactor;
            var gross = 200 / (1 - 0.2 * k);
            var spec = ChargedPlant(1000, 0.5, Inertial(100));
            var state = SteadyStateSolver.Solve(spec, 200, 0, 1.0);

            AssertSane(spec, state, 200);
            Assert.That(state.WasteHeatMW, Is.EqualTo(gross + 0.1 * (gross - 200) + 200).Within(1e-6));
        }

        [Test]
        public void PowerSlider_CapsTheUpkeepRatio()
        {
            var upkeep = Tokamak(100);
            upkeep.RatioCap = 0.5;
            Assert.That(upkeep.PowerMW(0.3), Is.EqualTo(100 * Math.Pow(0.3, 1.5)).Within(1e-9), "a cap, not a scale");

            // at full draw the ratio is 1, the upkeep stays at the cap: net = 500 − 100 × 0.5^1.5
            var spec = ChargedPlant(1000, 0.5, upkeep);
            var full = SteadyStateSolver.Solve(spec, 10000);
            AssertSane(spec, full, 10000);
            Assert.That(full.ElectricMW, Is.EqualTo(500 - 100 * Math.Pow(0.5, 1.5)).Within(1e-6));

            var part = SteadyStateSolver.Solve(spec, 150);
            AssertSane(spec, part, 150);
            Assert.That(part.ReactorPowerRatio[0], Is.LessThan(0.5));
            Assert.That(part.ReactorUpkeepMW[0], Is.EqualTo(upkeep.PowerMW(part.ReactorPowerRatio[0])).Within(1e-9));
        }

        [Test]
        public void MinimumThrottle_FeedsThePlasmaWithoutRaisingTheRatio()
        {
            // minimum 30 %: the converter draws 300 MW and makes 150, enough for 100 + U(0.3) = 116.4
            var spec = ChargedPlant(1000, 0.5, Tokamak(100));
            spec.Reactors[0].MinimumThrottle = 0.3;
            var state = SteadyStateSolver.Solve(spec, 100);

            AssertSane(spec, state, 100);
            Assert.That(state.ReactorPowerRatio[0], Is.EqualTo(0.3).Within(1e-12));
            Assert.That(state.ReactorUpkeepMW[0], Is.EqualTo(100 * Math.Pow(0.3, 1.5)).Within(1e-9));
            Assert.That(SteadyStateSolver.ResourceRates(spec, state)["Deuterium"], Is.EqualTo(-300 * 1e-6).Within(1e-15));
        }

        [Test]
        public void TwoReactors_TheFissionPlantFeedsTheFusionPlasma()
        {
            // a tokamak whose own generator is too weak for its plasma, and a fission reactor beside it
            var spec = new VesselSpec();
            var tokamak = new ReactorSpec { ThermalMW = 1000, HotBathK = 3000, Upkeep = Tokamak(400) };
            tokamak.Fuels.Add(new ResourcePerMJ("Deuterium", 1e-6));
            var fission = new ReactorSpec { ThermalMW = 1000, HotBathK = 3000 };
            fission.Fuels.Add(new ResourcePerMJ("Uranium", 1e-6));
            spec.Reactors.Add(tokamak);
            spec.Reactors.Add(fission);
            spec.Generators.Add(new GeneratorSpec { Reactor = 0, Mode = GeneratorMode.Thermal, MaxEfficiency = 0.6, Share = 0.05 });
            spec.Generators.Add(new GeneratorSpec { Reactor = 1, Mode = GeneratorMode.Thermal, MaxEfficiency = 0.6 });
            spec.Radiators.Add(new RadiatorSpec { StefanArea = StefanBoltzmann * 5000 * 1e-6, MaxTemperatureK = 3500, EnvironmentMaxK = 3500 });

            var state = SteadyStateSolver.Solve(spec, 100);
            AssertSane(spec, state, 100);
            Assert.That(state.PlasmaUnsustained, Is.False);
            Assert.That(state.ElectricMW, Is.EqualTo(100).Within(1e-6));
            // energy balance: what the generators make from what they draw = delivered + upkeep
            var made = state.GeneratorEfficiency[0] * state.ReactorPowerRatio[0] * 1000 + state.GeneratorEfficiency[1] * state.ReactorPowerRatio[1] * 1000;
            Assert.That(made, Is.EqualTo(100 + state.ReactorUpkeepMW.Sum()).Within(1e-6));
            Assert.That(state.ReactorUpkeepMW[0], Is.GreaterThan(0));
        }

        [Test]
        public void RadiatorLimitedPlantWithUpkeep_DeliversLessAndBalances()
        {
            var spec = new VesselSpec();
            var reactor = new ReactorSpec { ThermalMW = 1000, HotBathK = 3000, Upkeep = new PlasmaUpkeep { FullMW = 100, Exponent = 1.5, MinimumShare = 0.1, WasteHeatShare = 0.5 } };
            spec.Reactors.Add(reactor);
            spec.Generators.Add(new GeneratorSpec { Reactor = 0, Mode = GeneratorMode.Thermal, MaxEfficiency = 0.6 });
            spec.Radiators.Add(new RadiatorSpec { StefanArea = StefanBoltzmann * 60 * 1e-6, MaxTemperatureK = 2500, EnvironmentMaxK = 2500 });

            var state = SteadyStateSolver.Solve(spec, 400);
            AssertSane(spec, state, 400);
            Assert.That(state.HeatLimited, Is.True);
            Assert.That(state.GeneratorEfficiency[0] * state.ReactorPowerRatio[0] * 1000, Is.EqualTo(state.ElectricMW + state.ReactorUpkeepMW[0]).Within(1e-6));

            reactor.Upkeep = null;
            var without = SteadyStateSolver.Solve(spec, 400);
            Assert.That(state.ElectricMW, Is.LessThan(without.ElectricMW));
        }

        [Test]
        public void InfiniteElectricityCheat_PlasmaHeatStays()
        {
            // KSPIE draws no upkeep with the cheat but still makes maintenancePowerWasteheatRatio × it as heat
            var spec = ChargedPlant(1000, 0.5, Tokamak(6000));
            spec.FreeElectricity = true;
            var state = SteadyStateSolver.Solve(spec, 100);

            AssertSane(spec, state, 100);
            var ratio = 0.22; // 1.1 × 200 / 1000
            Assert.That(state.WasteHeatMW, Is.EqualTo(200 * 0.5 + 0.1 * Tokamak(6000).PowerMW(ratio)).Within(1e-6));
        }

        [Test]
        public void RandomVesselsWithUpkeep_Invariants()
        {
            var random = new Random(20261113);
            for (var i = 0; i < 600; i++)
            {
                var spec = new VesselSpec();
                var reactors = random.Next(1, 4);
                for (var r = 0; r < reactors; r++)
                {
                    var thermal = Math.Pow(10, random.NextDouble() * 4);
                    var reactor = new ReactorSpec
                    {
                        ThermalMW = thermal,
                        ChargedMW = random.NextDouble() < 0.5 ? Math.Pow(10, random.NextDouble() * 4) : 0,
                        HotBathK = 1200 + random.NextDouble() * 3500,
                        MinimumThrottle = random.NextDouble() < 0.3 ? random.NextDouble() * 0.2 : 0,
                        ChargedProducesWasteHeat = random.NextDouble() < 0.2
                    };
                    if (random.NextDouble() < 0.6)
                        reactor.Upkeep = new PlasmaUpkeep
                        {
                            FullMW = thermal * random.NextDouble() * 0.5,
                            Exponent = random.NextDouble() < 0.5 ? 1 : 1.5,
                            MinimumShare = random.NextDouble() < 0.5 ? 0 : 0.1,
                            MinimumRatio = random.NextDouble() < 0.1 ? 1 : 0,
                            RatioCap = random.NextDouble() < 0.2 ? random.NextDouble() : 1,
                            WasteHeatShare = random.NextDouble() * 0.5
                        };
                    reactor.Fuels.Add(new ResourcePerMJ("Fuel", 1e-9));
                    spec.Reactors.Add(reactor);
                }
                var generators = random.Next(1, 4);
                for (var g = 0; g < generators; g++)
                {
                    var charged = random.NextDouble() < 0.3;
                    spec.Generators.Add(new GeneratorSpec
                    {
                        Reactor = random.Next(reactors),
                        Mode = charged ? GeneratorMode.Charged : GeneratorMode.Thermal,
                        MaxEfficiency = 0.3 + random.NextDouble() * 0.69,
                        Share = random.NextDouble() < 0.2 ? random.NextDouble() : 1,
                        UsesChargedPower = !charged && random.NextDouble() < 0.5,
                        HotBathK = !charged && random.NextDouble() < 0.3 ? 4000 + random.NextDouble() * 6000 : 0
                    });
                }
                var radiators = random.Next(1, 4);
                for (var k = 0; k < radiators; k++)
                {
                    var max = 1200 + random.NextDouble() * 3300;
                    spec.Radiators.Add(new RadiatorSpec
                    {
                        StefanArea = StefanBoltzmann * Math.Pow(10, random.NextDouble() * 4) * 1e-6,
                        MaxTemperatureK = max,
                        EnvironmentMaxK = max,
                        Mass = 0.5 + random.NextDouble() * 5
                    });
                }

                var request = Math.Pow(10, random.NextDouble() * 4) - 1;
                var state = SteadyStateSolver.Solve(spec, request);
                AssertSane(spec, state, request, "case " + i);
                // (a reactor that no generator can draw from — a charged mode one on a reactor without charged power — idles:
                // nothing asks for its power, no plasma is kept)
                for (var r = 0; r < reactors; r++)
                    if (!state.Overheated && !state.PlasmaUnsustained && spec.Reactors[r].Upkeep != null
                        && spec.Generators.Any(g => g.Reactor == r && g.Share > 0 && (g.Mode == GeneratorMode.Thermal || spec.Reactors[r].ChargedMW > 0)))
                        Assert.That(state.ReactorUpkeepMW[r], Is.EqualTo(spec.Reactors[r].Upkeep.PowerMW(state.ReactorPowerRatio[r])).Within(1e-9 * Math.Max(1, state.ReactorUpkeepMW[r])), "case " + i);

                // a smaller request that the plant can deliver is delivered in full
                if (!state.HeatLimited && !state.Overheated && !state.PlasmaUnsustained && state.ElectricMW > 0)
                {
                    var half = SteadyStateSolver.Solve(spec, state.ElectricMW / 2);
                    Assert.That(half.ElectricMW, Is.EqualTo(state.ElectricMW / 2).Within(1e-6 * state.ElectricMW), "case " + i);
                }
            }
        }
    }
}
