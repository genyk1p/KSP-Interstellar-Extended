using System;
using System.Collections.Generic;
using System.Linq;
using FNPlugin.Refinery.Core;
using NUnit.Framework;

namespace Background.Tests
{
    /// <summary>The keeping of a low orbit with an engine while a dish collects gas (todo/scoop-tz.md К3, rules СГ1–СГ7).</summary>
    public class ScoopRulesTests
    {
        // the numbers of the model (balance.toml [scoop], [scoop_dish], [scoop_keep]); the game reads them from ScoopKeeping.cfg
        internal static readonly ScoopNumbers N = new ScoopNumbers
        {
            MinThrustShare = 0.05, MaxForceKN = 60, AreaM2 = 7854, OrbitForceRatio = 1.5, TestS = 10, TestTol = 0.02, FillS = 5, ForceDrift = 0.1,
            PowerShare = 0.99, PowerAvgS = 600, GraceFrames = 150, ResumeRoom = 0.01, WarnDays = 30, PowerReserve = 0.1, FullDays = 200, DayS = 43200
        };

        // Kerbin of JNSQ; the density above the air falls about e times a 5.95 km there, 4.665e-8 kg/m³ at 107 km
        static double Density(double altitude) => 4.665e-8 * Math.Exp(-(altitude - 107000) / 5700);
        static OrbitAir Round(double altitude) => new OrbitAir
        {
            GravParameter = 2.5164e13, SemiMajorAxis = 1.6e6 + altitude, BodySpin = 2 * Math.PI / 43200, BodyRadius = 1.6e6
        };

        [Test]
        public void NumbersMissing()
        {
            Assert.That(N.Bad(), Is.Null);
            Assert.That(new ScoopNumbers().Bad(), Is.Not.Null);
        }

        [Test]
        public void ForceAndGasOfARoundOrbit()
        {
            var pass = ScoopPass.Over(Round(107000), Density, 7854);
            Assert.That(pass.GasT * 43200, Is.EqualTo(56.8).Within(0.3), "t a day at 107 km");
            Assert.That(pass.PeriapsisKN, Is.EqualTo(4.71).Within(0.03));
            Assert.That(pass.ApoapsisKN, Is.EqualTo(pass.PeriapsisKN).Within(1e-9));
            Assert.That(pass.MeanKN, Is.EqualTo(pass.PeriapsisKN).Within(1e-9));
        }

        [Test]
        public void AnUnevenOrbitIsHarderAtTheLowEnd()
        {
            var orbit = Round(107000);
            orbit.Eccentricity = 1000 / orbit.SemiMajorAxis;   // 106 × 108 km
            var pass = ScoopPass.Over(orbit, Density, 7854);
            Assert.That(pass.PeriapsisKN / pass.ApoapsisKN, Is.EqualTo(Math.Exp(2000.0 / 5700)).Within(0.01));
            Assert.That(pass.MeanKN, Is.InRange(pass.ApoapsisKN, pass.PeriapsisKN));
        }

        [Test]
        public void WhereToGo()
        {
            var low = ScoopRules.AltitudeOf(60, Round(0), Density, 7854, 80000, 240000);
            var high = ScoopRules.AltitudeOf(4, Round(0), Density, 7854, 80000, 240000);
            Assert.That(ScoopPass.Over(Round(low), Density, 7854).PeriapsisKN, Is.EqualTo(60).Within(1e-3));
            Assert.That(ScoopPass.Over(Round(high), Density, 7854).PeriapsisKN, Is.EqualTo(4).Within(1e-3));
            Assert.That(ScoopRules.AltitudeOf(1e9, Round(0), Density, 7854, 80000, 240000), Is.NaN);
        }

        [Test]
        public void TheJetIsNotFree() =>
            // ATTILA on nitrogen: 931 s, its jet at 4 kN carries 18.3 MW, it asks for 14
            Assert.That(ScoopRules.JetMW(4, 931), Is.EqualTo(18.26).Within(0.01));

        static ScoopTank Tank(string name, double netADay, double amount, double capacity) =>
            new ScoopTank { Resource = name, NetT = netADay / 43200, AmountT = amount, CapacityT = capacity };

        [Test]
        public void WhichTanksCount()
        {
            Assert.That(ScoopRules.Counts(10 / 43200.0, 10, N), Is.True);
            Assert.That(ScoopRules.Counts(5 / 299.0 / 43200, 5, N), Is.False, "CO2 5 t at Kerbin: 299 days");
            Assert.That(ScoopRules.Counts(-1, 5, N), Is.False);
            Assert.That(ScoopRules.Counts(1, 0, N), Is.False);
        }

        [Test]
        public void WorksWhileATankThatCountsHasRoom()
        {
            var tanks = new[] { Tank("LqdNitrogen", 17, 5, 5), Tank("LqdOxygen", 12, 1, 7) };
            var step = ScoopRules.Before(ScoopState.Working, tanks, 100, false, N);
            Assert.That(step.State, Is.EqualTo(ScoopState.Working));
            Assert.That(step.Work, Is.EqualTo(1));
        }

        [Test]
        public void AFullTankOfTracesDoesNotKeepItAndAnEmptyOneNeither()
        {
            // nitrogen and oxygen full, methane 5 t empty: 59 700 days to fill — it waits
            var tanks = new[] { Tank("LqdNitrogen", 17, 5, 5), Tank("LqdOxygen", 12, 7, 7), Tank("LqdMethane", 5 / 59700.0, 0, 5) };
            Assert.That(ScoopRules.Before(ScoopState.Working, tanks, 100, false, N).State, Is.EqualTo(ScoopState.WaitFull));
        }

        [Test]
        public void GoesOnWithAHundredthFree()
        {
            Assert.That(ScoopRules.Before(ScoopState.WaitFull, new[] { Tank("LqdNitrogen", 17, 4.96, 5) }, 100, false, N).State, Is.EqualTo(ScoopState.WaitFull));
            Assert.That(ScoopRules.Before(ScoopState.WaitFull, new[] { Tank("LqdNitrogen", 17, 4.94, 5) }, 100, false, N).State, Is.EqualTo(ScoopState.Working));
        }

        [Test]
        public void ALongStepWorksOnlyUntilTheTanksAreFull()
        {
            // 17 t a day into 5 t of room: 5/17 of a day
            var step = ScoopRules.Before(ScoopState.Working, new[] { Tank("LqdNitrogen", 17, 0, 5) }, 43200, false, N);
            Assert.That(step.Work, Is.EqualTo(5 / 17.0).Within(1e-12));
        }

        [Test]
        public void TheMeasureOfABaseDoesNotLetItWait()
        {
            var step = ScoopRules.Before(ScoopState.WaitFull, new[] { Tank("LqdNitrogen", 17, 5, 5) }, 43200, true, N);
            Assert.That(step.State, Is.EqualTo(ScoopState.Working));
            Assert.That(step.Work, Is.EqualTo(1));
            Assert.That(ScoopRules.AmountAfter(Tank("LqdNitrogen", 17, 5, 5), 43200, 1), Is.EqualTo(5));
        }

        [Test]
        public void StopsWithoutATankOrPropellant()
        {
            Assert.That(ScoopRules.Before(ScoopState.Working, new[] { Tank("LqdNitrogen", -1, 5, 5) }, 100, false, N).Stop, Is.EqualTo(ScoopRules.StopNoTank));
            var noHydrogen = new[] { Tank("LqdOxygen", 12, 1, 7), Tank("LqdHydrogen", -3, 0, 5) };
            Assert.That(ScoopRules.Before(ScoopState.Working, noHydrogen, 100, false, N).Stop, Is.EqualTo(ScoopRules.StopNoPropellant));
            // it lasts for half of the step
            var half = new[] { Tank("LqdOxygen", 1, 0, 7), Tank("LqdHydrogen", -3, 1.5, 5) };
            Assert.That(ScoopRules.Before(ScoopState.Working, half, 43200, false, N).Work, Is.EqualTo(0.5).Within(1e-12));
        }

        [TestCase(ScoopState.Off)]
        [TestCase(ScoopState.WaitDocked)]
        public void DoesNothingWhenOffOrDocked(ScoopState state)
        {
            var step = ScoopRules.Before(state, new[] { Tank("LqdNitrogen", 17, 0, 5) }, 100, false, N);
            Assert.That(step.State, Is.EqualTo(state));
            Assert.That(step.Work, Is.Zero);
            Assert.That(step.Stop, Is.Null);
        }

        [Test]
        public void PowerIsJudgedOnAverage()
        {
            var average = new ScoopAverage();
            // the first short step got nothing: not judged yet
            Assert.That(average.Add(20, 0, N), Is.True);
            for (var i = 0; i < 28; i++) Assert.That(average.Add(20, 1, N), Is.True);
            Assert.That(average.Add(20, 1, N), Is.False, "580 of 600 s: 0.967");
            Assert.That(average.Seconds, Is.Zero, "and gathered anew");
            for (var i = 0; i < 30; i++) Assert.That(average.Add(20, 0.995, N), Is.True);
            Assert.That(average.Add(43200, 0.98, N), Is.False, "a step longer than the average is judged by itself");
        }

        [Test]
        public void RatesInTheSave()
        {
            var gas = new Dictionary<string, double> { { "LqdNitrogen", 1.25e-3 }, { "LqdHe3", 1e-12 }, { "LqdNeon", 0 } };
            var back = ScoopRules.Read(ScoopRules.Write(gas));
            Assert.That(back.Count, Is.EqualTo(2));
            Assert.That(back["LqdHe3"], Is.EqualTo(1e-12));
            Assert.That(ScoopRules.Read(null), Is.Empty);
            Assert.That(() => ScoopRules.Read("LqdNitrogen=x"), Throws.TypeOf<FormatException>());
            var net = ScoopRules.Net(gas, new Dictionary<string, double> { { "LqdNitrogen", 0.25e-3 }, { "LqdHydrogen", 1e-5 } });
            Assert.That(net["LqdNitrogen"], Is.EqualTo(1e-3).Within(1e-15));
            Assert.That(net["LqdHydrogen"], Is.EqualTo(-1e-5));
        }

        // thrust by throttle: an engine without a gear; one with ten gears and the plant's power as its limit (ElectricEngineControllerFX)
        static double Plain(double t) => 80 * t;
        static double Geared(double t)
        {
            var modified = Math.Min(t * 10, 1);
            var isp = t < 0.1 ? 10 : 10 - (t - 0.1) * 10;
            return 2.8 * modified * modified * 10 / isp / 1.0;
        }

        [TestCase(4.7, false)]
        [TestCase(40, false)]
        [TestCase(4.7, true)]
        [TestCase(12, true)]
        public void TheThrottleIsFoundInTwoSeconds(double want, bool geared)
        {
            var thrust = geared ? (Func<double, double>)Geared : Plain;
            var search = new ThrottleSearch(0.05);
            var steps = 0;
            while (Math.Abs(thrust(search.Throttle) / want - 1) > 0.002 && steps++ < 40) search.Next(thrust(search.Throttle), want);
            Assert.That(steps, Is.LessThan(25), "4 physics steps each: under 2 s");
            for (var i = 0; i < 50; i++)
            {
                search.Next(thrust(search.Throttle), want);
                Assert.That(thrust(search.Throttle), Is.EqualTo(want).Within(want * 0.01), "and held");
            }
        }

        [Test]
        public void TheThrottleFollowsAPlantThatSpinsUp()
        {
            var search = new ThrottleSearch(0.05);
            double Thrust(int i) => Plain(search.Throttle) * Math.Min(1, 0.2 + i * 0.01);
            for (var i = 0; i < 200; i++) search.Next(Thrust(i), 4.7);
            Assert.That(Thrust(200), Is.EqualTo(4.7).Within(0.05));
        }

        [Test]
        public void TooWeakAnEngineEndsAtTheFullThrottle()
        {
            var search = new ThrottleSearch(0.05);
            for (var i = 0; i < 40; i++) search.Next(Plain(search.Throttle), 100);
            Assert.That(search.AtFull, Is.True);
        }

        [Test]
        public void TheRecordedGasIsTheBodysAir()
        {
            var air = new Dictionary<string, double> { { "LqdHydrogen", 0.85 }, { "LqdHelium", 0.15 }, { "LqdHe3", 1.88e-5 } };
            var gas = air.ToDictionary(x => x.Key, x => x.Value * 9e-4);
            Assert.That(ScoopRules.SameAir(gas, air), Is.True, "the same split, another amount");
            gas["LqdHe3"] = 4.9e-5 * 9e-4;
            Assert.That(ScoopRules.SameAir(gas, air), Is.False, "a trace was put right in the tables");
            Assert.That(ScoopRules.SameAir(new Dictionary<string, double> { { "LqdNitrogen", 1 } }, air), Is.False, "another air");
            Assert.That(ScoopRules.SameAir(new Dictionary<string, double>(), air), Is.True, "nothing recorded");
        }
    }
}
