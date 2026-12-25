using System;
using FNPlugin.Background.Core;
using NUnit.Framework;

namespace Background.Tests
{
    /// <summary>The way of a beam through relays (InterstellarBeamedPowerHelper.GetConnectedTransmitters).</summary>
    public class BeamPathsTests
    {
        [Test]
        public void TheBestChainIsFoundNotTheShortest()
        {
            // relay 0 sees the receiver badly, 1 well; 2 is behind both
            var legs = new double[3, 3];
            legs[0, 1] = legs[1, 0] = 0.9;
            legs[2, 0] = 1;
            legs[2, 1] = 0.5;
            BeamPaths.Solve(new[] { 0.1, 0.8, 0 }, (from, to) => legs[from, to], out var efficiency, out var next);
            Assert.That(efficiency[1], Is.EqualTo(0.8).Within(1e-12));
            Assert.That(efficiency[0], Is.EqualTo(0.72).Within(1e-12), "through relay 1");
            Assert.That(efficiency[2], Is.EqualTo(0.72).Within(1e-12), "through 0 and 1, better than 0.4 straight through 1");
            Assert.That(BeamPaths.Chain(2, next), Is.EqualTo(new[] { 1, 0, 2 }), "the one the receiver sees first");
            Assert.That(BeamPaths.Chain(1, next), Is.EqualTo(new[] { 1 }));
            Assert.That(BeamPaths.Chain(BeamPaths.Receiver, next), Is.Empty);
        }

        [Test]
        public void UnreachedRelaysGiveNothingAndLoopsEnd()
        {
            BeamPaths.Solve(new[] { 0.0, 0.5, 0.0 }, (from, to) => from == 2 || to == 2 ? 0 : 1, out var efficiency, out var next);
            Assert.That(efficiency, Is.EqualTo(new[] { 0.5, 0.5, 0.0 }));
            Assert.That(BeamPaths.Chain(0, next), Is.EqualTo(new[] { 1, 0 }));
            BeamPaths.Solve(new double[0], (from, to) => 1, out efficiency, out next);
            Assert.That(efficiency, Is.Empty);
        }

        [Test]
        public void BadLegsAreNoLegs()
        {
            BeamPaths.Solve(new[] { double.NaN, 0.5, 7.0 }, (from, to) => double.NaN, out var efficiency, out _);
            Assert.That(efficiency, Is.EqualTo(new[] { 0, 0.5, 1.0 }));
        }
    }
}
