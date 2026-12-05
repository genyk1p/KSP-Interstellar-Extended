using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using InterstellarFuelSwitch.Background;

namespace InterstellarFuelSwitch
{
    /// <summary>
    /// InterstellarResourceConverter on an unloaded vessel, in Kerbalism's background step (the module's static
    /// BackgroundUpdate). Upstream the converter works only in FixedUpdate, so an unloaded vessel's gas was not refilled
    /// from its liquid (the main project's todo/ifs-converter-background-tz.md).
    ///
    /// The step reads the tanks the loaded converter reads: a crossfeed-bound resource (the liquids, STACK_PRIORITY_SEARCH)
    /// in the parts of the converter's crossfeed set, written to the module's save by OnSave (<see cref="CrossfeedKey"/>;
    /// a vessel saved by an older build uses all its parts until it is loaded once), a vessel-wide one in all parts, a
    /// NO_FLOW one in the part itself — only tanks with flow on. The decision and the amounts are <see cref="ConverterStep"/>.
    /// The liquid and the gas are moved in those snapshot tanks directly (Kerbalism re-reads snapshot amounts when it syncs
    /// the vessel's resources), so the converters of a step see each other's work, as on a loaded vessel; the energy is a
    /// Kerbalism request, at most the stored charge less what the converters of the same step have claimed. There is no
    /// catch-up on load, and this background step does not run on a loaded vessel (there ConverterLoaded runs through
    /// Kerbalism's ResourceUpdate, or FixedUpdate without Kerbalism), so nothing is converted twice.
    ///
    /// Not run here: pairs with an energy resource (ElectricCharge, Megajoules, KilowattHour, WasteHeat — the battery and
    /// KSPIE's power belong to Kerbalism and the KSPIE background power model) or with intake air (made by intakes only on
    /// a loaded vessel), and converters with more than one resource on a side (none in the build).
    /// </summary>
    internal static class ConverterBackground
    {
        /// <summary>Save key: flight ids of the crossfeed set parts that hold one of the converter's resources.</summary>
        internal const string CrossfeedKey = "bgCrossfeedParts";

        private static readonly HashSet<string> NotInBackground = new HashSet<string>
        {
            "ElectricCharge", "Megajoules", "KilowattHour", "WasteHeat", "IntakeAir", "IntakeAtm",
        };

        internal sealed class Config
        {
            internal bool Runs;
            internal string Primary;
            internal string Secondary;
            internal ResourceFlowMode PrimaryFlow;
            internal ResourceFlowMode SecondaryFlow;
            internal ConverterPair Pair;
            internal string PrimaryEnergy;
            internal string SecondaryEnergy;
            internal double PrimaryEnergyPerUnit;
            internal double SecondaryEnergyPerUnit;

            internal bool NeedsCrossfeed => IsCrossfeedBound(PrimaryFlow) || IsCrossfeedBound(SecondaryFlow);
        }

        /// <summary>
        /// The background numbers of a converter (its config fields; OnStart never runs on a prefab). The step uses the
        /// prefab's; OnSave builds them on the flight module too, where TweakScale may have scaled the powers, but uses
        /// only the names and flags there — do not take Pair from a flight module.
        /// </summary>
        internal static Config Build(InterstellarResourceConverter m)
        {
            var cfg = new Config();
            var library = PartResourceLibrary.Instance;
            if (m == null || library == null)
                return cfg;
            var primaries = (m.primaryResourceNames ?? string.Empty).Split(';');
            var secondaries = (m.secondaryResourceNames ?? string.Empty).Split(';');
            if (primaries.Length != 1 || secondaries.Length != 1)
                return cfg;
            var primary = library.GetDefinition(primaries[0].Trim());
            var secondary = library.GetDefinition(secondaries[0].Trim());
            if (primary == null || secondary == null || primary.id == secondary.id)
                return cfg;
            if (NotInBackground.Contains(primary.name) || NotInBackground.Contains(secondary.name)
                || primary.name == m.primaryConversionEnergyResource || primary.name == m.secondaryConversionEnergResource
                || secondary.name == m.primaryConversionEnergyResource || secondary.name == m.secondaryConversionEnergResource)
                return cfg;
            if (m.primaryConversionCostPower && library.GetDefinition(m.primaryConversionEnergyResource) == null)
                return cfg;
            if (m.secondaryConversionCostPower && library.GetDefinition(m.secondaryConversionEnergResource) == null)
                return cfg;

            var pair = ConverterPair.FromConfig(primary.density, secondary.density, primary.unitCost, secondary.unitCost,
                m.primaryNormalizedDensity, m.secondaryNormalizedDensity, m.maxPowerPrimary, m.maxPowerSecondary,
                m.primaryConversionEnergyCost, m.secondaryConversionEnergyCost);
            if (!pair.IsValid)
                return cfg;

            cfg.Primary = primary.name;
            cfg.Secondary = secondary.name;
            cfg.PrimaryFlow = primary.resourceFlowMode;
            cfg.SecondaryFlow = secondary.resourceFlowMode;
            cfg.Pair = pair;
            cfg.PrimaryEnergy = m.primaryConversionEnergyResource;
            cfg.SecondaryEnergy = m.secondaryConversionEnergResource;
            cfg.PrimaryEnergyPerUnit = ConverterStep.EnergyPerUnit(m.maxPowerPrimary, m.primaryConversionEnergyMult, pair.PrimaryRate);
            cfg.SecondaryEnergyPerUnit = ConverterStep.EnergyPerUnit(m.maxPowerPrimary, m.secondaryConversionEnergMult, pair.SecondaryRate);
            cfg.Runs = true;
            return cfg;
        }

        private static bool IsCrossfeedBound(ResourceFlowMode mode) =>
            mode == ResourceFlowMode.STACK_PRIORITY_SEARCH || mode == ResourceFlowMode.STAGE_STACK_FLOW
            || mode == ResourceFlowMode.STAGE_STACK_FLOW_BALANCE;

        private static bool IsVesselWide(ResourceFlowMode mode) =>
            mode == ResourceFlowMode.ALL_VESSEL || mode == ResourceFlowMode.STAGE_PRIORITY_FLOW
            || mode == ResourceFlowMode.ALL_VESSEL_BALANCE || mode == ResourceFlowMode.STAGE_PRIORITY_FLOW_BALANCE;

        // ---------- save (loaded vessel) ----------

        /// <summary>
        /// OnSave of a loaded converter that acts: the parts of its crossfeed set holding the pair's resources, so the
        /// background reads the same tanks. When the part's crossfeed set is not built (a save right after a load or a
        /// launch) the list of the module's last good save is written again (<paramref name="lastGood"/>, kept by the
        /// module), so one such save does not send the background to the whole vessel.
        /// </summary>
        internal static void SaveCrossfeed(InterstellarResourceConverter m, ConfigNode node, string primary, string secondary,
            ref string lastGood)
        {
            var part = m.part;
            var set = part != null ? part.crossfeedPartSet : null;
            var parts = set != null ? set.GetParts() : null;
            if (parts != null)
            {
                var ids = new StringBuilder();
                foreach (var p in parts)
                {
                    if (p == null || p.Resources == null)
                        continue;
                    if (!p.Resources.Contains(primary) && !p.Resources.Contains(secondary))
                        continue;
                    if (ids.Length > 0)
                        ids.Append(',');
                    ids.Append(p.flightID.ToString(CultureInfo.InvariantCulture));
                }
                lastGood = ids.ToString();
            }
            if (lastGood != null)
                node.SetValue(CrossfeedKey, lastGood, true);
        }

        // ---------- background step (unloaded vessel) ----------

        /// <summary>
        /// Kerbalism's consumer name for the converters' energy (its resource window lists consumers by it) — the same as on
        /// a loaded vessel. Was #LOC_IFS_ResourceConverter_groupName, which the ru localization of IFS lacks (the raw key).
        /// </summary>
        private static string Title => ConverterLoaded.Title;

        private static Guid _tallyVessel;
        private static double _tallyTime = double.NaN;
        private static readonly Dictionary<string, double> Claimed = new Dictionary<string, double>();

        /// <summary>
        /// Stored energy the converters of this vessel's current Kerbalism step have already spent. A different vessel or
        /// physics tick (Unity's fixedTime: Kerbalism steps from FixedUpdate, each vessel at most once a tick; game time
        /// could stand still) starts a new tally: Background.Update runs all modules of one vessel back to back, and every
        /// Claim follows this call in the same step.
        /// </summary>
        private static double ClaimedSoFar(Guid vessel, double now, string resource)
        {
            if (vessel != _tallyVessel || now != _tallyTime)
            {
                _tallyVessel = vessel;
                _tallyTime = now;
                Claimed.Clear();
            }
            return Claimed.TryGetValue(resource, out var c) ? c : 0;
        }

        private static void Claim(string resource, double amount)
        {
            Claimed.TryGetValue(resource, out var c);
            Claimed[resource] = c + amount;
        }

        private static readonly HashSet<string> LoggedErrors = new HashSet<string>();

        internal static string Step(InterstellarResourceConverter prefab, Vessel v, ProtoPartSnapshot part,
            ProtoPartModuleSnapshot module, Dictionary<string, double> availableResources,
            List<KeyValuePair<string, double>> resourceChangeRequest, double elapsed_s)
        {
            try
            {
                if (prefab == null || v == null || v.protoVessel == null || part == null || module == null
                    || resourceChangeRequest == null || !(elapsed_s > 0) || double.IsInfinity(elapsed_s))
                    return Title;
                var values = module.moduleValues;
                if (values == null)
                    return Title;
                float percentage = ReadFloat(values, nameof(InterstellarResourceConverter.convertPercentage), prefab.convertPercentage);
                if (percentage == 0 || float.IsNaN(percentage))
                    return Title;
                var cfg = prefab.BackgroundConfig;
                if (cfg == null || !cfg.Runs)
                    return Title;
                if (prefab.requiresPrimaryLocalInFlight && !Holds(part, cfg.Primary))
                    return Title;

                var crossfeed = cfg.NeedsCrossfeed ? ReadIds(values.GetValue(CrossfeedKey)) : null;
                var primaryTanks = Tanks(v, part, cfg.Primary, cfg.PrimaryFlow, crossfeed);
                var secondaryTanks = Tanks(v, part, cfg.Secondary, cfg.SecondaryFlow, crossfeed);
                Totals(primaryTanks, out var primaryAmount, out var primaryMax);
                Totals(secondaryTanks, out var secondaryAmount, out var secondaryMax);
                if (!(primaryMax > 0) || !(secondaryMax > 0))
                    return Title;

                double now = UnityEngine.Time.fixedTime;
                double reserveShare = prefab.showPowerUsageFloatRange
                    ? 1 - ReadFloat(values, nameof(InterstellarResourceConverter.powerUsagePercentage), prefab.powerUsagePercentage) / 100d
                    : 0;
                double primaryEnergy = prefab.primaryConversionCostPower
                    ? EnergyAvailable(v, cfg.PrimaryEnergy, availableResources, reserveShare, now) : 0;
                double secondaryEnergy = prefab.secondaryConversionCostPower
                    ? EnergyAvailable(v, cfg.SecondaryEnergy, availableResources, reserveShare, now) : 0;

                var plan = ConverterStep.Plan(cfg.Pair, percentage, prefab.percentageMinValue, prefab.percentageMaxValue,
                    primaryAmount, primaryMax, secondaryAmount, secondaryMax,
                    prefab.primaryConversionCostPower, prefab.secondaryConversionCostPower,
                    cfg.PrimaryEnergyPerUnit, cfg.SecondaryEnergyPerUnit, primaryEnergy, secondaryEnergy, elapsed_s);
                if (plan.IsEmpty)
                    return Title;

                if (plan.PrimaryToSecondary)
                {
                    Take(primaryTanks, primaryAmount, plan.SourceTaken);
                    Put(secondaryTanks, secondaryAmount, secondaryMax, plan.TargetMade);
                }
                else
                {
                    Take(secondaryTanks, secondaryAmount, plan.SourceTaken);
                    Put(primaryTanks, primaryAmount, primaryMax, plan.TargetMade);
                }

                if (plan.Energy > 0)
                {
                    var energy = plan.PrimaryToSecondary ? cfg.PrimaryEnergy : cfg.SecondaryEnergy;
                    resourceChangeRequest.Add(new KeyValuePair<string, double>(energy, -plan.Energy / elapsed_s));
                    Claim(energy, plan.Energy);
                }
            }
            catch (Exception e)
            {
                // one line per kind of failure (Kerbalism calls this every step for every converter); the first vessel,
                // part and pair it happened on are named
                if (LoggedErrors.Count < 20 && LoggedErrors.Add(e.GetType().Name + e.Message))
                    UnityEngine.Debug.LogError("[IFS] resource converter background step failed (vessel '"
                        + (v != null ? v.vesselName : "?") + "', part " + (part != null ? part.partName : "?") + ", "
                        + (prefab != null ? prefab.primaryResourceNames + " <-> " + prefab.secondaryResourceNames : "?")
                        + "; further failures of this kind are not logged): " + e);
            }
            return Title;
        }

        private static double EnergyAvailable(Vessel v, string resource, Dictionary<string, double> availableResources,
            double reserveShare, double now)
        {
            double stored = availableResources != null && availableResources.TryGetValue(resource, out var a) ? a : 0;
            double capacity = 0;
            if (reserveShare > 0)
                foreach (var p in v.protoVessel.protoPartSnapshots)
                    foreach (var r in p.resources)
                        if (r.flowState && r.resourceName == resource)
                            capacity += r.maxAmount;
            return ConverterStep.EnergyAvailable(stored, capacity, reserveShare, ClaimedSoFar(v.id, now, resource));
        }

        private static bool Holds(ProtoPartSnapshot part, string resource)
        {
            foreach (var r in part.resources)
                if (r.resourceName == resource)
                    return true;
            return false;
        }

        /// <summary>The snapshot tanks of a resource the loaded converter would reach (flow on only).</summary>
        private static List<ProtoPartResourceSnapshot> Tanks(Vessel v, ProtoPartSnapshot own, string resource,
            ResourceFlowMode flow, HashSet<uint> crossfeed)
        {
            var tanks = new List<ProtoPartResourceSnapshot>();
            bool vesselWide = IsVesselWide(flow) || (IsCrossfeedBound(flow) && crossfeed == null);
            foreach (var p in v.protoVessel.protoPartSnapshots)
            {
                if (!vesselWide)
                {
                    if (IsCrossfeedBound(flow))
                    {
                        if (!crossfeed.Contains(p.flightID))
                            continue;
                    }
                    else if (!ReferenceEquals(p, own))
                        continue;
                }
                foreach (var r in p.resources)
                    if (r.flowState && r.resourceName == resource)
                        tanks.Add(r);
            }
            return tanks;
        }

        private static void Totals(List<ProtoPartResourceSnapshot> tanks, out double amount, out double max)
        {
            amount = 0;
            max = 0;
            foreach (var t in tanks)
            {
                amount += Math.Max(0, t.amount);
                max += Math.Max(0, t.maxAmount);
            }
        }

        /// <summary>Takes <paramref name="quantity"/> from the tanks, each in proportion to what it holds.</summary>
        private static void Take(List<ProtoPartResourceSnapshot> tanks, double total, double quantity)
        {
            if (!(total > 0) || !(quantity > 0))
                return;
            double share = Math.Min(1, quantity / total);
            foreach (var t in tanks)
                if (t.amount > 0)
                    t.amount = Math.Max(0, t.amount - t.amount * share);
        }

        /// <summary>Puts <paramref name="quantity"/> into the tanks, each in proportion to its free space.</summary>
        private static void Put(List<ProtoPartResourceSnapshot> tanks, double total, double max, double quantity)
        {
            double space = max - total;
            if (!(space > 0) || !(quantity > 0))
                return;
            double share = Math.Min(1, quantity / space);
            foreach (var t in tanks)
            {
                double free = t.maxAmount - Math.Max(0, t.amount);
                if (free > 0)
                    t.amount = Math.Min(t.maxAmount, Math.Max(0, t.amount) + free * share);
            }
        }

        private static float ReadFloat(ConfigNode values, string key, float fallback) =>
            float.TryParse(values.GetValue(key), NumberStyles.Float, CultureInfo.InvariantCulture, out var f) ? f : fallback;

        private static HashSet<uint> ReadIds(string text)
        {
            if (text == null)
                return null;
            var ids = new HashSet<uint>();
            foreach (var s in text.Split(','))
                if (uint.TryParse(s.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var id))
                    ids.Add(id);
            return ids;
        }
    }

    /// <summary>
    /// One KSP.log line at startup: the IFS DLL loaded is the fork's build with the background converter. Reinstalling
    /// InterstellarFuelSwitch through CKAN puts the stock DLL back; then the line is missing (build.ps1 -Deploy again).
    /// </summary>
    [KSPAddon(KSPAddon.Startup.Instantly, true)]
    class ForkBuildNotice : UnityEngine.MonoBehaviour
    {
        private void Awake()
        {
            UnityEngine.Debug.Log("[IFS] InterstellarFuelSwitch built from the KSPIE fork: the resource converter also runs in Kerbalism's background step");
            Destroy(this);
        }
    }
}
