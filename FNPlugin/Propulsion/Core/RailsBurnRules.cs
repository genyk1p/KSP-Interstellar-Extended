using System;

namespace FNPlugin.Propulsion.Core
{
    /// <summary>
    /// The rules of a burn on rails (the main project's todo/ion-warp-root-heading-tz.md, 2026-12-13): no KSP or Unity types, tested
    /// in Background.Tests. The side that talks to the game is <see cref="RailsBurn"/>.
    /// </summary>
    public static class RailsBurnRules
    {
        /// <summary>A vessel may begin to push on rails turned at most this far from the SAS direction (cosine; 37°, as at ×100).</summary>
        public const double WidestStart = 0.8;

        /// <summary>m/s to the node at which the maneuver is done.</summary>
        public const double DoneLeft = 0.1;

        /// <summary>A last, shortened push that leaves more than this share of what was left has reached the closest it can get.</summary>
        public const double StuckShare = 0.8;

        /// <summary>kN: less is no thrust.</summary>
        public const double NoThrust = 0.0000005;

        /// <summary>
        /// The cosine a vessel's facing must exceed. It loosens with the length of the step: SAS has that long to turn, and the
        /// direction itself moves on between two steps. From ×1000 (20 s a step) it lets any direction through — right for a vessel held on
        /// its direction in the step before, wrong for one that only begins: facing anywhere, it was turned at once and pushed.
        /// </summary>
        public static double Tolerance(double stepSeconds, bool held)
        {
            var tolerance = 1 - stepSeconds * 0.1;
            return held ? tolerance : Math.Max(tolerance, WidestStart);
        }

        /// <summary>The share of a step's push that brings the vessel to the node and not past it.</summary>
        public static double StepShare(double stepDeltaV, double left)
        {
            return stepDeltaV > 0 && left < stepDeltaV ? Math.Max(0, left / stepDeltaV) : 1;
        }

        /// <summary>After a shortened push: nothing is left, or pushing hardly helps any more (the burn's place on the orbit is not the
        /// node's, so a part of the planned change cannot be made from here).</summary>
        public static bool Done(double leftBefore, double leftAfter)
        {
            return !(leftAfter > DoneLeft) || leftAfter > leftBefore * StuckShare;
        }

        /// <summary>Whether a burn that ended may be called the maneuver done, or only says what is left of it: at most 1 m/s, or 2 % of
        /// what the burn began with.</summary>
        public static bool Reached(double first, double left)
        {
            return !(left > Math.Max(1, first * 0.02));
        }
    }

    /// <summary>
    /// Whether the full pushes of one burn still bring the node closer. A burn too far from the node along the orbit never gets there:
    /// the engines would push until the tanks are empty.
    /// </summary>
    public sealed class RailsBurnProgress
    {
        /// <summary>This share of the maneuver (as it was when the warp began) may be spent without coming closer.</summary>
        public const double WasteShare = 0.5;

        /// <summary>m/s to the node when the burn began on rails.</summary>
        public double First => _first;

        private readonly double _first;
        private double _closest;
        private double _wasted;

        public RailsBurnProgress(double left)
        {
            _first = left;
            _closest = left;
        }

        public void Pushed(double deltaV, double left)
        {
            if (left < _closest)
            {
                _closest = left;
                _wasted = 0;
            }
            else
                _wasted += deltaV;
        }

        public bool NoCloser => _wasted > _first * WasteShare;
    }
}
