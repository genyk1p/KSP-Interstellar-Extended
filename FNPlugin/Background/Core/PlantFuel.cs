using System;
using System.Collections.Generic;

namespace FNPlugin.Background.Core
{
    /// <summary>
    /// The fuel of a vessel's reactors in one background step: which of its fuels each one burns, and the operating point of the
    /// plant when some of them have fuel for a part of the step only, or none. A reactor without fuel gives nothing on a loaded
    /// vessel and the generators of the others see the whole demand; here too it is taken out of the solution (ReactorSpec.PowerCap)
    /// and the rest is solved again, so that it does not keep a share of the demand it cannot meet.
    /// </summary>
    public static class PlantFuel
    {
        /// <summary>Less than this is an empty tank, units.</summary>
        private const double Nothing = 1e-9;

        /// <summary>
        /// The variant of its fuel mode a reactor burns, as ReactorFuelType.GetVariantsOrderedByFuelRatio: the one with the
        /// best share of what the step would need at full power (its scarcest fuel counts, no more than 1); the first of the
        /// list among equals. −1 — no variants.
        /// </summary>
        /// <param name="amount">What there is of a fuel: in the reactor's own tank or on the whole vessel (ResourcePerMJ.Own).</param>
        public static int Pick(IList<FuelVariant> variants, Func<ResourcePerMJ, double> amount, double fullPowerMW, double elapsedSeconds)
        {
            if (variants == null || amount == null) return -1;
            var best = -1;
            var bestShare = -1.0;
            for (var i = 0; i < variants.Count; i++)
            {
                if (variants[i] == null) continue;
                var share = 1.0;
                foreach (var fuel in variants[i].Fuels)
                {
                    var need = Clean(fuel.UnitsPerMJ) * Clean(fullPowerMW) * Clean(elapsedSeconds);
                    var there = Clean(amount(fuel));
                    share = Math.Min(share, there <= Nothing ? 0 : need > 0 ? there / need : 1);
                }
                if (share <= bestShare) continue;
                best = i;
                bestShare = share;
            }
            return best;
        }

        /// <summary>
        /// Before the step's first solution: every reactor at its full power, one that has nothing to burn or that
        /// <paramref name="stopped"/> names — out of the plant. Returns the fuel some reactor has none of, or null.
        /// </summary>
        public static string Begin(VesselSpec spec, Func<int, ResourcePerMJ, double> amount, Func<int, bool> stopped, bool infiniteFuel)
        {
            string missing = null;
            for (var r = 0; r < spec.Reactors.Count; r++)
            {
                var reactor = spec.Reactors[r];
                reactor.PowerCap = 1;
                reactor.FuelShare = 1;
                if (stopped != null && stopped(r))
                {
                    Stop(reactor);
                    continue;
                }
                if (infiniteFuel) continue;
                foreach (var fuel in reactor.Fuels)
                {
                    if (!(Clean(fuel.UnitsPerMJ) > 0) || Clean(amount(r, fuel)) > Nothing) continue;
                    Stop(reactor);
                    missing = Name(fuel);
                }
            }
            return missing;
        }

        /// <summary>
        /// The operating point of the step with the fuel there is: <paramref name="solve"/> gives the plant's for the caps of its
        /// reactors; one whose fuel does not last at the power it came to is capped at what it lasts for and the plant is solved
        /// again (the others take over, and may run short in turn). The vessel's stock of a fuel is shared by the reactors burning
        /// it in proportion to their need. <see cref="Begin"/> first. <paramref name="limiting"/> — the fuel that ran short, or null.
        /// </summary>
        public static SteadyState Solve(VesselSpec spec, Func<SteadyState> solve, Func<int, ResourcePerMJ, double> amount, double elapsedSeconds,
            bool infiniteFuel, out string limiting)
        {
            limiting = null;
            var state = solve();
            if (infiniteFuel || !(elapsedSeconds > 0)) return state;
            // every round caps one reactor at least, or a capped one harder; a plant that has not settled by then is left where it is
            for (var round = 0; round < 2 * spec.Reactors.Count + 1; round++)
            {
                var needed = new Dictionary<string, double>();
                for (var r = 0; r < spec.Reactors.Count; r++)
                    foreach (var fuel in spec.Reactors[r].Fuels)
                    {
                        if (fuel.Own) continue;
                        needed.TryGetValue(fuel.Resource, out var sum);
                        needed[fuel.Resource] = sum + Need(spec, state, r, fuel, elapsedSeconds);
                    }

                var again = false;
                for (var r = 0; r < spec.Reactors.Count; r++)
                {
                    var reactor = spec.Reactors[r];
                    if (!(reactor.PowerCap > 0)) continue;
                    var share = 1.0;
                    foreach (var fuel in reactor.Fuels)
                    {
                        var need = fuel.Own ? Need(spec, state, r, fuel, elapsedSeconds) : needed[fuel.Resource];
                        if (!(need > 0)) continue;
                        var has = Clean(amount(r, fuel)) / need;
                        if (has >= share) continue;
                        share = has;
                        if (has < 1 - 1e-9) limiting = Name(fuel);
                    }
                    if (share >= 1 - 1e-9) continue;
                    reactor.FuelShare *= share;
                    reactor.PowerCap = share * state.ReactorPowerRatio[r];
                    if (reactor.PowerCap <= 1e-12) Stop(reactor);
                    again = true;
                }
                if (!again) return state;
                state = solve();
            }
            return state;
        }

        private static double Need(VesselSpec spec, SteadyState state, int reactor, ResourcePerMJ fuel, double elapsedSeconds) =>
            SteadyStateSolver.ReactorMegajoulesPerSecond(spec, state, reactor) * Clean(fuel.UnitsPerMJ) * elapsedSeconds;

        private static void Stop(ReactorSpec reactor)
        {
            reactor.PowerCap = 0;
            reactor.FuelShare = 0;
        }

        private static string Name(ResourcePerMJ fuel) => fuel.Own ? fuel.Resource + " inside the reactor" : fuel.Resource;

        private static double Clean(double value) => double.IsNaN(value) || double.IsInfinity(value) || value < 0 ? 0 : value;
    }
}
