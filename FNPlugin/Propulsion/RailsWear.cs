using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace FNPlugin.Propulsion
{
    /// <summary>
    /// Э4 (ClaudeKSP todo/eng-tz.md; rule ДП9 r4, the hole «engines eternal on warp»): an engine that thrusts while its vessel
    /// is on rails wears its Kerbalism failure node as it does in flight. Kerbalism's EngineFailures (KerbalismEngineFailures)
    /// counts burn time only where it is not on a rails warp above 1× (KEF RunningCheck): there it resets its last check and
    /// adds nothing, so a KSPI engine thrusting through a long warp never aged. The three places where KSPI thrusts on rails
    /// (ModuleEnginesWarp, ElectricEngineControllerFX, InterstellarEngineController) call <see cref="Add"/> after a step of
    /// thrust; it counts exactly where KEF does not — a rails warp above 1× — so the two never count the same seconds (a vessel
    /// packed at 1×, near the active one or in the first frames after a load, is KEF's).
    /// Found by name (no reference to the KEF assembly): without it, or without a member, nothing is done and one line goes to
    /// KSP.log. Counted only with engine failures on in the difficulty settings and a rated burn time above 1 s (as KEF).
    /// A failure point not drawn yet (≤ 0: KEF draws it only at its second check of a running engine off rails — so not when
    /// the warp began within half a second of ignition or of a load, nor after a maintenance) is drawn here by KEF's own
    /// formula, so no rails burn goes without a limit. When the time passes the failure point, the warp stops and the node
    /// breaks (enforced, like KEF's material fatigue); KEF's 20 % explosion is not rolled on rails — a leniency of the rule.
    /// Ignitions are not counted on rails. Kerbalism's reliability panel of the vessel is refreshed as KEF does, at most twice
    /// a real second.
    /// </summary>
    public static class RailsWear
    {
        const string ModuleName = "EngineFailures";
        /// <summary>KEF's failure point: rated × (0.4 + (1 − r^8)) / chance, × QualityScale for a quality engine (KEF.cs RunningCheck).</summary>
        const double FloorShare = 0.4;
        const int Exponent = 8;
        const float PanelRefreshSeconds = 0.5f;

        static bool looked, ready;
        static Type kefType;
        static FieldInfo operationDuration, failDuration, enforceBreakdown, broken, ratedDuration, explode, quality;
        static MethodInfo breakMethod;
        static PropertyInfo prefInstance;
        static FieldInfo prefEnabled, prefChance, qualityScale;
        static MethodInfo kerbalismData, resetStatus;
        static float panelResetAt = -100;
        static readonly System.Random random = new System.Random();
        static readonly HashSet<string> warned = new HashSet<string>();

        static Type FindType(string name)
        {
            foreach (var a in AssemblyLoader.loadedAssemblies)
            {
                var t = a.assembly.GetType(name, false);
                if (t != null) return t;
            }
            return null;
        }

        static void Look()
        {
            if (looked) return;
            looked = true;
            try
            {
                kefType = FindType("KERBALISM.EngineFailures.EngineFailures");
                if (kefType == null)
                {
                    Debug.Log("[KSPI]: Э4 rails wear: Kerbalism EngineFailures not found — engines do not wear on rails");
                    return;
                }
                const BindingFlags all = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
                operationDuration = kefType.GetField("operation_duration", all);
                failDuration = kefType.GetField("fail_duration", all);
                enforceBreakdown = kefType.GetField("enforce_breakdown", all);
                broken = kefType.GetField("broken", all);
                ratedDuration = kefType.GetField("rated_operation_duration", all);
                explode = kefType.GetField("explode", all);
                quality = kefType.GetField("quality", all);
                breakMethod = kefType.GetMethod("Break", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null);
                var prefType = kefType.Assembly.GetType("KERBALISM.EngineFailures.PreferencesEngineFailures", false);
                prefInstance = prefType?.GetProperty("Instance", BindingFlags.Static | BindingFlags.Public);
                prefEnabled = prefType?.GetField("engineFailures", BindingFlags.Instance | BindingFlags.Public);
                prefChance = prefType?.GetField("engineOperationFailureChance", BindingFlags.Instance | BindingFlags.Public);
                qualityScale = FindType("KERBALISM.Settings")?.GetField("QualityScale", BindingFlags.Static | BindingFlags.Public);
                kerbalismData = FindType("KERBALISM.DB")?.GetMethod("KerbalismData", BindingFlags.Static | BindingFlags.Public, null,
                    new[] { typeof(Vessel) }, null);
                resetStatus = kerbalismData?.ReturnType.GetMethod("ResetReliabilityStatus", BindingFlags.Instance | BindingFlags.Public,
                    null, Type.EmptyTypes, null);
                var missing = new List<string>();
                if (operationDuration == null) missing.Add("operation_duration");
                if (failDuration == null) missing.Add("fail_duration");
                if (enforceBreakdown == null) missing.Add("enforce_breakdown");
                if (broken == null) missing.Add("broken");
                if (ratedDuration == null) missing.Add("rated_operation_duration");
                if (breakMethod == null) missing.Add("Break()");
                if (prefInstance == null || prefEnabled == null) missing.Add("PreferencesEngineFailures.Instance.engineFailures");
                if (missing.Count > 0)
                {
                    Debug.LogWarning("[KSPI]: Э4 rails wear: Kerbalism EngineFailures without " + string.Join(", ", missing.ToArray()) +
                                     " — engines do not wear on rails");
                    return;
                }
                if (explode == null)
                    Debug.LogWarning("[KSPI]: Э4 rails wear: EngineFailures.explode not found — a breakdown on rails may explode as in KEF");
                if (quality == null || prefChance == null || qualityScale == null)
                    Debug.LogWarning("[KSPI]: Э4 rails wear: no quality, failure chance or QualityScale — a failure point not drawn " +
                                     "yet is left for KEF to draw off rails");
                if (resetStatus == null)
                    Debug.LogWarning("[KSPI]: Э4 rails wear: no Kerbalism DB.KerbalismData / ResetReliabilityStatus — the vessel's " +
                                     "reliability panel shows the wear only after the warp");
                ready = true;
            }
            catch (Exception e)
            {
                Debug.LogError("[KSPI]: Э4 rails wear: looking for Kerbalism EngineFailures failed — engines do not wear on rails: " + e);
            }
        }

        /// <summary>The engine of <paramref name="part"/> thrust for <paramref name="seconds"/> of game time on rails.</summary>
        public static void Add(Part part, double seconds)
        {
            if (part == null || !(seconds > 0)) return;
            // KEF counts everywhere but a rails warp above 1× (KEF.cs RunningCheck): count only there, never both.
            if (TimeWarp.WarpMode != TimeWarp.Modes.HIGH || TimeWarp.CurrentRate <= 1f) return;
            Look();
            if (!ready) return;
            try
            {
                var pref = prefInstance.GetValue(null, null);
                if (pref == null || !(prefEnabled.GetValue(pref) is bool on) || !on) return;
                for (int i = 0; i < part.Modules.Count; i++)
                {
                    var m = part.Modules[i];
                    if (m == null || m.moduleName != ModuleName || !kefType.IsInstanceOfType(m)) continue;
                    if ((bool)broken.GetValue(m) || (bool)enforceBreakdown.GetValue(m)) continue;
                    double rated = (double)ratedDuration.GetValue(m);
                    if (!(rated > 1)) continue;
                    double burnt = (double)operationDuration.GetValue(m) + seconds;
                    operationDuration.SetValue(m, burnt);
                    double fail = (double)failDuration.GetValue(m);
                    if (fail <= 0)
                    {
                        fail = DrawFailurePoint(m, rated, pref);
                        if (fail > 0) failDuration.SetValue(m, fail);
                    }
                    RefreshPanel(part.vessel);
                    if (fail > 0 && fail < burnt)
                    {
                        TimeWarp.SetRate(0, true);
                        enforceBreakdown.SetValue(m, true);
                        explode?.SetValue(m, false);
                        Debug.Log("[KSPI]: Э4 rails wear: " + part.partInfo?.name + " of " + part.vessel?.vesselName + ": burn time " +
                                  burnt.ToString("F0") + " s (with the warp) past its failure point " + fail.ToString("F0") + " s — broken");
                        breakMethod.Invoke(m, null);
                    }
                }
            }
            catch (Exception e)
            {
                string key = part.partInfo?.name ?? "";
                if (warned.Add(key))
                    Debug.LogError("[KSPI]: Э4 rails wear: " + key + " — burn time on rails not counted: " + e);
            }
        }

        /// <summary>KEF's own formula (KEF.cs RunningCheck); 0 — a member is missing, KEF draws it off rails.</summary>
        static double DrawFailurePoint(PartModule m, double rated, object pref)
        {
            if (quality == null || prefChance == null || qualityScale == null) return 0;
            double scaled = rated;
            if (quality.GetValue(m) is bool q && q && qualityScale.GetValue(null) is double s && s > 0) scaled *= s;
            double chance = prefChance.GetValue(pref) is float c ? c : 1;
            if (!(chance > 0)) return 0;   // failures off by chance 0: KEF would divide by zero too — left to it
            scaled /= chance;
            double r = 1 - Math.Pow(random.NextDouble(), Exponent);
            return scaled * FloorShare + scaled * r;
        }

        static void RefreshPanel(Vessel vessel)
        {
            if (resetStatus == null || vessel == null || Time.realtimeSinceStartup - panelResetAt < PanelRefreshSeconds) return;
            panelResetAt = Time.realtimeSinceStartup;
            var data = kerbalismData.Invoke(null, new object[] { vessel });
            if (data != null) resetStatus.Invoke(data, null);
        }
    }
}
