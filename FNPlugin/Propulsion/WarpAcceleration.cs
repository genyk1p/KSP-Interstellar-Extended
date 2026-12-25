using System;
using UnityEngine;

namespace FNPlugin.Propulsion
{
    /// <summary>
    /// Lets the player's vessel enter time warp under the thrust of a KSPIE engine. The game's limit (TimeWarp.GThreshold, stock 0.1) is
    /// one for all vessels and every scene of the session, and it is also the squared speed a rover may warp at; upstream raised it to
    /// 2–15 on every step of any such engine, running or not, and nobody put it back until the game was restarted. Here it is raised
    /// while an engine pushes and goes back a second after the last push.
    /// </summary>
    [KSPAddon(KSPAddon.Startup.Flight, false)]
    internal sealed class WarpAcceleration : MonoBehaviour
    {
        private const float Keep = 1;

        private static double _stock = double.NaN;
        private static float _askedAt;

        /// <summary>The player's vessel pushes in this step at ×1: warp is allowed up to <paramref name="gees"/>.</summary>
        public static void Allow(Vessel vessel, double gees)
        {
            if (vessel == null || vessel != FlightGlobals.ActiveVessel) return;
            var raised = !double.IsNaN(_stock);
            if (!raised) _stock = TimeWarp.GThreshold;
            TimeWarp.GThreshold = Math.Max(raised ? TimeWarp.GThreshold : _stock, gees);
            _askedAt = Time.fixedTime;
        }

        private void FixedUpdate()
        {
            if (Time.fixedTime - _askedAt > Keep) Restore();
        }

        private void OnDestroy() => Restore();

        private static void Restore()
        {
            if (double.IsNaN(_stock)) return;
            TimeWarp.GThreshold = _stock;
            _stock = double.NaN;
        }
    }
}
