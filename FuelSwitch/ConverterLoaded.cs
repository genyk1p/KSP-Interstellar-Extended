using System;
using System.Collections.Generic;
using InterstellarFuelSwitch.Background;
using KSP.Localization;

namespace InterstellarFuelSwitch
{
    /// <summary>
    /// InterstellarResourceConverter on a loaded vessel that Kerbalism simulates: the module's public ResourceUpdate, which
    /// Kerbalism calls every physics step of the vessel (VesselData.ResourceUpdate) and whose rates it applies itself
    /// (Produce / Consume at its Sync). Upstream the converter moves the resources in FixedUpdate through
    /// part.RequestResource — production Kerbalism does not know about, so above ×1000 Kerbalism stopped the warp
    /// («A producer of Ammonia has incoherent behavior at high warp speed», the main project's
    /// todo/ifs-converter-loaded-warp-tz.md). While Kerbalism calls ResourceUpdate, FixedUpdate does not convert.
    ///
    /// The step is <see cref="ConverterStep"/>, as in the background: the slider's share in either direction, at most the
    /// full-power rate × step, what the source has, what the target can hold, and the stored energy Kerbalism had at its
    /// last sync less what the converters of this step have claimed (no credit among the converters of a step; a stock
    /// consumer that drained the battery since that sync can leave one step partly unpaid — Kerbalism clamps the battery
    /// at zero, and the next step sees it empty), without overshooting the share on long steps. The rates and the energy price are the loaded module's (FixedUpdate's, after TweakScale), not the
    /// prefab's. Kerbalism applies the requests to the whole vessel (every tank with flow on, whatever the crossfeed),
    /// so the share and the room are counted over the whole vessel too, not over the crossfeed set FixedUpdate and the
    /// background use. The converters of one vessel step see each other's work through a tally of the step (what they
    /// took, made and spent), since Kerbalism's availableResources is not updated between modules: two tanks of one pair
    /// do not convert past the share, and the gas made never exceeds the room left, so Kerbalism's per-resource clamp
    /// does not drop it (lost mass).
    ///
    /// Not run here, as in the background (<see cref="ConverterBackground.Config.Runs"/>): pairs with an energy resource
    /// or intake air, more than one resource on a side — those stay in FixedUpdate.
    /// </summary>
    internal static class ConverterLoaded
    {
        private static string _title;

        /// <summary>
        /// The converters' name in Kerbalism's lists of producers and consumers (loaded and background). A key the IFS of
        /// CKAN does not have: its text comes from the fork's localization or our patch; without it, English.
        /// </summary>
        internal static string Title
        {
            get
            {
                if (_title != null)
                    return _title;
                try
                {
                    _title = Localizer.TryGetStringByTag("#LOC_IFS_ResourceConverter_kerbalismTitle", out var text)
                        && !string.IsNullOrEmpty(text)
                        ? text
                        : "Tank liquid/gas conversion";
                }
                catch (Exception)
                {
                    return "Tank liquid/gas conversion"; // the localizer not ready: English now, the key next time
                }
                return _title;
            }
        }

        // ---------- tally of one vessel step ----------

        private static readonly StepTally Tally = new StepTally();

        /// <summary>The vessel's amount and capacity of a resource as Kerbalism counts them: every part, flow on.</summary>
        private static StepTally.Stock ReadStock(Vessel v, string resource)
        {
            var s = new StepTally.Stock();
            foreach (var p in v.parts)
            {
                if (p == null || p.Resources == null)
                    continue;
                var r = p.Resources.Get(resource);
                if (r == null || !r.flowState)
                    continue;
                s.Amount += Math.Max(0, r.amount);
                s.Max += Math.Max(0, r.maxAmount);
            }
            return s;
        }

        private static double EnergyAvailable(Vessel v, string resource, Dictionary<string, double> availableResources,
            double reserveShare)
        {
            double stored = availableResources != null && availableResources.TryGetValue(resource, out var a) ? a : 0;
            double capacity = reserveShare > 0 ? Tally.StockOf(resource, r => ReadStock(v, r)).Max : 0;
            return ConverterStep.EnergyAvailable(stored, capacity, reserveShare, Tally.Claimed(resource));
        }

        private static readonly HashSet<string> LoggedErrors = new HashSet<string>();

        /// <summary>
        /// One KSP.log line per kind of failure (Kerbalism calls the converters every physics step); the first vessel, part
        /// and pair it happened on are named.
        /// </summary>
        internal static void LogFailure(string where, InterstellarResourceConverter m, Exception e)
        {
            try
            {
                if (LoggedErrors.Count < 20 && LoggedErrors.Add(where + e.GetType().Name + e.Message))
                    UnityEngine.Debug.LogError("[IFS] resource converter " + where + " failed (vessel '"
                        + (m != null && m.vessel != null ? m.vessel.vesselName : "?") + "', part "
                        + (m != null && m.part != null ? m.part.partInfo?.name : "?") + ", "
                        + (m != null ? m.primaryResourceNames + " <-> " + m.secondaryResourceNames : "?")
                        + "; the converter falls back to FixedUpdate; further failures of this kind are not logged): " + e);
            }
            catch (Exception)
            {
                // logging must not throw into Kerbalism's step
            }
        }

        /// <summary>
        /// One Kerbalism step of a loaded converter. <paramref name="cfg"/>: the module's names and flags (Runs is true);
        /// <paramref name="pair"/> and the energy prices: the loaded module's numbers. Adds the rates (units per second of
        /// the step) to <paramref name="requests"/>; <paramref name="plan"/> — what it does (empty: nothing this step).
        /// False: the step failed (logged once per kind) and nothing was requested — the caller leaves the step to
        /// FixedUpdate.
        /// </summary>
        internal static bool Step(InterstellarResourceConverter m, ConverterBackground.Config cfg, ConverterPair pair,
            double primaryEnergyPerUnit, double secondaryEnergyPerUnit, double seconds,
            Dictionary<string, double> availableResources, List<KeyValuePair<string, double>> requests, out ConverterPlan plan)
        {
            plan = new ConverterPlan();
            try
            {
                var v = m.vessel;
                if (v == null || requests == null || !(seconds > 0) || double.IsInfinity(seconds))
                    return true;

                // Kerbalism calls the ResourceUpdate of all modules of a vessel back to back in one FixedUpdate
                Tally.Begin(v.id, UnityEngine.Time.fixedTime);
                var primary = Tally.StockOf(cfg.Primary, r => ReadStock(v, r));
                var secondary = Tally.StockOf(cfg.Secondary, r => ReadStock(v, r));
                if (!(primary.Max > 0) || !(secondary.Max > 0))
                    return true;

                double reserveShare = m.showPowerUsageFloatRange ? 1 - m.powerUsagePercentage / 100d : 0;
                double primaryEnergy = m.primaryConversionCostPower
                    ? EnergyAvailable(v, cfg.PrimaryEnergy, availableResources, reserveShare) : 0;
                double secondaryEnergy = m.secondaryConversionCostPower
                    ? EnergyAvailable(v, cfg.SecondaryEnergy, availableResources, reserveShare) : 0;

                var p = ConverterStep.Plan(pair, m.convertPercentage, m.percentageMinValue, m.percentageMaxValue,
                    primary.Amount, primary.Max, secondary.Amount, secondary.Max,
                    m.primaryConversionCostPower, m.secondaryConversionCostPower,
                    primaryEnergyPerUnit, secondaryEnergyPerUnit, primaryEnergy, secondaryEnergy, seconds);
                if (p.IsEmpty)
                    return true;

                string source = p.PrimaryToSecondary ? cfg.Primary : cfg.Secondary;
                string target = p.PrimaryToSecondary ? cfg.Secondary : cfg.Primary;
                string energy = p.PrimaryToSecondary ? cfg.PrimaryEnergy : cfg.SecondaryEnergy;
                Tally.Apply(p, p.PrimaryToSecondary ? primary : secondary, p.PrimaryToSecondary ? secondary : primary, energy);

                requests.Add(new KeyValuePair<string, double>(source, -p.SourceTaken / seconds));
                requests.Add(new KeyValuePair<string, double>(target, p.TargetMade / seconds));
                if (p.Energy > 0)
                    requests.Add(new KeyValuePair<string, double>(energy, -p.Energy / seconds));
                plan = p;
                return true;
            }
            catch (Exception e)
            {
                LogFailure("Kerbalism step", m, e);
                plan = new ConverterPlan();
                return false;
            }
        }
    }
}
