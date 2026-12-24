using System;
using System.Collections.Generic;
using System.Globalization;
using FNPlugin.Refinery.Core;
using UnityEngine;

namespace FNPlugin.Refinery
{
    /// <summary>
    /// SCOOP_KEEPING and SCOOP_KEEPING_ENGINE (Parts/Utility/ParticleScoop/ScoopKeeping.cfg), read once. Missing or wrong — one error in KSP.log and the keeping
    /// is not offered (Numbers null).
    /// </summary>
    internal static class ScoopConfig
    {
        static bool _read;
        static ScoopNumbers _numbers;
        static readonly HashSet<string> _engines = new HashSet<string>();

        public static ScoopNumbers Numbers { get { Read(); return _numbers; } }
        /// <summary>The cfg names of the engines that may hold the orbit.</summary>
        public static ICollection<string> Engines { get { Read(); return _engines; } }

        static void Read()
        {
            if (_read) return;
            _read = true;
            try
            {
                var nodes = GameDatabase.Instance.GetConfigNodes("SCOOP_KEEPING");
                if (nodes == null || nodes.Length != 1) throw new FormatException((nodes?.Length ?? 0) + " nodes SCOOP_KEEPING, one is needed");
                var n = new ScoopNumbers();
                foreach (var field in typeof(ScoopNumbers).GetFields())
                {
                    var key = char.ToLowerInvariant(field.Name[0]) + field.Name.Substring(1);
                    if (!double.TryParse(nodes[0].GetValue(key), NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
                        throw new FormatException("SCOOP_KEEPING: " + key + " = " + (nodes[0].GetValue(key) ?? "nothing"));
                    field.SetValue(n, value);
                }
                if (n.Bad() != null) throw new FormatException("SCOOP_KEEPING: " + n.Bad() + " is not above zero");
                foreach (var engine in GameDatabase.Instance.GetConfigNodes("SCOOP_KEEPING_ENGINE"))
                    if (!string.IsNullOrEmpty(engine.GetValue("part")))
                        _engines.Add(engine.GetValue("part").Replace('_', '.'));
                if (_engines.Count == 0) throw new FormatException("no SCOOP_KEEPING_ENGINE");
                _numbers = n;
            }
            catch (Exception e)
            {
                Debug.LogError("[KSPI]: scoop: the keeping of the orbit is not offered, its config is not read: " + e.Message);
            }
        }
    }
}
