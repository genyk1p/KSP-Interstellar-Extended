using System;
using System.Collections.Generic;
using System.Linq;
using FNPlugin.Background.Core;
using UnityEngine;

namespace FNPlugin.Background
{
    /// <summary>
    /// The electric power the plant of a LOADED vessel can hold for long, for a new consumer (todo/scoop-tz.md К3 of the main project, Ar2-1): with the
    /// radiators as hot as this load makes them, the consumer's own heat included. What KSPIE shows on a loaded vessel is the power at the radiators' temperature
    /// now — on cold ones two or three times more. The same count as the background step's: the vessel's snapshot, read as an unloaded one.
    /// </summary>
    internal sealed class LongPower
    {
        /// <summary>What the background cannot count this vessel with, by the parts' cfg names; not empty — the vessel's power is not known.</summary>
        public readonly List<string> Blockers = new List<string>();
        /// <summary>No reactor with a generator and no beam receiver.</summary>
        public bool NoPlant { get; private set; }

        private readonly Vessel _vessel;
        private readonly VesselSpec _spec;
        private readonly List<ConsumerDemand> _others;
        private readonly double _receiverMW, _receiverHeatMW;

        public LongPower(Vessel vessel)
        {
            _vessel = vessel;
            var snapshot = vessel.BackupVessel();
            var reading = BackgroundSnapshot.Read(snapshot, PhysicsGlobals.SpaceTemperature);
            var consumers = BackgroundConsumers.Read(vessel, snapshot);
            // «part/module: why» and «part: why» (BackgroundConsumers, BackgroundSnapshot)
            Blockers.AddRange(consumers.Unmodelled.Select(PartOf));
            if (reading.PowerIncomplete)
                Blockers.AddRange(reading.Excluded.Concat(reading.Problems).Select(PartOf));
            if (reading.PowerIncomplete && Blockers.Count == 0) Blockers.Add("?");
            foreach (var line in consumers.Unmodelled.Concat(reading.Excluded).Concat(reading.Problems))
                Debug.Log("[KSPI]: scoop: power of " + vessel.vesselName + ": " + line);

            _spec = reading.Spec;
            var stock = snapshot.protoPartSnapshots.SelectMany(p => p.resources).GroupBy(r => r.resourceName).ToDictionary(g => g.Key, g => g.Sum(r => r.amount));
            reading.BeginStep(stock, 1);
            BackgroundBeams.Prepare();
            foreach (var receiver in reading.Receivers)
            {
                var intake = BackgroundBeams.Receive(receiver);
                if (!receiver.Thermal)
                {
                    _receiverMW += intake.AvailableMW;
                    _receiverHeatMW += intake.ConversionHeatMW;
                }
                else if (receiver.ReactorIndex >= 0)
                    _spec.Reactors[receiver.ReactorIndex].ThermalMW = intake.AvailableMW;
            }
            NoPlant = _spec.Generators.Count == 0 && !(_receiverMW > 0);

            var step = new BackgroundConsumers.StepContext
            {
                Vessel = vessel, Elapsed = 1, Now = Planetarium.GetUniversalTime(),
                Ledger = new ResourceLedger(stock, reading.Capacity)
            };
            foreach (var consumer in consumers.Consumers)
                consumer.Prepare(step);
            _others = consumers.Consumers.Select(c => c.Demand).ToList();
        }

        /// <summary>
        /// MW served now before a consumer of priority 2 and counted by <see cref="MW"/> by itself: the plasma upkeep of the running fusion reactors and the
        /// vessel's other KSPIE consumers put to priority 0 or 1. What else is served there is the charge of the batteries.
        /// </summary>
        public double ServedFirstMW() =>
            _vessel.FindPartModulesImplementing<Reactors.InterstellarReactor>().Where(r => r.IsEnabled)
                .Select(r => new { Upkeep = r.BackgroundUpkeep(), Ratio = r.reactor_power_ratio }).Where(r => r.Upkeep != null && r.Upkeep.HighPriority)
                .Sum(r => r.Upkeep.PowerMW(r.Ratio))
            + _others.Where(o => o.Priority < 2).Sum(o => o.DemandMW);

        /// <summary>The part of a line of the readings: «part/module: why», «part: why».</summary>
        internal static string PartOf(string line)
        {
            var end = line.IndexOfAny(new[] { '/', ':' });
            return end > 0 ? line.Substring(0, end) : line;
        }

        /// <summary>
        /// MW for the new consumer: the most it can take so that the plant gives it for good. <paramref name="chargeMW"/> — what the rest of the vessel takes as
        /// ElectricCharge; <paramref name="heatFraction"/> — the share of its power the consumer gives back as waste heat.
        /// </summary>
        public double MW(double chargeMW, double heatFraction)
        {
            return NoPlant ? 0 : StepPlan.LongSupply(_spec, chargeMW, _others, _receiverMW, _receiverHeatMW, heatFraction);
        }
    }
}
