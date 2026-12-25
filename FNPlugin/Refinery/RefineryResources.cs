using System;
using System.Collections.Generic;
using System.Linq;
using FNPlugin.Background.Core;
using FNPlugin.Extensions;

namespace FNPlugin.Refinery
{
    /// <summary>
    /// Where a refinery activity reads and moves resources. On a loaded vessel (<see cref="PartRefineryResources"/>)
    /// these are exactly the calls the activities always made on their part. On an unloaded vessel, in Kerbalism's
    /// background step (<see cref="LedgerRefineryResources"/>), they read and change the step's
    /// <see cref="ResourceLedger"/>, so the same activity code runs the refinery in the background
    /// (todo/kspie-rails-warp.md, step A2).
    /// One reach for all the processes: the whole vessel's open tanks, whatever flow mode a call names. Upstream counted a resource in
    /// one set of tanks (locked ones, those behind a decoupler) and moved it in another: the feed was spent on a product that was
    /// lost, or a process of two feeds took one of them alone.
    /// </summary>
    public abstract class RefineryResources
    {
        /// <summary>The vessel the refinery is on (loaded or not).</summary>
        public abstract Vessel Vessel { get; }

        /// <summary>
        /// Field trials (todo/trials-tz.md, Т5 б): what a request stored (a negative demand, what the tanks or the ledger
        /// accepted) is counted here under <see cref="Process"/> — the controller's counter on a loaded vessel, the
        /// background step's own on an unloaded one. Null — not counted.
        /// </summary>
        public TrialOutput Trial;
        /// <summary>The activity's class name (RefineryActivity.Initialize).</summary>
        public string Process;

        public abstract IEnumerable<PartResource> GetConnectedResources(string resourceName);

        // KSP convention: demand < 0 stores, the result is minus what was stored
        public double RequestResource(string resourceName, double demand) => Counted(resourceName, Request(resourceName, demand));

        public double RequestResource(string resourceName, double demand, ResourceFlowMode flowMode) => RequestResource(resourceName, demand);

        public double RequestResource(int resourceId, double demand, ResourceFlowMode flowMode)
        {
            var result = Request(resourceId, demand);
            if (result < 0 && Trial != null)
                Trial.Add(Process, PartResourceLibrary.Instance.GetDefinition(resourceId)?.name, -result);
            return result;
        }

        private double Counted(string resourceName, double result)
        {
            if (result < 0 && Trial != null)
                Trial.Add(Process, resourceName, -result);
            return result;
        }

        protected abstract double Request(string resourceName, double demand);

        protected abstract double Request(int resourceId, double demand);

        public void GetResourceMass(PartResourceDefinition definition, out double spareRoomMass, out double maximumMass)
        {
            Totals(definition?.name, out var amount, out var maxAmount);
            var density = definition != null ? (double)(decimal)definition.density : 0;
            maximumMass = maxAmount * density;
            spareRoomMass = Math.Max(0, maxAmount - amount) * density;
        }

        public double GetResourceSpareCapacity(string resourceName)
        {
            Totals(resourceName, out var amount, out var maxAmount);
            return Math.Max(0, maxAmount - amount);
        }

        public double GetResourceSpareCapacity(PartResourceDefinition definition) => GetResourceSpareCapacity(definition?.name);

        public double GetResourceSpareCapacity(PartResourceDefinition definition, ResourceFlowMode flowMode) => GetResourceSpareCapacity(definition?.name);

        public double GetResourceAvailable(string resourceName)
        {
            Totals(resourceName, out var amount, out _);
            return amount;
        }

        public double GetResourceAvailable(PartResourceDefinition definition) => GetResourceAvailable(definition?.name);

        public double GetResourceAvailable(PartResourceDefinition definition, ResourceFlowMode flowMode) => GetResourceAvailable(definition?.name);

        public double GetResourceAvailable(string resourceName, ResourceFlowMode flowMode) => GetResourceAvailable(resourceName);

        private void Totals(string resourceName, out double amount, out double maxAmount)
        {
            amount = maxAmount = 0;
            if (string.IsNullOrEmpty(resourceName)) return;
            foreach (var resource in GetConnectedResources(resourceName))
            {
                amount += resource.amount;
                maxAmount += resource.maxAmount;
            }
        }
    }

    /// <summary>The refinery's vessel, loaded: the open tanks of all its parts.</summary>
    public sealed class PartRefineryResources : RefineryResources
    {
        private readonly Part _part;

        public PartRefineryResources(Part part)
        {
            _part = part;
        }

        public override Vessel Vessel => _part.vessel;

        public override IEnumerable<PartResource> GetConnectedResources(string resourceName) =>
            _part.vessel == null ? Enumerable.Empty<PartResource>() : _part.GetConnectedResources(resourceName).Where(r => r.flowState);

        protected override double Request(string resourceName, double demand) => _part.RequestResource(resourceName, demand, ResourceFlowMode.ALL_VESSEL);

        protected override double Request(int resourceId, double demand) => _part.RequestResource(resourceId, demand, ResourceFlowMode.ALL_VESSEL);
    }

    /// <summary>
    /// An unloaded vessel in Kerbalism's background step: the whole vessel's stock as one store per resource, read and
    /// changed through the step's ledger.
    /// </summary>
    public sealed class LedgerRefineryResources : RefineryResources
    {
        private readonly Vessel _vessel;
        private ResourceLedger _ledger = new ResourceLedger(null, null);

        public LedgerRefineryResources(Vessel vessel)
        {
            _vessel = vessel;
        }

        /// <summary>The ledger of the step being run (a new one every step).</summary>
        public ResourceLedger Ledger
        {
            get => _ledger;
            set => _ledger = value ?? new ResourceLedger(null, null);
        }

        public override Vessel Vessel => _vessel;

        public override IEnumerable<PartResource> GetConnectedResources(string resourceName)
        {
            var capacity = _ledger.Capacity(resourceName);
            if (capacity <= 0)
                yield break;
            // a stand-in store (PartResource needs no part for its fields); _flowState directly: the property's
            // setter fires a game event
            yield return new PartResource((Part)null)
            {
                resourceName = resourceName,
                amount = _ledger.Amount(resourceName),
                maxAmount = capacity,
                _flowState = true
            };
        }

        protected override double Request(string resourceName, double demand) => _ledger.Request(resourceName, demand);

        protected override double Request(int resourceId, double demand) =>
            _ledger.Request(PartResourceLibrary.Instance.GetDefinition(resourceId)?.name, demand);
    }
}
