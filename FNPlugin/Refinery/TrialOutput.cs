using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text;
using UnityEngine;

namespace FNPlugin.Refinery
{
    /// <summary>
    /// What a KSPIE production module put into the vessel's tanks, for Homestead's field trials (todo/trials-tz.md, Т5 б):
    /// units of each resource by process — a refinery activity's class name (AtmosphereProcessor, RegolithProcessor…) or the
    /// factory's (MetallicHydrogenFactory, AntimatterFactory), OrbitScoop — the gas a dish collects while an engine keeps the orbit
    /// (ScoopOrbitKeeping). Only what the tanks accepted counts: a request that stored
    /// less (full tanks, no room on the ledger) counts what it stored.
    /// The counts wait until Homestead takes them (<see cref="Drain"/>, called in Kerbalism's resource step of the vessel):
    /// - a loaded vessel: the module's own counter (InterstellarRefineryController, MetallicHydrogenFactory, AntimatterFactory);
    /// - an unloaded vessel: the value <see cref="Field"/> of the module's node in the snapshot — the background step
    ///   (Background/BackgroundConsumers) adds there what it stored, the module's OnSave writes its counter there, its OnLoad
    ///   reads it back.
    /// Without Homestead nobody takes them: they stay a few numbers per module in the save (a loaded module that made
    /// something stays in the static list of counters until it is destroyed). A module destroyed without OnSave (exploded,
    /// recovered) loses what it stored since the last Drain — a step's worth.
    /// </summary>
    public sealed class TrialOutput
    {
        /// <summary>The snapshot's value: «process/resource=units;…» (units of the resource, invariant culture).</summary>
        public const string Field = "trialOut";

        private sealed class Entry
        {
            public string Process;
            public string Resource;
            public double Units;
        }

        private readonly List<Entry> _entries = new List<Entry>();
        private readonly PartModule _owner;
        private bool _pending;

        // the counters of loaded modules holding something not taken yet (Drain of a loaded vessel looks only here)
        private static readonly List<TrialOutput> Pending = new List<TrialOutput>();
        private static bool _parseWarned;

        /// <param name="owner">The module of a loaded vessel; null — a background step's own counter.</param>
        public TrialOutput(PartModule owner = null)
        {
            _owner = owner;
        }

        public bool IsEmpty => _entries.All(e => !(e.Units > 0));

        /// <summary><paramref name="units"/> of <paramref name="resource"/> stored by <paramref name="process"/>.</summary>
        public void Add(string process, string resource, double units)
        {
            if (!(units > 0) || double.IsInfinity(units) || string.IsNullOrEmpty(process) || string.IsNullOrEmpty(resource))
                return;
            Entry entry = null;
            for (var i = 0; i < _entries.Count; i++)
                if (_entries[i].Process == process && _entries[i].Resource == resource)
                {
                    entry = _entries[i];
                    break;
                }
            if (entry == null)
                _entries.Add(entry = new Entry { Process = process, Resource = resource });
            entry.Units += units;
            if (!_pending && !ReferenceEquals(_owner, null))
            {
                // counters of destroyed modules leave here too, not only in Drain: without a reader nobody drains, and a
                // dead entry would keep its whole vessel in memory
                Pending.RemoveAll(output => output._owner == null);
                _pending = true;
                Pending.Add(this);
            }
        }

        public void Clear()
        {
            foreach (var entry in _entries)
                entry.Units = 0;
        }

        /// <summary>Gives every count to <paramref name="sink"/> (process, resource, units) and clears them.</summary>
        public void TakeAll(Action<string, string, double> sink)
        {
            foreach (var entry in _entries)
            {
                if (!(entry.Units > 0)) continue;
                var units = entry.Units;
                entry.Units = 0;
                sink(entry.Process, entry.Resource, units);
            }
        }

        /// <summary>«process/resource=units;…»; empty when there is nothing.</summary>
        public string Format()
        {
            var text = new StringBuilder();
            foreach (var entry in _entries)
            {
                if (!(entry.Units > 0)) continue;
                if (text.Length > 0) text.Append(';');
                text.Append(entry.Process).Append('/').Append(entry.Resource).Append('=')
                    .Append(entry.Units.ToString("R", CultureInfo.InvariantCulture));
            }
            return text.ToString();
        }

        /// <summary>Adds the counts of a <see cref="Field"/> value; an unreadable entry is skipped (a line in KSP.log once).</summary>
        public void AddText(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            foreach (var item in text.Split(';'))
            {
                var slash = item.IndexOf('/');
                var equals = item.LastIndexOf('=');
                if (slash > 0 && equals > slash + 1
                    && double.TryParse(item.Substring(equals + 1), NumberStyles.Float, CultureInfo.InvariantCulture, out var units))
                    Add(item.Substring(0, slash), item.Substring(slash + 1, equals - slash - 1), units);
                else if (item.Length > 0 && !_parseWarned)
                {
                    _parseWarned = true;
                    Debug.LogWarning("[KSPI]: trial output: unreadable entry '" + item + "' of " + Field + " skipped");
                }
            }
        }

        /// <summary>The module's OnLoad: its counter is what the node holds.</summary>
        public void Load(ConfigNode node)
        {
            Clear();
            AddText(node?.GetValue(Field));
        }

        /// <summary>The module's OnSave: the node holds its counter (no value when there is nothing).</summary>
        public void Save(ConfigNode node)
        {
            if (node == null) return;
            var text = Format();
            if (text.Length > 0)
                node.SetValue(Field, text, true);
            else if (node.HasValue(Field))
                node.RemoveValue(Field);
        }

        /// <summary>A background step stored <paramref name="step"/>: added to what the snapshot's node holds.</summary>
        public static void AddToNode(ConfigNode node, TrialOutput step)
        {
            if (node == null || step == null || step.IsEmpty) return;
            var total = new TrialOutput();
            total.AddText(node.GetValue(Field));
            foreach (var entry in step._entries)
                total.Add(entry.Process, entry.Resource, entry.Units);
            total.Save(node);
        }

        // ---------------------------------------------------------------- Homestead's entry points (by reflection, by name)

        /// <summary>Modules that keep a counter (snapshot nodes of an unloaded vessel are looked for in these only).</summary>
        private static readonly HashSet<string> Modules = new HashSet<string>
        {
            "InterstellarRefineryController", "NuclearRefineryController", "MetallicHydrogenFactory", "AntimatterFactory", nameof(ScoopOrbitKeeping)
        };

        private static HashSet<string> _processes;

        /// <summary>
        /// Takes everything the KSPIE modules of <paramref name="vessel"/> stored since the last call and gives it to
        /// <paramref name="sink"/> (process, resource, units). A loaded vessel — its modules' counters; an unloaded one —
        /// the <see cref="Field"/> values of its snapshot. Homestead calls it in Kerbalism's resource step of the vessel.
        /// </summary>
        public static void Drain(Vessel vessel, Action<string, string, double> sink)
        {
            if (vessel == null || sink == null) return;
            if (vessel.loaded)
            {
                for (var i = Pending.Count - 1; i >= 0; i--)
                {
                    var output = Pending[i];
                    if (output._owner == null)   // destroyed (vessel unloaded: its OnSave wrote the counts into the snapshot)
                    {
                        output._pending = false;
                        Pending.RemoveAt(i);
                        continue;
                    }
                    if (output._owner.vessel != vessel) continue;
                    output._pending = false;
                    Pending.RemoveAt(i);
                    output.TakeAll(sink);
                }
                return;
            }
            var snapshot = vessel.protoVessel;
            if (snapshot == null) return;
            foreach (var part in snapshot.protoPartSnapshots)
                foreach (var module in part.modules)
                {
                    if (!Modules.Contains(module.moduleName)) continue;
                    var node = module.moduleValues;
                    var text = node?.GetValue(Field);
                    if (string.IsNullOrEmpty(text)) continue;
                    node.RemoveValue(Field);
                    var counts = new TrialOutput();
                    counts.AddText(text);
                    counts.TakeAll(sink);
                }
        }

        /// <summary>Factory modules whose output counts under their own module name (loaded and in the background).</summary>
        public static readonly HashSet<string> Factories = new HashSet<string> { "MetallicHydrogenFactory", "AntimatterFactory" };

        /// <summary>
        /// RefineryActivity classes whose output does not go through RefineryResources (not counted): the antimatter
        /// generator (counted as AntimatterFactory), the resource generator (the part directly). The spent fuel reprocessor counts by
        /// itself what the reactors lost of their actinides (NuclearFuelReprocessor.UpdateFrame).
        /// </summary>
        private static readonly HashSet<string> NotCounted = new HashSet<string>
        {
            nameof(AntimatterGenerator), nameof(FNResourceGenerator)
        };

        /// <summary>Whether the counters count this process: a refinery activity's class or a factory.</summary>
        public static bool Counts(string process)
        {
            if (_processes == null)
            {
                var names = new HashSet<string>(Factories) { ScoopOrbitKeeping.TrialProcess };
                Type[] types;
                try
                {
                    types = typeof(RefineryActivity).Assembly.GetTypes();
                }
                catch (ReflectionTypeLoadException e)
                {
                    Debug.LogWarning("[KSPI]: trial output: not every type of the assembly loaded, the activities counted may be incomplete: " + e.Message);
                    types = e.Types.Where(t => t != null).ToArray();
                }
                foreach (var type in types)
                    if (!type.IsAbstract && typeof(RefineryActivity).IsAssignableFrom(type) && !NotCounted.Contains(type.Name))
                        names.Add(type.Name);
                _processes = names;
            }
            return !string.IsNullOrEmpty(process) && _processes.Contains(process);
        }
    }
}
