using System;
using FNPlugin.Propulsion.Core;
using NUnit.Framework;

namespace Background.Tests
{
    /// <summary>The end of a burn on rails at its maneuver node (the main project's todo/ion-warp-root-heading-tz.md, 2026-12-13).</summary>
    public class RailsBurnRulesTests
    {
        [TestCase(0.1, 0.99)]
        [TestCase(1, 0.9)]
        [TestCase(2, 0.8)]
        public void UpToX100TheToleranceIsTheSameForBoth(double step, double expected)
        {
            Assert.That(RailsBurnRules.Tolerance(step, true), Is.EqualTo(expected).Within(1e-9));
            Assert.That(RailsBurnRules.Tolerance(step, false), Is.EqualTo(expected).Within(1e-9));
        }

        [TestCase(20)]
        [TestCase(2000)]
        public void FromX1000OnlyAVesselHeldBeforeMayTurnAnywhere(double step)
        {
            Assert.That(RailsBurnRules.Tolerance(step, true), Is.LessThanOrEqualTo(-1));
            Assert.That(RailsBurnRules.Tolerance(step, false), Is.EqualTo(RailsBurnRules.WidestStart));
        }

        [TestCase(29, 300, 1)]
        [TestCase(29, 29, 1)]
        [TestCase(29, 14.5, 0.5)]
        [TestCase(29, 0, 0)]
        [TestCase(0, 10, 1)]
        public void AStepDoesNotPassTheNode(double step, double left, double share)
        {
            Assert.That(RailsBurnRules.StepShare(step, left), Is.EqualTo(share).Within(1e-9));
        }

        [Test]
        public void NaNLeftIsAWholeStepAndADoneBurn()
        {
            Assert.That(RailsBurnRules.StepShare(29, double.NaN), Is.EqualTo(1));
            Assert.That(RailsBurnRules.Done(10, double.NaN), Is.True);
        }

        [TestCase(15, 0.05, true)]
        [TestCase(15, 5, false)]
        [TestCase(15, 13, true)]
        [TestCase(15, 20, true)]
        public void DoneWhenNothingIsLeftOrPushingNoLongerHelps(double before, double after, bool done)
        {
            Assert.That(RailsBurnRules.Done(before, after), Is.EqualTo(done));
        }

        [TestCase(1500, 0.05, true)]
        [TestCase(1500, 29, true)]
        [TestCase(1500, 399.8, false)]
        [TestCase(10, 0.9, true)]
        [TestCase(10, 3, false)]
        [TestCase(10, double.NaN, true)]
        public void OnlyASmallRestIsCalledDone(double first, double left, bool reached)
        {
            Assert.That(RailsBurnRules.Reached(first, left), Is.EqualTo(reached));
        }

        /// <summary>The same loop as on rails at ×1000: whole steps, then one shortened — no push back.</summary>
        [Test]
        public void ABurnAtX1000EndsAtTheNodeWithoutExtraDeltaV()
        {
            double left = 1500, spent = 0;
            var progress = new RailsBurnProgress(left);
            for (var i = 0; i < 1000; i++)
            {
                var before = left;
                var share = RailsBurnRules.StepShare(29.3, left);
                spent += 29.3 * share;
                left = Math.Abs(left - 29.3 * share);
                if (share < 1)
                {
                    Assert.That(RailsBurnRules.Done(before, left), Is.True);
                    break;
                }
                progress.Pushed(29.3, left);
                Assert.That(progress.NoCloser, Is.False);
            }
            Assert.That(left, Is.EqualTo(0).Within(1e-9));
            Assert.That(spent, Is.EqualTo(1500).Within(1e-6));
        }

        [Test]
        public void ABurnThatBringsTheNodeNoCloserStopsAtHalfTheManeuver()
        {
            var progress = new RailsBurnProgress(1000);
            progress.Pushed(30, 980);
            for (var i = 0; i < 16; i++)
            {
                progress.Pushed(30, 985);
                Assert.That(progress.NoCloser, Is.False, "after " + (i + 1));
            }
            progress.Pushed(30, 981);
            Assert.That(progress.NoCloser, Is.True);
        }

        [Test]
        public void ComingCloserAgainStartsTheCountAnew()
        {
            var progress = new RailsBurnProgress(1000);
            for (var i = 0; i < 100; i++)
            {
                progress.Pushed(30, 1000 + i);
                if (i % 10 == 9)
                    progress.Pushed(30, 990 - i);
            }
            Assert.That(progress.NoCloser, Is.False);
        }
    }
}
