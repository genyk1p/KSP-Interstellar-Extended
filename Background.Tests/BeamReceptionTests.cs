using System.Collections.Generic;
using FNPlugin.Background.Core;
using NUnit.Framework;

namespace Background.Tests
{
    /// <summary>Beamed power received from one transmitter (BeamedPowerReceiver.CalculateInputPower), step A3.</summary>
    public class BeamReceptionTests
    {
        private static readonly List<BeamBand> Bands = new List<BeamBand>
        {
            new BeamBand { MinimumWavelength = 1e-9, MaximumWavelength = 1e-7, ElectricEfficiency = 0.5, ThermalEfficiency = 0.9 },
            new BeamBand { MinimumWavelength = 1e-3, MaximumWavelength = 1e-1, ElectricEfficiency = 0.8, ThermalEfficiency = 0.95 }
        };

        private const double NoLimit = 1e9;

        private static List<IncomingBeam> Beam(double wavelength, double mw, double route = 1, double relayMW = double.PositiveInfinity) =>
            new List<IncomingBeam> { new IncomingBeam { Wavelength = wavelength, PowerMW = mw, RouteEfficiency = route, RelayCapacityMW = relayMW } };

        /// <summary>What a receiver of these bands takes of one beam nobody else takes from.</summary>
        private static BeamIntake Take(List<IncomingBeam> beams, double transmitMW = 5000, double usedByOthersMW = 0, double capacityMW = NoLimit, bool thermal = false) =>
            BeamReception.FromTransmitter(beams, transmitMW, usedByOthersMW, Bands, thermal, capacityMW);

        [Test]
        public void ElectricReceptionAfterRouteAndBand()
        {
            // 2239 MW beam at 13 nm, route 10 %: 223.9 MW at the input, 50 % of it received, the rest is heat
            var intake = Take(Beam(1.3e-8, 2239, 0.1));
            Assert.That(intake.ReceivedMW, Is.EqualTo(111.95).Within(1e-9));
            Assert.That(intake.InputMW, Is.EqualTo(223.9).Within(1e-9));
            Assert.That(intake.ConversionHeatMW, Is.EqualTo(111.95).Within(1e-9));
            Assert.That(intake.Wavelengths, Is.EqualTo(new[] { 1.3e-8 }));
        }

        [Test]
        public void ThermalModeUsesThermalEfficiencyAndLittleHeat()
        {
            var intake = Take(Beam(1.3e-8, 1000), thermal: true);
            Assert.That(intake.ReceivedMW, Is.EqualTo(900).Within(1e-9));
            Assert.That(intake.ConversionHeatMW, Is.EqualTo(0.05 * 900 * 0.1).Within(1e-9));
        }

        [Test]
        public void LimitedByWhatIsLeftTheRelaysAndTheReceiver()
        {
            Assert.That(Take(Beam(1.3e-8, 1000), 1000, 700).ReceivedMW, Is.EqualTo(150).Within(1e-9), "other receivers took 700");
            Assert.That(Take(Beam(1.3e-8, 1000), 1000, 1200).ReceivedMW, Is.EqualTo(0), "they took all of it");
            Assert.That(Take(Beam(1.3e-8, 1000, relayMW: 200)).ReceivedMW, Is.EqualTo(100).Within(1e-9), "a relay carries 200 MW");
            Assert.That(Take(Beam(1.3e-8, 1000, relayMW: 200), 1000, 150).InputMW, Is.EqualTo(50).Within(1e-9), "of the relay's 200 the others took 150");
        }

        [Test]
        public void CappedReceiverTakesOnlyWhatItCanUse()
        {
            var capped = Take(Beam(1.3e-8, 1000), capacityMW: 70);
            Assert.That(capped.ReceivedMW, Is.EqualTo(70).Within(1e-9));
            Assert.That(capped.InputMW, Is.EqualTo(140).Within(1e-9), "70 MW at 50 %: 140 MW of the beam, not 1000");
            Assert.That(capped.ConversionHeatMW, Is.EqualTo(70).Within(1e-9));
        }

        [Test]
        public void SeveralReceiversNeverTakeMoreThanTheBeam([Values(1, 2, 4, 8)] int receivers)
        {
            // 100 MW, panels of 36 %: whatever their number, 36 MW of electricity and 64 of heat
            var bands = new List<BeamBand> { new BeamBand { MinimumWavelength = 1e-9, MaximumWavelength = 1e-7, ElectricEfficiency = 0.36 } };
            var taken = new double[receivers];
            double received = 0, heat = 0;
            for (var pass = 0; pass < 50; pass++)
            {
                received = heat = 0;
                for (var i = 0; i < receivers; i++)
                {
                    var others = 0.0;
                    for (var k = 0; k < receivers; k++) if (k != i) others += taken[k];
                    var intake = BeamReception.FromTransmitter(Beam(1.3e-8, 100, 0.6), 100, others, bands, false, NoLimit);
                    taken[i] = intake.InputMW;
                    received += intake.ReceivedMW;
                    heat += intake.ConversionHeatMW;
                }
            }
            var all = receivers == 1 ? 60 : 100;
            Assert.That(received, Is.EqualTo(0.36 * all).Within(1e-9));
            Assert.That(received + heat, Is.EqualTo(all).Within(1e-9));
        }

        [TestCase(80.0, 1000.0)]          // a percentage passed unconverted: never more than the beam brings
        [TestCase(-0.5, 0.0)]
        [TestCase(double.NaN, 0.0)]
        public void BandEfficiencyOutsideZeroToOneIsClamped(double efficiency, double received)
        {
            var band = new List<BeamBand> { new BeamBand { MinimumWavelength = 1e-9, MaximumWavelength = 1e-7, ElectricEfficiency = efficiency } };
            var intake = BeamReception.FromTransmitter(Beam(1.3e-8, 1000), 1000, 0, band, false, NoLimit);
            Assert.That(intake.ReceivedMW, Is.EqualTo(received).Within(1e-9));
            Assert.That(double.IsNaN(intake.ConversionHeatMW) || double.IsNaN(intake.InputMW), Is.False);
        }

        [Test]
        public void NoBandForTheWavelengthReceivesNothing()
        {
            var intake = Take(Beam(5e-5, 1000));
            Assert.That(intake.ReceivedMW, Is.EqualTo(0));
            Assert.That(intake.InputMW, Is.EqualTo(0));
            Assert.That(intake.Wavelengths, Is.Null);
        }

        [Test]
        public void SeveralWavelengthsShareTheTransmittersPower()
        {
            var beams = new List<IncomingBeam>
            {
                new IncomingBeam { Wavelength = 1.3e-8, PowerMW = 600 },
                new IncomingBeam { Wavelength = 1e-2, PowerMW = 600 }
            };
            // only 1000 MW left of the transmitter: 600 at 50 %, then 400 at 80 %
            var intake = Take(beams, 1000);
            Assert.That(intake.ReceivedMW, Is.EqualTo(300 + 320).Within(1e-9));
            Assert.That(intake.InputMW, Is.EqualTo(1000).Within(1e-9));
            // and the receiver's limit is one for both
            Assert.That(Take(beams, 1000, capacityMW: 400).ReceivedMW, Is.EqualTo(400).Within(1e-9));
        }

        [Test]
        public void EveryWavelengthHasItsOwnRoute()
        {
            // a dish whose spot is lost at this distance and a laser that is on at 0 %: the laser's route gives the dish nothing
            var beams = new List<IncomingBeam>
            {
                new IncomingBeam { Wavelength = 1.3e-8, PowerMW = 0, RouteEfficiency = 1 },
                new IncomingBeam { Wavelength = 1e-2, PowerMW = 1000, RouteEfficiency = 0.038 }
            };
            Assert.That(Take(beams, 1000).InputMW, Is.EqualTo(38).Within(1e-9));
        }

        [Test]
        public void BadInputsGiveNothing()
        {
            Assert.That(Take(null).ReceivedMW, Is.EqualTo(0));
            Assert.That(BeamReception.FromTransmitter(Beam(1.3e-8, 1000), 1000, 0, new List<BeamBand>(), false, NoLimit).ReceivedMW, Is.EqualTo(0));
            Assert.That(Take(Beam(1.3e-8, double.NaN)).ReceivedMW, Is.EqualTo(0));
            Assert.That(Take(Beam(1.3e-8, 1000, double.NaN)).ReceivedMW, Is.EqualTo(0));
            Assert.That(Take(Beam(1.3e-8, 1000, relayMW: double.NaN)).ReceivedMW, Is.EqualTo(0));
            Assert.That(Take(Beam(1.3e-8, 1000), -5).ReceivedMW, Is.EqualTo(0));
            Assert.That(Take(Beam(1.3e-8, 1000), capacityMW: double.NaN).ReceivedMW, Is.EqualTo(0));
        }

        [Test]
        public void ExtraHeatEntersTheHeatBalance()
        {
            var spec = new VesselSpec();
            spec.Reactors.Add(new ReactorSpec { ThermalMW = 100, HotBathK = 3000 });
            spec.Generators.Add(new GeneratorSpec { Reactor = 0, Mode = GeneratorMode.Thermal, MaxEfficiency = 0.5 });
            spec.Radiators.Add(new RadiatorSpec { StefanArea = 5.670374419e-8 * 2000 * 1e-6, MaxTemperatureK = 1500, EnvironmentMaxK = 1500, Mass = 5 });
            var plain = SteadyStateSolver.Solve(spec, 20, 20, 0, 0);
            var heated = SteadyStateSolver.Solve(spec, 20, 20, 0, 30);
            Assert.That(heated.WasteHeatMW - plain.WasteHeatMW, Is.GreaterThan(30 * 0.99));
            Assert.That(heated.WasteHeatFill, Is.GreaterThan(plain.WasteHeatFill));
            Assert.That(SteadyStateSolver.Solve(spec, 20, 20, 0, double.NaN).WasteHeatMW, Is.EqualTo(plain.WasteHeatMW).Within(1e-12));
        }
    }
}
