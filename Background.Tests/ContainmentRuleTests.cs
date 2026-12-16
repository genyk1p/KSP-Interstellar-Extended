using System.Collections.Generic;
using FNPlugin.Background.Core;
using NUnit.Framework;

namespace Background.Tests
{
    /// <summary>
    /// Antimatter containment of unloaded vessels (todo/kspie-antimatter-background-tz.md): the reserve, the first step without
    /// power spending nothing, and the tanks' power served before the factories.
    /// </summary>
    public class ContainmentRuleTests
    {
        private static ContainmentRule.State State(double charge, double pending = 0, bool charging = false, bool warned = false, bool forgive = false) =>
            new ContainmentRule.State { Charge = charge, PendingSeconds = pending, PendingCharging = charging, Warned = warned, Forgive = forgive };

        // ---------------------------------------------------------------- the reserve with power

        [Test]
        public void PoweredChargingRefillsBySecondsUpToMaximum()
        {
            var o = ContainmentRule.Advance(State(3000, pending: 400, charging: true), 3600, 10, true, 50);
            Assert.AreEqual(3400, o.Next.Charge, 1e-9);
            o = ContainmentRule.Advance(State(3500, pending: 400, charging: true), 3600, 10, true, 50);
            Assert.AreEqual(3600, o.Next.Charge, 1e-9);
            Assert.IsFalse(o.Warn);
            Assert.IsFalse(o.Explode);
        }

        [Test]
        public void PoweredFullHolds()
        {
            var o = ContainmentRule.Advance(State(3600, pending: 1000, charging: false), 3600, 10, true, 50);
            Assert.AreEqual(3600, o.Next.Charge, 1e-9);
        }

        [Test]
        public void RequestIsTwiceBelowMaximumAndOnceAtIt()
        {
            Assert.AreEqual(20, ContainmentRule.Advance(State(100), 3600, 10, true, 5).RequestKW, 1e-9);
            var full = ContainmentRule.Advance(State(3600), 3600, 10, true, 5);
            Assert.AreEqual(10, full.RequestKW, 1e-9);
            Assert.AreEqual(5, full.Next.PendingSeconds, 1e-9);
            Assert.IsFalse(full.Next.PendingCharging);
        }

        [Test]
        public void NoAntimatterAsksNothingAndHasNothingPending()
        {
            var o = ContainmentRule.Advance(State(3600, pending: 10, charging: false), 3600, 0, true, 5);
            Assert.AreEqual(0, o.RequestKW);
            Assert.AreEqual(0, o.Next.PendingSeconds);
        }

        // ---------------------------------------------------------------- without power: warn first, then spend

        [Test]
        public void FirstIntervalWithoutPowerWarnsAndSpendsNothing()
        {
            var o = ContainmentRule.Advance(State(3600, pending: 50, charging: false), 3600, 10, false, 50);
            Assert.IsTrue(o.Warn);
            Assert.IsTrue(o.Next.Warned);
            Assert.AreEqual(3600, o.Next.Charge, 1e-9);
            Assert.IsFalse(o.Explode);
        }

        [Test]
        public void HugeFirstStepWithoutPowerStillOnlyWarns()
        {
            // ×100 000 from the start: the step is far longer than the reserve, the player is told before it is spent
            var o = ContainmentRule.Advance(State(3600, pending: 200000, charging: false), 3600, 10, false, 200000);
            Assert.IsTrue(o.Warn);
            Assert.IsFalse(o.Explode);
            Assert.AreEqual(3600, o.Next.Charge, 1e-9);
        }

        [Test]
        public void TheIntervalAskedWithTheWarningIsForgivenToo()
        {
            // the warning call asks for a step that has already passed at ×100 000: it is not spent either
            var o = ContainmentRule.Advance(State(120, pending: 2000, charging: false), 120, 10, false, 2000);
            Assert.IsTrue(o.Warn);
            Assert.IsTrue(o.Next.Forgive);
            o = ContainmentRule.Advance(o.Next, 120, 10, false, 0.02);
            Assert.IsFalse(o.Explode, "a 120 s trap survives the warning at high warp");
            Assert.AreEqual(120, o.Next.Charge, 1e-9);
            Assert.IsFalse(o.Next.Forgive);
            o = ContainmentRule.Advance(o.Next, 120, 10, false, 0.02);   // from now on it is spent, at ×1
            Assert.AreEqual(120 - 0.02, o.Next.Charge, 1e-9);
        }

        [Test]
        public void ARefillingIntervalThatEmptiedTheBatteryHoldsAndAsksOnce()
        {
            // between once and twice the power: it holds, the next step asks once, and only a once-interval without power warns
            var o = ContainmentRule.Advance(State(3000, pending: 100, charging: true), 3600, 10, false, 100);
            Assert.IsFalse(o.Warn);
            Assert.AreEqual(3000, o.Next.Charge, 1e-9);
            Assert.AreEqual(10, o.RequestKW, 1e-9);
            Assert.IsFalse(o.Next.PendingCharging);
            o = ContainmentRule.Advance(o.Next, 3600, 10, true, 100);   // once was enough: holds, asks twice again
            Assert.AreEqual(3000, o.Next.Charge, 1e-9);
            Assert.AreEqual(20, o.RequestKW, 1e-9);
        }

        [Test]
        public void AfterTheWarningTheReserveRunsDownAndExplodesAtZero()
        {
            var o = ContainmentRule.Advance(State(3600, pending: 1000, warned: true), 3600, 10, false, 1000);
            Assert.AreEqual(2600, o.Next.Charge, 1e-9);
            Assert.IsFalse(o.Explode);
            o = ContainmentRule.Advance(o.Next, 3600, 10, false, 3000);   // pending 1000 again
            Assert.AreEqual(1600, o.Next.Charge, 1e-9);
            o = ContainmentRule.Advance(o.Next, 3600, 10, false, 100);    // pending 3000
            Assert.IsTrue(o.Explode);
            Assert.AreEqual(0, o.Next.Charge);
            Assert.AreEqual(0, o.RequestKW, "an exploded tank asks nothing");
        }

        [Test]
        public void PowerComingBackArmsTheWarningAgain()
        {
            var o = ContainmentRule.Advance(State(3000, pending: 100, warned: true), 3600, 10, true, 100);
            Assert.IsFalse(o.Next.Warned);
            o = ContainmentRule.Advance(o.Next, 3600, 10, false, 100);   // it asked twice (refilling): holds
            Assert.IsFalse(o.Warn);
            o = ContainmentRule.Advance(o.Next, 3600, 10, false, 100);   // asked once: power lost again
            Assert.IsTrue(o.Warn, "power lost again: warned again before spending");
            Assert.AreEqual(3000, o.Next.Charge, 1e-9);
        }

        [Test]
        public void NothingPendingChangesNothing()
        {
            var o = ContainmentRule.Advance(State(1234), 3600, 10, false, 10);
            Assert.IsFalse(o.Warn);
            Assert.AreEqual(1234, o.Next.Charge, 1e-9);
        }

        // ---------------------------------------------------------------- the tank's power

        [Test]
        public void DemandIsTheLoadedTanksPower()
        {
            Assert.AreEqual(10, ContainmentRule.DemandKW(10, 1, false, 0, 300), 1e-9);
            Assert.AreEqual(2.5, ContainmentRule.DemandKW(10, 0.5, false, 0, 300), 1e-9, "fill²");
            // gee-force tank: chargeNeeded × (fill × g / 10 × 0.8 + T / 1000 × 0.2)
            Assert.AreEqual(1000 * (0.5 * 0.1 * 0.8 + 0.3 * 0.2), ContainmentRule.DemandKW(1000, 0.5, true, 1, 300), 1e-9);
            Assert.AreEqual(0, ContainmentRule.DemandKW(10, 0, false, 0, 300));
        }

        // ---------------------------------------------------------------- the battery

        [Test]
        public void EmptyBatteryIsBelowAMillionthOfCapacity()
        {
            Assert.IsTrue(ContainmentRule.BatteryEmpty(0, 1000));
            Assert.IsTrue(ContainmentRule.BatteryEmpty(0.0009, 1000));
            Assert.IsFalse(ContainmentRule.BatteryEmpty(0.01, 1000));
        }

        [Test]
        public void SecondsLeftAtTheDrainSeen()
        {
            Assert.AreEqual(90, ContainmentRule.SecondsLeft(1000, 900, 10), 1e-9);
            Assert.IsTrue(double.IsPositiveInfinity(ContainmentRule.SecondsLeft(900, 1000, 10)));
            Assert.IsTrue(double.IsPositiveInfinity(ContainmentRule.SecondsLeft(double.NaN, 1000, 10)), "no step before");
        }

        // ---------------------------------------------------------------- the queue: containment before the factories

        [Test]
        public void ContainmentIsServedWithTheBatteryChargeBeforeTheConsumers()
        {
            // 15 kW from the generators, the tank asks 10 kW (added to the battery charge), a factory 20 kW
            var factory = new ConsumerDemand { DemandMW = 0.02, Priority = 0 };
            var allocation = PowerAllocation.Allocate(0.015, 0.010, new List<ConsumerDemand> { factory });
            Assert.AreEqual(0.010, allocation.ElectricChargeMW, 1e-12);
            Assert.AreEqual(0.005, allocation.ConsumerMW[0], 1e-12);
        }

        [Test]
        public void GeneratorsShortOfTheTanksAreLimited()
        {
            // asked 48 EC/s for the vessel (refill to 98 %) and 10 for the tanks; made 50: above the first, short of both
            var withTanks = new ElectricDemand();
            Assert.AreEqual(48, withTanks.Request(500, 1000, 10), 1e-9);
            withTanks.Produced(500, 50, 10, 10, 10);
            // the next step finds the battery empty: a plant that gave all it could keeps the lower bound
            // (50 − 10 drawn + 500 / 10 = 90 EC/s), it does not overshoot ×4
            withTanks.Request(0, 1000, 10);
            Assert.AreEqual(90, withTanks.ConsumptionPerSecond, 1e-9);

            var tanksNotCounted = new ElectricDemand();
            tanksNotCounted.Request(500, 1000, 10);
            tanksNotCounted.Produced(500, 50, 10, 10);
            tanksNotCounted.Request(0, 1000, 10);
            Assert.AreEqual(360, tanksNotCounted.ConsumptionPerSecond, 1e-9, "without the tanks' request the plant looks not limited");
        }
    }
}
