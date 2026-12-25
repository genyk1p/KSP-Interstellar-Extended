using System;
using System.Collections.Generic;

namespace FNPlugin.Background.Core
{
    /// <summary>The way of one wavelength from the relays to a receiver: the chain with the best product of leg efficiencies.</summary>
    public static class BeamPaths
    {
        /// <summary>No next relay: the leg ends at the receiver (or the relay is not reached at all: its efficiency is 0).</summary>
        public const int Receiver = -1;

        /// <param name="toReceiver">Efficiency of the leg from each relay to the receiver; 0 when it does not see it or does not carry the wave.</param>
        /// <param name="leg">Efficiency of the leg from a farther relay to a nearer one: leg(from, to); 0 when there is none.</param>
        /// <param name="efficiency">Best efficiency from each relay to the receiver, 0 when not reached.</param>
        /// <param name="next">The relay the beam goes to from each relay, <see cref="Receiver"/> when it goes to the receiver.</param>
        public static void Solve(IList<double> toReceiver, Func<int, int, double> leg, out double[] efficiency, out int[] next)
        {
            var count = toReceiver.Count;
            efficiency = new double[count];
            next = new int[count];
            var done = new bool[count];
            for (var i = 0; i < count; i++)
            {
                efficiency[i] = Fraction(toReceiver[i]);
                next[i] = Receiver;
            }
            while (true)
            {
                // the best relay not settled yet: no leg is above 1, so nothing settled later can improve it
                var best = -1;
                for (var i = 0; i < count; i++)
                    if (!done[i] && efficiency[i] > 0 && (best < 0 || efficiency[i] > efficiency[best])) best = i;
                if (best < 0) return;
                done[best] = true;
                for (var i = 0; i < count; i++)
                {
                    if (done[i]) continue;
                    var through = Fraction(leg(i, best)) * efficiency[best];
                    if (!(through > efficiency[i])) continue;
                    efficiency[i] = through;
                    next[i] = best;
                }
            }
        }

        /// <summary>The relays on the way from <paramref name="first"/> (nearest to the transmitter), the one the receiver sees first.</summary>
        public static List<int> Chain(int first, IList<int> next)
        {
            var chain = new List<int>();
            for (var i = first; i != Receiver && chain.Count < next.Count; i = next[i]) chain.Insert(0, i);
            return chain;
        }

        private static double Fraction(double value) => double.IsNaN(value) || value < 0 ? 0 : value > 1 ? 1 : value;
    }
}
