using System;

namespace FNPlugin.Refinery.Core
{
    /// <summary>Where a vessel stands to the air of the body it is at.</summary>
    public enum AirPlace
    {
        /// <summary>On the ground or on water, of a body with air or without.</summary>
        Surface,
        /// <summary>Flying below the edge of the air.</summary>
        Air,
        /// <summary>Above the edge: traces of gas, met at orbital speed.</summary>
        Above,
        /// <summary>Off the ground of a body without air.</summary>
        NoAir
    }

    /// <summary>
    /// One rule for every process that takes gas from outside (todo/scoop-tz.md К1 of the main project; rules СГ2): what a refinery may collect where its
    /// vessel is. Asked by the loaded process, by its catch-up on load and by the background step (which bills the power of the catch-up), so
    /// the three never disagree. No KSP types: tested in Background.Tests.
    /// «Dish» — the part with the unfolding collector (AtmosphereProcessor with an animation); the other six parts have an opening of 1 m².
    /// </summary>
    public static class AirCollecting
    {
        /// <summary>The flow through an opening is density (kg/m³) × speed (m/s) × area (m²) — kilograms a second; the process counts in tonnes.</summary>
        public const double TonnesPerKilogram = 1e-3;

        public static AirPlace PlaceOf(bool landedOrSplashed, bool hasAir, double altitude, double atmosphereDepth)
        {
            if (landedOrSplashed) return AirPlace.Surface;
            if (!hasAir || !(atmosphereDepth > 0)) return AirPlace.NoAir;
            return altitude < atmosphereDepth ? AirPlace.Air : AirPlace.Above;
        }

        /// <summary>
        /// The process may run on a loaded vessel. <paramref name="dishFreely"/> — the dish collects above the air by its process, without an engine
        /// (as the original Interstellar does); without it only the keeping of the orbit gives gas there.
        /// </summary>
        public static bool Runs(AirPlace place, bool dish, bool dishFreely)
        {
            switch (place)
            {
                case AirPlace.Surface:
                case AirPlace.Air:
                    return true;
                case AirPlace.Above:
                    return dish && dishFreely;
                default:
                    return false;
            }
        }

        /// <summary>
        /// The process also works while the vessel is away: its power is billed in the background and its gas comes on load. On the
        /// ground always; in flight never — a vessel leaves the air or dies in it; above the air the dish that may, on an orbit clear of the air.
        /// </summary>
        public static bool RunsAway(AirPlace place, bool dish, bool dishFreely, bool orbitClearOfAir)
        {
            switch (place)
            {
                case AirPlace.Surface:
                    return true;
                case AirPlace.Above:
                    return orbitClearOfAir && Runs(place, dish, dishFreely);
                default:
                    return false;
            }
        }

        /// <summary>
        /// t/s of the process's own opening off the ground. In the air a dish takes nothing: the flow would tear it off.
        /// <paramref name="opening"/> — how far it is open and turned to the flow, 0..1.
        /// </summary>
        public static double OwnFlow(AirPlace place, bool dish, bool dishFreely, double densityKgM3, double airSpeed, double area, double opening)
        {
            if (!Runs(place, dish, dishFreely) || place == AirPlace.Air && dish) return 0;
            return densityKgM3 * airSpeed * area * opening * TonnesPerKilogram;
        }
    }
}
