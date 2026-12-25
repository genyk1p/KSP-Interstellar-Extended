using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using FNPlugin.Background.Core;
using FNPlugin.Propulsion;
using FNPlugin.Refinery;
using FNPlugin.Refinery.Core;
using UnityEngine;

namespace FNPlugin.Background
{
    /// <summary>
    /// ScoopOrbitKeeping on an unloaded vessel (todo/scoop-tz.md К4 of the main project; rules СГ7): the record of its trial, run by the same rules as the loaded
    /// module (Core/ScoopRules) on the step's ledger. Its power is a demand of the plant, with the engines' heat; the hours go into the engines' failure nodes.
    /// Everything it decides is written into the module's node at Commit: the state, the reason, the average, the gas for the field trials; a stop sends a letter.
    /// A mode the model cannot run any more is stopped with the reason, not left «on» in the save (<see cref="StopAll"/>).
    /// </summary>
    internal sealed class ScoopConsumer : BackgroundConsumers.Consumer
    {
        private Vessel _vessel;
        private ProtoVessel _snapshot;
        private ScoopNumbers _n;
        private Dictionary<string, double> _net, _propellant;
        private double _fullMW, _engineMW, _heatShare;
        private readonly List<ScoopTank> _tanks = new List<ScoopTank>();
        private ScoopStep _step;
        private ScoopAverage _average, _averageAfter;
        private double _share;
        private string _stop;
        private readonly TrialOutput _stored = new TrialOutput();
        private bool _first = true;
        private bool _off;

        private ScoopState State => Enum.TryParse(Node.GetValue(nameof(ScoopOrbitKeeping.scoopState)), out ScoopState state) ? state : ScoopState.Off;

        /// <summary>Adds the mode to the reading if it is on; a record that does not read stops it.</summary>
        public static void Read(Vessel vessel, ProtoVessel snapshot, ConfigNode node, string where, BackgroundConsumers.ConsumerReading reading)
        {
            if (!BackgroundConsumers.GetBool(node, nameof(ScoopOrbitKeeping.scoopKeeping))) return;
            var numbers = ScoopConfig.Numbers;
            if (numbers == null || !ScoopParameters.Honest)
            {
                Stop(vessel, node, ScoopTexts.L(numbers == null ? "Stop_Error" : "Stop_Setting"));
                return;
            }
            try
            {
                var consumer = new ScoopConsumer
                {
                    Name = where, Node = node, _vessel = vessel, _snapshot = snapshot, _n = numbers,
                    _propellant = ScoopRules.Read(node.GetValue(nameof(ScoopOrbitKeeping.scoopPropellant))),
                    _engineMW = Number(node, nameof(ScoopOrbitKeeping.scoopEngineMW)), _heatShare = Number(node, nameof(ScoopOrbitKeeping.scoopHeatShare))
                };
                consumer._net = ScoopRules.Net(ScoopRules.Read(node.GetValue(nameof(ScoopOrbitKeeping.scoopGas))), consumer._propellant);
                consumer._fullMW = consumer._engineMW + Number(node, nameof(ScoopOrbitKeeping.scoopLiquefyMW));
                if (!(consumer._fullMW > 0)) throw new FormatException("no power in the record");
                consumer.Demand.Priority = BackgroundConsumers.TryGet(node, BackgroundConsumers.Priority, out var priority) ? (int)priority : 4;
                consumer.Demand.WasteHeatFraction = consumer._heatShare * consumer._engineMW / consumer._fullMW;
                reading.Consumers.Add(consumer);
            }
            catch (FormatException e)
            {
                Debug.LogError("[KSPI]: scoop of " + vessel.vesselName + " (unloaded): its record does not read: " + e.Message);
                Stop(vessel, node, ScoopTexts.L("Stop_Error"));
            }
        }

        private static double Number(ConfigNode node, string key) =>
            BackgroundConsumers.TryGet(node, key, out var value) && value >= 0 ? value : throw new FormatException(key + " = " + node.GetValue(key));

        public override void Prepare(BackgroundConsumers.StepContext step)
        {
            _stop = null;
            _share = 0;
            _stored.Clear();
            _tanks.Clear();
            Demand.DemandMW = 0;
            _step = default;
            _off = State == ScoopState.Off;
            if (_off) return;   // stopped by a step of this run: the consumer stays in the run's reading, the vessel is not read again
            // the engines may have been broken, repaired or serviced since the last step
            foreach (var engine in Parts(nameof(ScoopOrbitKeeping.scoopEngines)))
                if (RailsWear.AddToSnapshot(engine, 0)?.Broken == true)
                    _stop = ScoopTexts.L("Stop_EngineBroken", ScoopTexts.Inner(engine.partInfo.title));
            foreach (var flow in _net)
            {
                if (flow.Value == 0) continue;
                var density = Density(flow.Key);
                _tanks.Add(new ScoopTank
                {
                    Resource = flow.Key, NetT = flow.Value, AmountT = step.Ledger.Amount(flow.Key) * density, CapacityT = step.Ledger.Capacity(flow.Key) * density
                });
            }
            if (_stop != null) return;
            _step = ScoopRules.Before(State, _tanks, step.Elapsed, false, _n);
            if (_step.Stop != null)
                _stop = ScoopTexts.L("Stop_" + _step.Stop, Gases(), string.Join(", ", _propellant.Keys.Select(r => ScoopTexts.Gas(r)).ToArray()));
            Demand.DemandMW = _fullMW * _step.Work;
        }

        public override void Run(BackgroundConsumers.StepContext step, ResourceLedger ledger, double receivedMW)
        {
            _averageAfter = _average;
            if (_off || _stop != null || _step.State != ScoopState.Working) return;
            var power = Demand.DemandMW > 0 ? Math.Min(1, receivedMW / Demand.DemandMW) : 1;
            _share = _step.Work * power;
            foreach (var tank in _tanks)
            {
                var density = Density(tank.Resource);
                if (!(density > 0)) continue;
                var moved = tank.NetT * step.Elapsed * _share / density;
                if (moved < 0) ledger.Take(tank.Resource, -moved);
                else _stored.Add(ScoopOrbitKeeping.TrialProcess, tank.Resource, ledger.Store(tank.Resource, moved));
            }
            // the first step after an unloading is not judged: ElectricDemand asks for the whole battery first
            if (!_first && !_averageAfter.Add(step.Elapsed * _step.Work, power, _n))
                _stop = ScoopTexts.L("Stop_" + ScoopRules.StopNoPower, ScoopTexts.Short(_fullMW));
        }

        public override void Commit(BackgroundConsumers.StepContext step, string nowText)
        {
            _first = false;
            _average = _averageAfter;
            Resend(_vessel, Node);
            if (_off) return;
            TrialOutput.AddToNode(Node, _stored);
            ProtoPartSnapshot weakest = null;
            var least = new RailsWear.Life();
            foreach (var engine in Parts(nameof(ScoopOrbitKeeping.scoopEngines)))
            {
                var life = RailsWear.AddToSnapshot(engine, step.Elapsed * _share);
                if (life == null) continue;
                if (life.Value.Broken) _stop = _stop ?? ScoopTexts.L("Stop_EngineBroken", ScoopTexts.Inner(engine.partInfo.title));
                else if (life.Value.FailsAt > 0 && (weakest == null || life.Value.FailsAt - life.Value.Worked < least.FailsAt - least.Worked))
                {
                    weakest = engine;
                    least = life.Value;
                }
            }
            if (weakest != null) Warn(weakest, least);
            if (_stop != null)
            {
                Stop(_vessel, Node, _stop);
                return;
            }
            if (_step.State == State) return;
            Debug.Log("[KSPI]: scoop of " + _vessel.vesselName + " (unloaded): " + State + " -> " + _step.State);
            Node.SetValue(nameof(ScoopOrbitKeeping.scoopState), _step.State.ToString(), true);
        }

        /// <summary>Told once, by the engine that has the least left: the mark is one for all of them.</summary>
        private void Warn(ProtoPartSnapshot engine, RailsWear.Life life)
        {
            var left = life.FailsAt - life.Worked;
            var warned = BackgroundConsumers.GetBool(Node, nameof(ScoopOrbitKeeping.scoopWarned));
            if (left > _n.WarnDays * _n.DayS == !warned) return;
            Node.SetValue(nameof(ScoopOrbitKeeping.scoopWarned), (!warned).ToString(), true);
            if (!warned)
                Say(_vessel, Node, ScoopTexts.L("EngineSoon", ScoopTexts.Inner(engine.partInfo.title), ScoopTexts.N(Math.Max(1, Math.Round(left / _n.DayS)))));
        }

        private IEnumerable<ProtoPartSnapshot> Parts(string key)
        {
            var ids = ScoopOrbitKeeping.Ids(Node.GetValue(key));
            return _snapshot.protoPartSnapshots.Where(p => ids.ContainsKey(p.flightID));
        }

        private string Gases() => string.Join(" " + ScoopTexts.L("Or") + " ",
            _net.Where(f => f.Value > 0).OrderByDescending(f => f.Value).Take(2).Select(f => ScoopTexts.Gas(f.Key, true)).ToArray());

        private static double Density(string resource) => PartResourceLibrary.Instance.GetDefinition(resource)?.density ?? 0;

        // ---------------------------------------------------------------- stopping

        /// <summary>
        /// The modes of a vessel the background cannot count any more (its plant left to the catch-up on load, the step failing again and again) are stopped:
        /// «on» in a save where nothing runs them is worse than stopped. <paramref name="reason"/> — for the player.
        /// </summary>
        public static void StopAll(Vessel vessel, ProtoVessel snapshot, string reason)
        {
            foreach (var part in snapshot.protoPartSnapshots)
                foreach (var module in part.modules)
                    if (module.moduleName == nameof(ScoopOrbitKeeping) && module.moduleValues != null
                        && BackgroundConsumers.GetBool(module.moduleValues, nameof(ScoopOrbitKeeping.scoopKeeping)))
                        Stop(vessel, module.moduleValues, reason);
        }

        private static void Stop(Vessel vessel, ConfigNode node, string reason)
        {
            node.SetValue(nameof(ScoopOrbitKeeping.scoopState), nameof(ScoopState.Off), true);
            node.SetValue(nameof(ScoopOrbitKeeping.scoopKeeping), "False", true);
            node.SetValue(nameof(ScoopOrbitKeeping.scoopStopReason), reason, true);
            node.SetValue(nameof(ScoopOrbitKeeping.scoopRefused), "False", true);   // it worked and stopped: not a trial refused
            Say(vessel, node, ScoopTexts.L("Stopped", reason));
        }

        private static void Say(Vessel vessel, ConfigNode node, string text)
        {
            Debug.Log("[KSPI]: scoop of " + vessel.vesselName + " (unloaded): " + text);
            ScreenMessages.PostScreenMessage(vessel.vesselName + ": " + text, 15, ScreenMessageStyle.UPPER_CENTER);
            if (!ScoopTexts.Letter(vessel.vesselName, text))
                node.SetValue(nameof(ScoopOrbitKeeping.scoopLetter), text, true);   // sent by a next step or on load
        }

        private static void Resend(Vessel vessel, ConfigNode node)
        {
            var letter = node.GetValue(nameof(ScoopOrbitKeeping.scoopLetter));
            if (!string.IsNullOrEmpty(letter) && ScoopTexts.Letter(vessel.vesselName, letter))
                node.SetValue(nameof(ScoopOrbitKeeping.scoopLetter), "", true);
        }
    }
}
