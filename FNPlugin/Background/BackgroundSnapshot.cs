using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using FNPlugin.Background.Core;
using UnityEngine;

namespace FNPlugin.Background
{
    /// <summary>
    /// Values the KSPIE power modules write into their save node (OnSave, flight only) for the background model,
    /// and the reader that builds a <see cref="VesselSpec"/> from an unloaded vessel's snapshot.
    /// Every value is what the module itself computed while loaded; the reader only checks and combines them.
    ///
    /// A reactor is either run by the model completely, or left completely to its own catch-up on load
    /// (InterstellarReactor.DoPersistentResourceUpdate): a reactor whose power also goes to something the model does
    /// not run (an engine, an MHD generator saved before step Т6-0, a beamed power transmitter saved before step A3) is
    /// left out, so that its fuel is still billed on load. Since step Т6-0 (todo/trials-tz.md) fusion reactors are run
    /// with their plasma upkeep (Core.PlasmaUpkeep) and MHD generators with their own hot bath. When the vessel's power is not known completely (<see cref="VesselReading.PowerIncomplete"/>)
    /// and it has KSPIE consumers, InterstellarBackgroundPower leaves the whole plant to its catch-up
    /// (<see cref="VesselReading.LeaveAllToCatchUp"/>).
    /// </summary>
    public static class BackgroundSnapshot
    {
        /// <summary>Format of the bg* keys; a node written by another version is skipped (its vessel stays on the catch-up).</summary>
        public const string CurrentVersion = "1";
        public const string Version = "bgVersion";

        public const string ReactorMarker = "bgReactor";
        public const string GeneratorMarker = "bgGenerator";
        public const string RadiatorMarker = "bgRadiator";

        public const string Active = "bgActive";
        /// <summary>Writing the module's values failed (the exception is the value): the model does not know what it does.</summary>
        public const string SaveError = "bgSaveError";
        /// <summary>
        /// A reactor that runs but that the model cannot run (no fuel mode; written by builds before step Т6-0 for every
        /// running fusion reactor): its power is unknown. False on a running fusion reactor means this build CAN run it
        /// (Homestead's trials, Т1: the licence is introduced); whether the background runs it now is told by the step
        /// outputs below (they are there only while it does).
        /// </summary>
        public const string PowerUnknown = "bgPowerUnknown";

        public const string ThermalMW = "bgThermalMW";
        public const string ChargedMW = "bgChargedMW";
        public const string HotBathK = "bgHotBathK";
        public const string MinimumThrottle = "bgMinimumThrottle";
        public const string ChargedWasteHeat = "bgChargedWasteHeat";
        public const string OverheatFill = "bgOverheatFill";
        public const string OverheatMultiplier = "bgOverheatMultiplier";
        public const string OverheatExponent = "bgOverheatExponent";
        public const string MinimumOverheat = "bgMinimumOverheat";
        /// <summary>
        /// The fuels of the reactor's mode, in its order: their number, then bgVariant0, bgVariant1, … = "name|fuels|products"
        /// (VariantText): the step chooses among them as the loaded reactor does.
        /// </summary>
        public const string Variants = "bgVariants";
        public const string Variant = "bgVariant";
        // one fuel, saved before 2026-12-25 (the fuel burnt when the vessel was left); read, no longer written
        public const string Fuels = "bgFuels";
        public const string LocalFuels = "bgLocalFuels";
        public const string LocalProducts = "bgLocalProducts";
        public const string Products = "bgProducts";
        /// <summary>
        /// Resources of the reactor's own tanks that poison it, "A;B", and the exponent k: its thermal power is bgThermalMW ×
        /// ((1 − their fill)²)^k (the molten salt reactors: InterstellarFissionMSRGC.MaximumThermalPower). With the resource
        /// bgPoisonStop full the reactor stands.
        /// </summary>
        public const string Poisons = "bgPoisons";
        public const string PoisonExponent = "bgPoisonExponent";
        public const string PoisonStop = "bgPoisonStop";
        /// <summary>
        /// Lithium per MJ of total power for the Kerbalism process that breeds tritium in place of BreedTritium: the step writes its
        /// rate into the part's control resource (BreederResource).
        /// </summary>
        public const string BreederPerMJ = "bgBreederPerMJ";
        public const string BreederResource = "_Lithium6Breeder";
        public const string BreedingInputs = "bgBreedingInputs";
        public const string BreedingOutputs = "bgBreedingOutputs";

        // a fusion reactor's plasma upkeep (Core.PlasmaUpkeep; none without bgUpkeepMW)
        public const string UpkeepMW = "bgUpkeepMW";
        public const string UpkeepExponent = "bgUpkeepExponent";
        public const string UpkeepMinimumShare = "bgUpkeepMinimumShare";
        public const string UpkeepMinimumRatio = "bgUpkeepMinimumRatio";
        public const string UpkeepRatioCap = "bgUpkeepRatioCap";
        public const string UpkeepWasteHeat = "bgUpkeepWasteHeat";
        public const string UpkeepHighPriority = "bgUpkeepHighPriority";

        // What the background step ran a modelled reactor at (written into the reactor's node every step, for Homestead's
        // trials, Т6, and the MCP proto_vessel tool): power ratio of the step (fuel shortage included), thermal and charged
        // MW, plasma upkeep MW, and the time of the step (= InterstellarBackgroundPower's bgLastTime of that step; compare
        // it with the current time: Kerbalism steps an unloaded vessel every few real seconds). Only a reactor the model
        // runs has them: they are removed from every reactor node when a snapshot is read and when the plant is left to
        // its catch-up, and a loaded module's save does not carry them over (CopyBackgroundValues).
        public const string PowerRatioNow = "bgPowerRatio";
        public const string ThermalMWNow = "bgThermalMWNow";
        public const string ChargedMWNow = "bgChargedMWNow";
        public const string UpkeepMWNow = "bgUpkeepMWNow";
        public const string PowerTime = "bgPowerTime";
        private static readonly HashSet<string> StepOutputs = new HashSet<string> { PowerRatioNow, ThermalMWNow, ChargedMWNow, UpkeepMWNow, PowerTime };

        public const string ReactorPart = "bgReactorPart";
        public const string Mode = "bgMode";
        public const string Mhd = "bgMHD";
        public const string LimitedToMinimumThrottle = "bgLimitedToMinimumThrottle";
        public const string MaxEfficiency = "bgMaxEfficiency";
        public const string Share = "bgShare";
        public const string UsesCharged = "bgUsesCharged";

        public const string StefanArea = "bgStefanArea";
        public const string MaxTemperature = "bgMaxTemperature";
        public const string EnvironmentMax = "bgEnvironmentMax";
        public const string ExternalK = "bgExternalK";
        public const string Mass = "bgMass";
        public const string Enabled = "bgEnabled";

        /// <summary>The reactor's own catch-up on load (InterstellarReactor.DoPersistentResourceUpdate) starts from this time.</summary>
        public const string ReactorLastActiveTime = "last_active_time";

        /// <summary>Beamed power transmitter classes (BeamedPowerTransmitter and subclasses): their persistent IsEnabled.
        /// Since step A3 a transmitter with background values is a consumer (BackgroundConsumers).</summary>
        private static readonly HashSet<string> TransmitterModules = new HashSet<string>
            { "BeamedPowerTransmitter", "MicrowavePowerTransmitter", "PhasedArrayTransmitter", "BeamedPowerLaserTransmitter" };

        public static string Number(double value) => value.ToString("R", CultureInfo.InvariantCulture);

        /// <summary>Removes the step outputs (bgPowerRatio…) from a reactor node: the model does not run it (now).</summary>
        public static void ClearStepOutputs(ConfigNode node)
        {
            if (node == null) return;
            foreach (var key in StepOutputs)
                if (node.HasValue(key))
                    node.RemoveValue(key);
        }

        /// <summary>"Resource=unitsPerMJ;Resource=unitsPerMJ" (resource names contain no '=' or ';').</summary>
        public static string FlowList(IEnumerable<KeyValuePair<string, double>> flows)
        {
            var sb = new StringBuilder();
            foreach (var flow in flows)
            {
                if (sb.Length > 0) sb.Append(';');
                sb.Append(flow.Key).Append('=').Append(Number(flow.Value));
            }
            return sb.ToString();
        }

        /// <summary>A fuel variant for the save: "name|fuels|products", a flow of the reactor's own tank (ResourcePerMJ.Own) with "!" before its name.</summary>
        public static string VariantText(FuelVariant variant)
        {
            string List(IEnumerable<ResourcePerMJ> flows) => FlowList(flows.Select(f => new KeyValuePair<string, double>((f.Own ? OwnMark : "") + f.Resource, f.UnitsPerMJ)));
            return variant.Name + "|" + List(variant.Fuels) + "|" + List(variant.Products);
        }

        private const string OwnMark = "!";

        // ---------------------------------------------------------------- writing (part modules, OnSave)

        /// <summary>The bg* values of a module node, kept from OnLoad so that a save before the module ran can rewrite them.</summary>
        public static ConfigNode CopyBackgroundValues(ConfigNode node)
        {
            if (node == null || !node.HasValue(Version)) return null;
            var copy = new ConfigNode();
            foreach (ConfigNode.Value value in node.values)
                if (value.name.StartsWith("bg", StringComparison.Ordinal) && !StepOutputs.Contains(value.name))
                    copy.AddValue(value.name, value.value);
            return copy;
        }

        /// <summary>
        /// Writes the module's background values. Until the module has run in this flight (<paramref name="ready"/>),
        /// its fields may not be set up yet (a generator not yet attached to its reactor): the values loaded with the
        /// vessel are written back instead. An exception must not reach KSP: it would abort saving the whole vessel.
        /// A reactor on a part that was never activated (<paramref name="neverRuns"/>: a nuclear engine not started yet, KSP does not
        /// step its modules) makes nothing on a loaded vessel: it is written as off.
        /// </summary>
        public static void Save(PartModule module, ConfigNode node, bool ready, ConfigNode loaded, Action<ConfigNode> write, ref bool errorLogged,
            bool neverRuns = false)
        {
            try
            {
                // no vessel yet: launching a craft saves its parts while the ship is built, before the vessel exists, and the
                // writers read the vessel. Same as a module that has not run: keep
                // what was loaded, else write nothing — the next save writes the values
                var noVessel = module.vessel == null;
                if (neverRuns && !ready && !noVessel)
                {
                    node.SetValue(Version, CurrentVersion, true);
                    node.SetValue(ReactorMarker, "True", true);
                    node.SetValue(Active, "False", true);
                    node.SetValue(PowerUnknown, "False", true);
                    return;
                }
                if ((!ready || noVessel) && loaded != null)
                {
                    foreach (ConfigNode.Value value in loaded.values)
                        node.SetValue(value.name, value.value, true);
                    return;
                }
                if (noVessel)
                    return;
                node.SetValue(Version, CurrentVersion, true);
                if (node.HasValue(SaveError)) node.RemoveValue(SaveError);
                write(node);
            }
            catch (Exception e)
            {
                node.SetValue(Active, "False", true);
                node.SetValue(SaveError, e.GetType().Name + ": " + e.Message, true);
                if (errorLogged) return;
                errorLogged = true;
                Debug.LogError("[KSPI]: background values not saved for " + module.part?.partInfo?.name + "/" + module.GetType().Name + ": " + e);
            }
        }

        // ---------------------------------------------------------------- reading (background step)

        /// <summary>Result of reading a vessel snapshot.</summary>
        public sealed class VesselReading
        {
            public readonly VesselSpec Spec = new VesselSpec();
            /// <summary>
            /// Per reactor in Spec.Reactors: its module node (catch-up time moved forward; null — a thermal receiver), its part, and
            /// what its step is made of (null — a thermal receiver).
            /// </summary>
            public readonly List<ConfigNode> ReactorNodes = new List<ConfigNode>();
            public readonly List<ProtoPartSnapshot> ReactorParts = new List<ProtoPartSnapshot>();
            public readonly List<ReactorStep> ReactorSteps = new List<ReactorStep>();
            /// <summary>
            /// Stock ModuleGenerator nodes on parts whose KSPIE generator the model runs. FNGenerator switches the part's
            /// stock generator on while it runs (generatorIsActive is saved), and Kerbalism's own background then makes
            /// that generator's config output for free (2000 EC/s on the liquid metal reactor, 7e8 EC/s on a warp core):
            /// the step switches them off; FNGenerator switches them back on after the vessel loads.
            /// </summary>
            public readonly List<ConfigNode> StockGenerators = new List<ConfigNode>();
            /// <summary>
            /// The same on parts whose KSPIE generator has a source that is off (a nuclear engine not started yet: 3 to 60 EC/s of
            /// Kerbalism's from nowhere): off for good, with the plant left to its catch-up too.
            /// </summary>
            public readonly List<ConfigNode> SilentGenerators = new List<ConfigNode>();
            /// <summary>
            /// Capacity of every resource in flow-enabled storage (Kerbalism counts only those), as the snapshot has it now
            /// (<see cref="BeginStep"/>): batteries age, cells and tanks fail while nobody is near.
            /// </summary>
            public readonly Dictionary<string, double> Capacity = new Dictionary<string, double>();
            internal ProtoVessel Snapshot;

            /// <summary>
            /// What changes on the vessel between the steps, read anew: the capacities, and of every reactor the power left by the
            /// poisons in its salt, the fuel it burns now (PlantFuel.Pick) and whether it can run at all (PlantFuel.Begin).
            /// <paramref name="available"/> — the vessel's stock at the start of the step. Returns the fuel some reactor has none of, or null.
            /// </summary>
            public string BeginStep(Dictionary<string, double> available, double elapsed)
            {
                CountCapacity();
                for (var r = 0; r < Spec.Reactors.Count; r++)
                {
                    var step = ReactorSteps[r];
                    if (step == null) continue;
                    var reactor = Spec.Reactors[r];
                    reactor.ThermalMW = step.ThermalMW * step.PoisonFactor(ReactorParts[r]);
                    var part = ReactorParts[r];
                    // the loaded reactor asks for its maximum power, the fuel cheat makes every variant whole: the first one
                    var pick = CheatOptions.InfinitePropellant ? 0
                        : PlantFuel.Pick(step.Variants, fuel => Stock(part, fuel, available), reactor.TotalMW, elapsed);
                    reactor.Fuels.Clear();
                    reactor.Products.Clear();
                    if (pick < 0 || pick >= step.Variants.Count) continue;
                    reactor.Fuels.AddRange(step.Variants[pick].Fuels);
                    reactor.Products.AddRange(step.Variants[pick].Products);
                }
                return PlantFuel.Begin(Spec, (r, fuel) => Stock(ReactorParts[r], fuel, available),
                    r => ReactorSteps[r] != null && ReactorSteps[r].Poisoned(ReactorParts[r]), CheatOptions.InfinitePropellant);
            }

            /// <summary>What there is of a reactor's fuel: in its own tank (closed or not) or on the vessel.</summary>
            public static double Stock(ProtoPartSnapshot part, ResourcePerMJ fuel, Dictionary<string, double> available)
            {
                if (fuel.Own) return part.resources.Where(p => p.resourceName == fuel.Resource).Sum(p => p.amount);
                available.TryGetValue(fuel.Resource, out var amount);
                return amount;
            }

            internal void CountCapacity()
            {
                Capacity.Clear();
                foreach (var part in Snapshot.protoPartSnapshots)
                    foreach (var resource in part.resources)
                        if (resource.flowState)
                        {
                            Capacity.TryGetValue(resource.resourceName, out var capacity);
                            Capacity[resource.resourceName] = capacity + resource.maxAmount;
                        }
            }
            /// <summary>Reactors left to their own catch-up, and why (for the log).</summary>
            public readonly List<string> Excluded = new List<string>();
            /// <summary>
            /// The vessel may get electric power the model does not run: a reactor with a generator left to its catch-up
            /// (an MHD generator saved before step Т6-0, a Kerbalism process), a reactor that runs but cannot be modelled
            /// (no fuel mode; a fusion reactor saved before step Т6-0), a fusion reactor without a generator (its plasma
            /// takes power the model does not bill), an unreadable plasma upkeep, a beamed power receiver the
            /// model does not run (solar thermal, slave or master, saved before step A3), a generator fed by an unknown
            /// source, or a module whose values could not be written or read. With KSPIE consumers on board,
            /// InterstellarBackgroundPower then leaves the whole plant to its catch-up (consumers included).
            /// </summary>
            public bool PowerIncomplete;
            /// <summary>Unreadable values (for the log).</summary>
            public readonly List<string> Problems = new List<string>();
            /// <summary>
            /// Beamed power receivers the model runs (step A3). A thermal mode one is also a fuel-less pseudo-reactor in
            /// Spec.Reactors (ReactorIndex; its ReactorNodes entry is null), so that its generators attach to it.
            /// </summary>
            public readonly List<BackgroundBeams.Receiver> Receivers = new List<BackgroundBeams.Receiver>();

            /// <summary>
            /// Leaves every reactor and receiver to its own catch-up on load, as without the model: the vessel's power
            /// is not known completely and consumers would otherwise run on part of it, or produce on load with power
            /// nobody paid for.
            /// </summary>
            public void LeaveAllToCatchUp(string reason)
            {
                foreach (var part in ReactorParts)
                    Excluded.Add(part.partName + ": " + reason);
                foreach (var node in ReactorNodes)
                    ClearStepOutputs(node);
                Spec.Reactors.Clear();
                Spec.Generators.Clear();
                ReactorNodes.Clear();
                ReactorParts.Clear();
                ReactorSteps.Clear();
                StockGenerators.Clear();
                Receivers.Clear();
            }
        }

        /// <summary>What a reactor's step is made of besides its ReactorSpec: what BeginStep chooses from and counts by.</summary>
        public sealed class ReactorStep
        {
            /// <summary>Thermal power without the poisons, MW.</summary>
            public double ThermalMW;
            public readonly List<FuelVariant> Variants = new List<FuelVariant>();
            public string[] Poisons = new string[0];
            public double PoisonExponent = 1;
            public string PoisonStop;
            /// <summary>Lithium per MJ for Kerbalism's breeding process on the part; 0 — it does not breed.</summary>
            public double BreederPerMJ;

            /// <summary>As InterstellarFissionMSRGC.MaximumThermalPower: ((1 − the fill of the poisons' tanks)²)^k.</summary>
            public double PoisonFactor(ProtoPartSnapshot part)
            {
                if (Poisons.Length == 0 || CheatOptions.UnbreakableJoints) return 1;
                double amount = 0, room = 0;
                foreach (var resource in part.resources)
                    if (Poisons.Contains(resource.resourceName))
                    {
                        amount += resource.amount;
                        room += resource.maxAmount;
                    }
                if (!(room > 0)) return 1;
                var clean = Math.Max(0, 1 - amount / room);
                var factor = Math.Pow(clean * clean, PoisonExponent);
                return double.IsNaN(factor) ? 1 : Math.Min(1, factor);
            }

            /// <summary>The tank that shuts the loaded reactor down when it is full (InterstellarFissionMSRGC.OnFixedUpdate) is full.</summary>
            public bool Poisoned(ProtoPartSnapshot part) =>
                !string.IsNullOrEmpty(PoisonStop) && part.resources.Any(r => r.resourceName == PoisonStop && r.amount >= r.maxAmount);
        }

        private sealed class ReactorEntry
        {
            public ProtoPartSnapshot Part;
            public ConfigNode Node;
            public ReactorSpec Spec;
            public ReactorStep Step;
            public bool HasGenerator;
            public string Exclusion;
            /// <summary>A thermal mode beamed power receiver standing in for a reactor (no fuel, no catch-up time).</summary>
            public BackgroundBeams.Receiver Receiver;
        }

        private static bool TryGet(ConfigNode node, string key, out double value)
        {
            var text = node.GetValue(key);
            return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
                && !double.IsNaN(value) && !double.IsInfinity(value);
        }

        private static double Get(ConfigNode node, string key, double fallback)
        {
            return TryGet(node, key, out var value) ? value : fallback;
        }

        private static bool GetBool(ConfigNode node, string key) => bool.TryParse(node.GetValue(key), out var value) && value;

        /// <summary>A radiator's saved values into the vessel spec; <paramref name="enabled"/> false: it sheds nothing.</summary>
        private static void AddRadiator(VesselReading reading, ConfigNode node, string where, bool enabled)
        {
            if (!TryGet(node, StefanArea, out var area) || !TryGet(node, MaxTemperature, out var maxTemperature) || !TryGet(node, EnvironmentMax, out var environmentMax))
            {
                // a radiator missing from the model makes the plant hotter, never gives free power
                reading.Problems.Add(where + ": missing or unreadable radiator values");
                return;
            }
            reading.Spec.Radiators.Add(new RadiatorSpec
            {
                StefanArea = area,
                MaxTemperatureK = maxTemperature,
                EnvironmentMaxK = environmentMax,
                ExternalK = Get(node, ExternalK, 0),
                Mass = Get(node, Mass, 1),
                Enabled = enabled
            });
        }

        private static List<ResourcePerMJ> ParseFlowList(string text, string where, List<string> problems)
        {
            var list = new List<ResourcePerMJ>();
            if (string.IsNullOrEmpty(text)) return list;
            foreach (var entry in text.Split(';'))
            {
                var pair = entry.Split('=');
                if (pair.Length == 2 && double.TryParse(pair[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var perMJ)
                    && !double.IsNaN(perMJ) && !double.IsInfinity(perMJ) && perMJ >= 0)
                {
                    var own = pair[0].StartsWith(OwnMark, StringComparison.Ordinal);
                    if (perMJ > 0)
                        list.Add(new ResourcePerMJ(own ? pair[0].Substring(OwnMark.Length) : pair[0], perMJ, own));
                }
                else
                    problems.Add(where + ": unreadable entry '" + entry + "'");
            }
            return list;
        }

        private static IEnumerable<ConfigNode> StockGeneratorsOf(ProtoPartSnapshot part) =>
            part.modules.Where(m => m.moduleName == "ModuleGenerator" && m.moduleValues != null).Select(m => m.moduleValues);

        private static string[] Names(string text) => (text ?? "").Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries);

        /// <summary>The fuels of the reactor's mode into <paramref name="step"/>; a node saved before 2026-12-25 has the one it burnt then.</summary>
        private static void ReadVariants(ConfigNode node, ReactorStep step, string where, List<string> problems)
        {
            if (int.TryParse(node.GetValue(Variants), NumberStyles.Integer, CultureInfo.InvariantCulture, out var count))
            {
                for (var i = 0; i < count; i++)
                {
                    var text = (node.GetValue(Variant + i.ToString(CultureInfo.InvariantCulture)) ?? "").Split('|');
                    if (text.Length != 3)
                    {
                        problems.Add(where + ": unreadable fuel " + i);
                        continue;
                    }
                    var variant = new FuelVariant { Name = text[0] };
                    variant.Fuels.AddRange(ParseFlowList(text[1], where, problems));
                    variant.Products.AddRange(ParseFlowList(text[2], where, problems));
                    step.Variants.Add(variant);
                }
                return;
            }
            var only = new FuelVariant();
            only.Fuels.AddRange(ParseFlowList(node.GetValue(Fuels), where, problems));
            only.Products.AddRange(ParseFlowList(node.GetValue(Products), where, problems));
            var ownFuels = Names(node.GetValue(LocalFuels));
            foreach (var fuel in only.Fuels) fuel.Own = ownFuels.Contains(fuel.Resource);
            var ownProducts = Names(node.GetValue(LocalProducts));
            foreach (var product in only.Products) product.Own = ownProducts.Contains(product.Resource);
            step.Variants.Add(only);
        }

        public static VesselReading Read(ProtoVessel protoVessel, double spaceTemperature)
        {
            var reading = new VesselReading { Snapshot = protoVessel };
            reading.CountCapacity();
            reading.Spec.ExternalTemperatureK = spaceTemperature;
            var reactors = new List<ReactorEntry>();
            var reactorByPart = new Dictionary<uint, ReactorEntry>();
            var generators = new List<KeyValuePair<ConfigNode, ProtoPartSnapshot>>();
            // parts whose reactor or receiver is off (or receives no beams): their generators get nothing, nothing to model
            var offSources = new HashSet<uint>();
            var transmitting = false;

            foreach (var part in protoVessel.protoPartSnapshots)
            {
                foreach (var module in part.modules)
                {
                    var node = module.moduleValues;
                    if (node == null) continue;
                    var where = part.partName + "/" + module.moduleName;
                    // a new reading: only the reactors the model runs from now on get step outputs again
                    if (node.HasValue(ReactorMarker))
                        ClearStepOutputs(node);

                    // an active transmitter the model does not run yet (saved before step A3: no transmitter
                    // values) still takes power the model would not bill: its vessel's reactors keep their catch-up
                    if (TransmitterModules.Contains(module.moduleName) && GetBool(node, "IsEnabled")
                        && !(node.GetValue(Version) == CurrentVersion && node.GetValue(BackgroundConsumers.ConsumerMarker) == BackgroundConsumers.TransmitterKind))
                        transmitting = true;
                    // BeamedPowerReceiver and its subclasses (…PowerReceiver, …PowerReceiverDish, …PowerReceiverPanel)
                    // saved before step A3 (no receiver values): the model does not know what it gives
                    if (module.moduleName.Contains("PowerReceiver") && GetBool(node, "receiverIsEnabled")
                        && !(node.GetValue(Version) == CurrentVersion && node.HasValue(BackgroundBeams.ReceiverMarker)))
                        reading.PowerIncomplete = true;

                    if (node.GetValue(Version) != CurrentVersion) continue;
                    // an antimatter tank gives no power and is read by BackgroundContainment: its save error is its own
                    if (node.GetValue(BackgroundConsumers.ConsumerMarker) == BackgroundContainment.Kind) continue;
                    if (node.HasValue(SaveError))
                    {
                        reading.Problems.Add(where + ": its background values were not saved (" + node.GetValue(SaveError) + ")");
                        reading.PowerIncomplete = true;
                        continue;
                    }
                    if (!GetBool(node, Active))
                    {
                        if (node.HasValue(ReactorMarker) && GetBool(node, PowerUnknown))
                        {
                            reading.Excluded.Add(part.partName + ": runs, but the model cannot run it (no fuel mode; a fusion reactor saved before step Т6-0: load the vessel once)");
                            reading.PowerIncomplete = true;
                        }
                        else if (node.HasValue(ReactorMarker) && !node.HasValue(PowerUnknown) && GetBool(node, "IsEnabled"))
                        {
                            // saved by the step A1 build, which wrote no PowerUnknown: a running reactor it could not run
                            reading.Excluded.Add(part.partName + ": runs, saved before the model knew whether it can run it (load the vessel once)");
                            reading.PowerIncomplete = true;
                        }
                        else if (node.HasValue(ReactorMarker) || node.HasValue(BackgroundBeams.ReceiverMarker))
                            offSources.Add(part.flightID);
                        else if (node.HasValue(RadiatorMarker))
                            // cannot radiate (canRadiateHeat false: a beamed power receiver's own radiator, unless the
                            // receiver is on in radiator mode): KSPIE still counts it — the vessel has a radiator, so its
                            // generators run, and its temperature is in their cold bath — but it sheds nothing
                            // (2026-11-04, test_thermal_rx: left out, the model ran the receiver's generator at zero
                            // while the game ran it)
                            AddRadiator(reading, node, where, false);
                        continue;
                    }

                    if (node.HasValue(BackgroundBeams.ReceiverMarker))
                    {
                        // solar thermal input, thermal receiver slaves and masters: not modelled
                        if (!GetBool(node, BackgroundBeams.Modelled))
                        {
                            reading.Excluded.Add(part.partName + ": beamed power receiver the model does not run (solar thermal, slave or master)");
                            reading.PowerIncomplete = true;
                            continue;
                        }
                        var problems = reading.Problems.Count;
                        var receiver = BackgroundBeams.Read(protoVessel.vesselRef, part, node, where, reading.Problems);
                        if (receiver == null)
                        {
                            if (reading.Problems.Count > problems)
                                reading.PowerIncomplete = true; // unreadable
                            else
                                offSources.Add(part.flightID); // not in beamed power mode
                            continue;
                        }
                        if (receiver.BandList.Count == 0)
                            reading.Problems.Add(where + ": no wavelength band saved");
                        if (reading.Problems.Count > problems)
                        {
                            // a band it could not read (or none): the model would give less than the receiver does
                            reading.PowerIncomplete = true;
                            continue;
                        }
                        if (receiver.Thermal && reactorByPart.ContainsKey(part.flightID))
                        {
                            // its pseudo-reactor would share the part with another one (generators attach by part)
                            reading.Problems.Add(where + ": thermal receiver on a part that has a reactor or another thermal receiver");
                            reading.PowerIncomplete = true;
                            continue;
                        }
                        reading.Receivers.Add(receiver);
                        if (!receiver.Thermal) continue;
                        var receiverEntry = new ReactorEntry
                        {
                            Part = part,
                            Node = null,
                            Spec = new ReactorSpec { ThermalMW = 0, ChargedMW = 0, HotBathK = receiver.HotBath, MinimumThrottle = receiver.Minimum, ThrottlesOnOverheat = false },
                            Receiver = receiver
                        };
                        reactors.Add(receiverEntry);
                        reactorByPart[part.flightID] = receiverEntry;
                    }
                    else if (node.HasValue(ReactorMarker))
                    {
                        if (reactorByPart.ContainsKey(part.flightID))
                        {
                            // one reactor per part: generators attach to a reactor by its part
                            reading.Problems.Add(where + ": a second reactor or thermal receiver on the part");
                            reading.PowerIncomplete = true;
                            continue;
                        }
                        if (!TryGet(node, ThermalMW, out var thermal) || !TryGet(node, ChargedMW, out var charged) || !TryGet(node, HotBathK, out var hotBath))
                        {
                            reading.Problems.Add(where + ": missing or unreadable reactor power");
                            reading.PowerIncomplete = true;
                            continue;
                        }
                        var spec = new ReactorSpec
                        {
                            ThermalMW = thermal,
                            ChargedMW = charged,
                            HotBathK = hotBath,
                            MinimumThrottle = Get(node, MinimumThrottle, 0),
                            ChargedProducesWasteHeat = GetBool(node, ChargedWasteHeat),
                            OverheatFill = Get(node, OverheatFill, 0.95),
                            OverheatMultiplier = Get(node, OverheatMultiplier, 10),
                            OverheatExponent = Get(node, OverheatExponent, 2),
                            MinimumOverheat = Get(node, MinimumOverheat, 0.01)
                        };
                        var step = new ReactorStep
                        {
                            ThermalMW = thermal,
                            Poisons = Names(node.GetValue(Poisons)),
                            PoisonExponent = Get(node, PoisonExponent, 1),
                            PoisonStop = node.GetValue(PoisonStop),
                            BreederPerMJ = Math.Max(0, Get(node, BreederPerMJ, 0))
                        };
                        ReadVariants(node, step, where, reading.Problems);
                        spec.BreedingInputs.AddRange(ParseFlowList(node.GetValue(BreedingInputs), where, reading.Problems));
                        spec.BreedingOutputs.AddRange(ParseFlowList(node.GetValue(BreedingOutputs), where, reading.Problems));
                        if (node.HasValue(UpkeepMW))
                        {
                            if (!TryGet(node, UpkeepMW, out var upkeep) || upkeep < 0)
                            {
                                // without its upkeep the model would give the vessel power that feeds the plasma
                                reading.Problems.Add(where + ": missing or unreadable plasma upkeep");
                                reading.PowerIncomplete = true;
                                continue;
                            }
                            spec.Upkeep = new PlasmaUpkeep
                            {
                                FullMW = upkeep,
                                Exponent = Get(node, UpkeepExponent, 1),
                                MinimumShare = Get(node, UpkeepMinimumShare, 0),
                                MinimumRatio = Get(node, UpkeepMinimumRatio, 0),
                                RatioCap = Get(node, UpkeepRatioCap, 1),
                                WasteHeatShare = Get(node, UpkeepWasteHeat, 0),
                                HighPriority = !bool.TryParse(node.GetValue(UpkeepHighPriority), out var highPriority) || highPriority
                            };
                        }

                        var entry = new ReactorEntry
                        {
                            Part = part,
                            Node = node,
                            Spec = spec,
                            Step = step
                        };
                        // a Kerbalism process already burns this fuel mode (InterstellarReactor skips its own catch-up then)
                        var variant = node.GetValue("fuel_mode_variant");
                        if (!string.IsNullOrEmpty(variant) && part.resources.Exists(r => r.resourceName == "_" + variant))
                            entry.Exclusion = "a Kerbalism process runs its fuel";
                        reactors.Add(entry);
                        reactorByPart[part.flightID] = entry;
                    }
                    else if (node.HasValue(GeneratorMarker))
                        generators.Add(new KeyValuePair<ConfigNode, ProtoPartSnapshot>(node, part));
                    else if (node.HasValue(RadiatorMarker))
                        AddRadiator(reading, node, where, GetBool(node, Enabled));
                }
            }

            // Generators: which reactor feeds which; an MHD generator saved before step Т6-0 (no hot bath of its own) leaves
            // its reactor to the catch-up.
            var generatorSpecs = new List<KeyValuePair<ReactorEntry, GeneratorSpec>>();
            var generatorParts = new Dictionary<GeneratorSpec, ProtoPartSnapshot>();
            foreach (var pair in generators)
            {
                var node = pair.Key;
                var where = pair.Value.partName + "/generator";
                if (!uint.TryParse(node.GetValue(ReactorPart), out var reactorPart) || !reactorByPart.TryGetValue(reactorPart, out var reactor))
                {
                    // its reactor or receiver is off: nothing to model; otherwise its power comes from something the
                    // model does not run (an older save of the source, an unknown source)
                    if (!offSources.Contains(reactorPart))
                    {
                        reading.Problems.Add(where + ": fed by part " + node.GetValue(ReactorPart) + ", which the model does not run");
                        reading.PowerIncomplete = true;
                    }
                    else
                        reading.SilentGenerators.AddRange(StockGeneratorsOf(pair.Value));
                    continue;
                }
                var mhdHotBath = 0.0;
                if (GetBool(node, Mhd) && (!TryGet(node, HotBathK, out mhdHotBath) || !(mhdHotBath > 0)))
                {
                    reactor.Exclusion = reactor.Exclusion ?? (node.HasValue(HotBathK)
                        ? "an MHD generator whose plasma temperature could not be read"
                        : "an MHD generator saved before step Т6-0 (load the vessel once)");
                    reactor.HasGenerator = true; // its power reaches the vessel: PowerIncomplete
                    continue;
                }
                if (!TryGet(node, MaxEfficiency, out var efficiency))
                {
                    reading.Problems.Add(where + ": missing or unreadable generator efficiency");
                    reading.PowerIncomplete = true;
                    continue;
                }
                reactor.HasGenerator = true;
                var generatorSpec = new GeneratorSpec
                {
                    Mode = node.GetValue(Mode) == nameof(GeneratorMode.Charged) ? GeneratorMode.Charged : GeneratorMode.Thermal,
                    MaxEfficiency = efficiency,
                    Share = Get(node, Share, 1),
                    UsesChargedPower = GetBool(node, UsesCharged),
                    LimitedToMinimumThrottle = GetBool(node, LimitedToMinimumThrottle),
                    HotBathK = mhdHotBath
                };
                generatorSpecs.Add(new KeyValuePair<ReactorEntry, GeneratorSpec>(reactor, generatorSpec));
                generatorParts[generatorSpec] = pair.Value;
            }

            var index = new Dictionary<ReactorEntry, int>();
            foreach (var reactor in reactors)
            {
                if (reactor.Receiver != null)
                {
                    // a thermal receiver without a generator gives nothing the model uses: left out silently; with a
                    // transmitter saved before step A3 on board, its power counts as unknown like the reactors' below.
                    // Left out, it takes nothing from the transmitters either.
                    if (transmitting && reactor.HasGenerator) reading.PowerIncomplete = true;
                    if (!reactor.HasGenerator || transmitting)
                    {
                        reading.Receivers.Remove(reactor.Receiver);
                        continue;
                    }
                }
                var upkeep = reactor.Spec.Upkeep != null && reactor.Spec.Upkeep.FullMW > 0;
                var exclusion = transmitting ? "a beamed power transmitter is on without background values (load the vessel once)"
                    : reactor.Exclusion ?? (reactor.HasGenerator ? null
                        : upkeep ? "a fusion reactor without a generator (its plasma upkeep takes power the model does not bill)"
                        : "no generator (its power goes elsewhere, e.g. an engine)");
                if (exclusion != null)
                {
                    reading.Excluded.Add(reactor.Part.partName + ": " + exclusion);
                    if (reactor.HasGenerator || transmitting || upkeep)
                        reading.PowerIncomplete = true;
                    continue;
                }
                index[reactor] = reading.Spec.Reactors.Count;
                if (reactor.Receiver != null)
                    reactor.Receiver.ReactorIndex = reading.Spec.Reactors.Count;
                reading.Spec.Reactors.Add(reactor.Spec);
                reading.ReactorNodes.Add(reactor.Node);
                reading.ReactorParts.Add(reactor.Part);
                reading.ReactorSteps.Add(reactor.Step);
            }
            foreach (var pair in generatorSpecs)
            {
                if (!index.TryGetValue(pair.Key, out var reactorIndex)) continue;
                pair.Value.Reactor = reactorIndex;
                reading.Spec.Generators.Add(pair.Value);
                foreach (var stock in StockGeneratorsOf(generatorParts[pair.Value]))
                    if (!reading.StockGenerators.Contains(stock))
                        reading.StockGenerators.Add(stock);
            }

            // BeamedPowerReceiver switches electric (non-thermal) receivers off at a 95 % waste heat bar, which the
            // model does not do: with one on board, the thermal receivers are solved like reactors (the bar is kept
            // below their threshold) instead of with a capped full bar — less power, never the electric receivers'
            // power at a bar where the game cuts it
            foreach (var receiver in reading.Receivers)
                if (!receiver.Thermal)
                {
                    foreach (var reactor in reading.Spec.Reactors)
                        reactor.ThrottlesOnOverheat = true;
                    break;
                }

            return reading;
        }
    }
}
