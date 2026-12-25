using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace FNPlugin.Background
{
    /// <summary>
    /// What took and made a resource on a vessel in Kerbalism's last step of it, by Kerbalism's own account (the "resource
    /// brokers" of its monitor: KERBALISM.API.ResourceBrokers, found by name, no reference). The account holds what was made
    /// whether the battery had room for it or not, so it tells the consumption of the rest of the vessel where the battery's change
    /// does not (a full one). On an empty battery it does not either: the processes and drills (Kerbalism's recipes) are cut to the
    /// charge there is and are entered cut (ElectricDemand asks for more then).
    /// </summary>
    internal static class KerbalismAccount
    {
        /// <summary>Broker of the changes Kerbalism did not make itself (ResourceBroker.Generic): a tank emptied by hand, an aged battery.</summary>
        private const string Others = "Others";
        private const string SolarPanel = "SolarPanel";

        private static bool _looked;
        private static Func<Vessel, string, List<KeyValuePair<string[], double>>> _brokers;
        private static Func<Vessel, object> _vesselData;
        private static MethodInfo _sunlight;

        /// <summary>The net consumption of the rest of the vessel, units/s (negative — more is made than taken).</summary>
        public struct Net
        {
            /// <summary>With what the solar panels give in the light of the coming step; NaN — no account (no Kerbalism, the first step after the
            /// game loads).</summary>
            public double Now;
            /// <summary>Without the solar panels: what it takes in the dark.</summary>
            public double Dark;
        }

        /// <summary>
        /// What everything but the broker <paramref name="mine"/> takes of the vessel's <paramref name="resource"/>. The solar panels count as they
        /// worked in the last step times the light of the coming one over the light of that one (<paramref name="sunlight"/>, kept by the caller): after
        /// the sunset of a base, whole or in the middle of a step, a step may last for hours.
        /// </summary>
        public static Net Consumption(Vessel vessel, string resource, string mine, ref double sunlight)
        {
            var unknown = new Net { Now = double.NaN, Dark = double.NaN };
            Look();
            if (_brokers == null) return unknown;
            try
            {
                var light = _sunlight == null ? 1 : (double)_sunlight.Invoke(_vesselData(vessel), null);
                var share = sunlight > 0 ? Math.Max(0, Math.Min(1, light / sunlight)) : 1;
                sunlight = light;
                var entries = _brokers(vessel, resource);
                if (entries == null || entries.Count == 0) return unknown;
                double rest = 0, panels = 0;
                foreach (var entry in entries)
                {
                    // { category, id, title }
                    var info = entry.Key;
                    var id = info != null && info.Length > 1 ? info[1] : null;
                    if (id == mine || id == Others) continue;
                    if (entry.Value > 0 && info != null && info[0] == SolarPanel) panels += entry.Value;
                    else rest -= entry.Value;
                }
                if (double.IsNaN(rest) || double.IsInfinity(rest) || double.IsNaN(panels) || double.IsInfinity(panels) || double.IsNaN(share)) return unknown;
                return new Net { Now = rest - panels * share, Dark = rest };
            }
            catch (Exception e)
            {
                Debug.LogError("[KSPI]: Kerbalism's account of " + resource + " does not read, the battery is measured instead: " + e);
                _brokers = null;
                return unknown;
            }
        }

        private static void Look()
        {
            if (_looked) return;
            _looked = true;
            if (!Kerbalism.IsLoaded || Kerbalism.Assembly == null) return;
            try
            {
                var api = Kerbalism.Assembly.GetType("KERBALISM.API");
                _brokers = Bind<Func<Vessel, string, List<KeyValuePair<string[], double>>>>(api, "ResourceBrokers", typeof(Vessel), typeof(string));
                _vesselData = Bind<Func<Vessel, object>>(Kerbalism.Assembly.GetType("KERBALISM.DB"), "KerbalismData", typeof(Vessel));
                var light = Kerbalism.Assembly.GetType("KERBALISM.VesselData")?.GetProperty("EnvSunlightFactor", typeof(double))?.GetGetMethod();
                if (_vesselData != null) _sunlight = light;
            }
            catch (Exception e)
            {
                Debug.LogError("[KSPI]: Kerbalism's account not found: " + e);
            }
            if (_brokers == null)
                Debug.LogWarning("[KSPI]: KERBALISM.API.ResourceBrokers not found: the consumption of unloaded vessels is measured from the battery");
            else if (_sunlight == null)
                Debug.LogWarning("[KSPI]: KERBALISM.VesselData.EnvSunlightFactor not found: unloaded vessels learn of a sunset one step late");
        }

        private static T Bind<T>(Type type, string name, params Type[] arguments) where T : class
        {
            var method = type?.GetMethod(name, BindingFlags.Public | BindingFlags.Static, null, arguments, null);
            return method == null ? null : Delegate.CreateDelegate(typeof(T), method, false) as T;
        }
    }
}
