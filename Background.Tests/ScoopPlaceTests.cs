using System;
using FNPlugin.Refinery.Core;
using NUnit.Framework;

namespace Background.Tests
{
    /// <summary>What a process that takes gas from outside may do where its vessel is (todo/scoop-tz.md К1, rules СГ1, СГ2).</summary>
    public class ScoopPlaceTests
    {
        const double Kerbin = 80000;

        [TestCase(true, true, 0, AirPlace.Surface)]
        [TestCase(true, false, 0, AirPlace.Surface)]
        [TestCase(false, true, 10000, AirPlace.Air)]
        [TestCase(false, true, 80000, AirPlace.Above)]
        [TestCase(false, true, 110000, AirPlace.Above)]
        [TestCase(false, false, 20000, AirPlace.NoAir)]
        public void Place(bool landed, bool air, double altitude, AirPlace expected) =>
            Assert.That(AirCollecting.PlaceOf(landed, air, altitude, air ? Kerbin : 0), Is.EqualTo(expected));

        // place, dish, dish without an engine -> runs loaded, works while away (its orbit clear of the air)
        [TestCase(AirPlace.Surface, false, false, true, true)]
        [TestCase(AirPlace.Surface, true, false, true, true)]
        [TestCase(AirPlace.Air, false, true, true, false)]
        [TestCase(AirPlace.Air, true, true, true, false)]
        [TestCase(AirPlace.Above, false, true, false, false)]
        [TestCase(AirPlace.Above, true, true, true, true)]
        [TestCase(AirPlace.Above, true, false, false, false)]
        [TestCase(AirPlace.NoAir, true, true, false, false)]
        public void MayCollect(AirPlace place, bool dish, bool freely, bool loaded, bool away)
        {
            Assert.That(AirCollecting.Runs(place, dish, freely), Is.EqualTo(loaded));
            Assert.That(AirCollecting.RunsAway(place, dish, freely, true), Is.EqualTo(away));
        }

        [Test]
        public void AnOrbitThatDipsIntoTheAirIsNotCollectedOnWhileAway() =>
            Assert.That(AirCollecting.RunsAway(AirPlace.Above, true, true, false), Is.False);

        [Test]
        public void KilogramsAreNotTonnes()
        {
            // Kerbin, 10 km, 250 m/s, 1 m²: 11.8 kg/s ([Е2] of the round)
            Assert.That(AirCollecting.OwnFlow(AirPlace.Air, false, true, 0.0472, 250, 1, 1), Is.EqualTo(0.0118).Within(1e-9));
            Assert.That(AirCollecting.OwnFlow(AirPlace.Air, true, true, 0.0472, 250, 7854, 1), Is.Zero, "a dish in the air");
            Assert.That(AirCollecting.OwnFlow(AirPlace.Above, false, true, 1e-8, 3800, 1, 1), Is.Zero, "an opening of 1 m² above the air");
            // the dish at 107 km: 57 t a day of 12 h
            Assert.That(AirCollecting.OwnFlow(AirPlace.Above, true, true, 4.665e-8, 3592, 7854, 1) * 43200, Is.EqualTo(56.8).Within(0.1));
        }

        static OrbitAir Of(double inclination = 0, double ecc = 0, double argPe = 0) => new OrbitAir
        {
            GravParameter = 2.5164e13, SemiMajorAxis = 1.707e6, Eccentricity = ecc, Inclination = inclination * Math.PI / 180,
            ArgumentOfPeriapsis = argPe, BodySpin = 2 * Math.PI / 43200, BodyRadius = 1.6e6
        };

        [Test]
        public void TheAirTurnsWithTheBody()
        {
            var v = Math.Sqrt(2.5164e13 / 1.707e6);
            var air = 2 * Math.PI / 43200 * 1.707e6;
            Assert.That(Of().Speed(1.3), Is.EqualTo(v - air).Within(1e-6));
            Assert.That(Of(180).Speed(1.3), Is.EqualTo(v + air).Within(1e-6));
            // a polar orbit: at the equator the air crosses the way, at the pole it stands
            Assert.That(Of(90).Speed(0), Is.EqualTo(Math.Sqrt(v * v + air * air)).Within(1e-6));
            Assert.That(Of(90).Speed(Math.PI / 2), Is.EqualTo(v).Within(1e-6));
        }

        [Test]
        public void SpeedAlongAnEllipse()
        {
            var orbit = Of(0, 0.01);
            var rp = 1.707e6 * 0.99;
            Assert.That(orbit.Altitude(0), Is.EqualTo(rp - 1.6e6).Within(1e-6));
            var vp = Math.Sqrt(2.5164e13 * (2 / rp - 1 / 1.707e6));   // vis-viva
            Assert.That(orbit.Speed(0), Is.EqualTo(vp - 2 * Math.PI / 43200 * rp).Within(1e-6));
            var slow = orbit; slow.BodySpin = 0;
            var nu = 1.1;
            Assert.That(slow.Speed(nu), Is.EqualTo(Math.Sqrt(2.5164e13 * (2 / slow.Radius(nu) - 1 / 1.707e6))).Within(1e-6));
        }
    }
}
