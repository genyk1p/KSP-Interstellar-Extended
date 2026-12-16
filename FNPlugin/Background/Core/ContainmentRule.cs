using System;

namespace FNPlugin.Background.Core
{
    /// <summary>
    /// Antimatter containment of an unloaded vessel (todo/kspie-antimatter-background-tz.md): the reserve of a tank in seconds,
    /// as on a loaded vessel — at the tank's power the reserve holds, at twice that it refills a second a second (a tank below
    /// its maximum asks twice), without power it runs down a second a second, and at 0 the tank explodes.
    /// Whether the tank had its power is known only after the step: Kerbalism cuts consumers short only when the battery runs
    /// empty, so a battery found not empty at the start of a step (or a plant that covered the tanks by itself) means the step
    /// before had all it asked. The reserve therefore moves for the step before (the pending seconds), one step late, and an
    /// interval that ran the battery empty is read conservatively:
    /// - one that asked twice (refilling) may have had between once and twice: it holds, and the next step asks once;
    /// - the first one that asked once spends nothing: the caller stops time warp and tells the player; the interval asked in
    ///   that same call has already passed at the old rate too (Kerbalism's step is time gone by), so it is forgiven as well;
    /// - from then on the tank asks once (no refill tried) and the reserve runs down; power coming back arms the warning again.
    /// </summary>
    public static class ContainmentRule
    {
        /// <summary>A battery holding less than this share of its capacity counts as run empty.</summary>
        public const double EmptyShare = 1e-6;

        public struct State
        {
            /// <summary>Reserve, s.</summary>
            public double Charge;
            /// <summary>Seconds of the step before whose power is not known yet (0 — none asked).</summary>
            public double PendingSeconds;
            /// <summary>The step before asked twice the power (the reserve was below its maximum).</summary>
            public bool PendingCharging;
            /// <summary>The player was told the tank lost power; cleared when the power comes back.</summary>
            public bool Warned;
            /// <summary>The pending interval was asked in the call that warned: it passed before time warp stopped, not spent.</summary>
            public bool Forgive;
            /// <summary>The coming step asks once even below the maximum (a refilling interval emptied the battery).</summary>
            public bool AskOnce;
        }

        public struct Outcome
        {
            public State Next;
            /// <summary>First interval without power: stop time warp and tell the player (the reserve is not touched).</summary>
            public bool Warn;
            /// <summary>The reserve ran out: the tank explodes.</summary>
            public bool Explode;
            /// <summary>Electric power to ask for the coming step, kW (= EC/s).</summary>
            public double RequestKW;
        }

        public static bool BatteryEmpty(double amount, double capacity) => amount <= Math.Max(1e-9, capacity * EmptyShare);

        /// <summary>
        /// What a tank needs to hold its reserve, kW — AntimatterStorageTank.MaintainContainment's power: chargeNeeded × fill²,
        /// or for a tank that feels gee force chargeNeeded × (fill × g / 10 × 0.8 + T / 1000 × 0.2).
        /// </summary>
        public static double DemandKW(double chargeNeeded, double fill, bool feelsGeeForce, double geeForce, double temperature)
        {
            if (!(chargeNeeded > 0) || !(fill > 0)) return 0;
            fill = Math.Min(1, fill);
            var modifier = feelsGeeForce
                ? fill * (Math.Max(0, geeForce) / 10) * 0.8 + Math.Max(0, temperature) / 1000 * 0.2
                : fill * fill;
            var demand = chargeNeeded * modifier;
            return double.IsNaN(demand) || double.IsInfinity(demand) ? 0 : Math.Max(0, demand);
        }

        /// <summary>
        /// One step: <paramref name="powered"/> — whether the pending interval had all the power it asked; <paramref name="demandKW"/>
        /// — what the tank needs to hold its reserve now (0 — no antimatter to keep); <paramref name="elapsed"/> — the coming step, s.
        /// </summary>
        public static Outcome Advance(State state, double maxCharge, double demandKW, bool powered, double elapsed)
        {
            var outcome = new Outcome { Next = state };
            outcome.Next.AskOnce = false;
            var max = Math.Max(0, maxCharge);
            var charge = Math.Max(0, Math.Min(max, state.Charge));
            if (state.PendingSeconds > 0)
            {
                if (powered)
                {
                    if (state.PendingCharging)
                        charge = Math.Min(max, charge + state.PendingSeconds);
                    outcome.Next.Warned = false;
                    outcome.Next.Forgive = false;
                }
                else if (state.PendingCharging && !state.Warned)
                    // asked twice: what came may have been between once and twice — the reserve holds, the next step asks once
                    outcome.Next.AskOnce = true;
                else if (state.Forgive)
                    outcome.Next.Forgive = false;
                else if (!state.Warned)
                {
                    outcome.Warn = true;
                    outcome.Next.Warned = true;
                    outcome.Next.Forgive = true;
                }
                else
                {
                    charge -= state.PendingSeconds;
                    if (charge <= 0)
                    {
                        charge = 0;
                        outcome.Explode = true;
                    }
                }
            }
            outcome.Next.Charge = charge;
            if (demandKW > 0 && elapsed > 0 && !outcome.Explode)
            {
                // no refill is tried while the power is known lost (warned): each interval without it is then spent
                outcome.Next.PendingCharging = charge < max && !outcome.Next.AskOnce && !outcome.Next.Warned;
                outcome.Next.PendingSeconds = elapsed;
                outcome.RequestKW = (outcome.Next.PendingCharging ? 2 : 1) * demandKW;
            }
            else
            {
                outcome.Next.PendingCharging = false;
                outcome.Next.PendingSeconds = 0;
            }
            return outcome;
        }

        /// <summary>
        /// Seconds until the battery is empty at the drain seen over the step before (<paramref name="previousAmount"/> to
        /// <paramref name="amount"/> in <paramref name="previousElapsed"/> s); +∞ when it does not run down.
        /// </summary>
        public static double SecondsLeft(double previousAmount, double amount, double previousElapsed)
        {
            if (!(previousElapsed > 0) || double.IsNaN(previousAmount) || double.IsNaN(amount)) return double.PositiveInfinity;
            var drain = (previousAmount - amount) / previousElapsed;
            return drain > 0 ? Math.Max(0, amount) / drain : double.PositiveInfinity;
        }
    }
}
