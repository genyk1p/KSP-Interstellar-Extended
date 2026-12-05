using System;
using System.Collections.Generic;

namespace InterstellarFuelSwitch.Background
{
    /// <summary>
    /// The converters of one vessel step on a loaded vessel (ConverterLoaded): Kerbalism hands every module the amounts
    /// of the step's start and applies all requests together at its Sync, clamping each resource on its own. The tally
    /// keeps what the converters of the step already took, made and spent, so the next one plans from the amounts after
    /// them: two converters of one pair do not convert past the share, the target made never exceeds the room left (a
    /// clamped production would lose the mass already taken from the source), and the energy spent never exceeds the
    /// stored charge of the step's start. A new vessel or physics tick starts a new tally.
    /// References no KSP assembly (tested in Background.Tests).
    /// </summary>
    public sealed class StepTally
    {
        public sealed class Stock
        {
            public double Amount;
            public double Max;
        }

        private object _owner;
        private double _time = double.NaN;
        private readonly Dictionary<string, Stock> _stocks = new Dictionary<string, Stock>();
        private readonly Dictionary<string, double> _claimed = new Dictionary<string, double>();

        /// <summary>Starts a new tally unless this is the same vessel (owner) at the same physics time.</summary>
        public void Begin(object owner, double time)
        {
            if (Equals(owner, _owner) && time == _time)
                return;
            _owner = owner;
            _time = time;
            _stocks.Clear();
            _claimed.Clear();
        }

        /// <summary>The resource's stock in this step: read once (<paramref name="read"/>), then as the converters left it.</summary>
        public Stock StockOf(string resource, Func<string, Stock> read)
        {
            if (_stocks.TryGetValue(resource, out var s))
                return s;
            s = read(resource) ?? new Stock();
            _stocks[resource] = s;
            return s;
        }

        /// <summary>Energy of <paramref name="resource"/> the converters of this step have spent.</summary>
        public double Claimed(string resource) => _claimed.TryGetValue(resource, out var c) ? c : 0;

        /// <summary>A converter's plan: the source's stock loses what it takes, the target's gains what it makes, the energy is claimed.</summary>
        public void Apply(ConverterPlan plan, Stock source, Stock target, string energy)
        {
            if (plan.IsEmpty)
                return;
            source.Amount = Math.Max(0, source.Amount - plan.SourceTaken);
            target.Amount = Math.Min(target.Max, target.Amount + plan.TargetMade);
            if (plan.Energy > 0 && energy != null)
                _claimed[energy] = Claimed(energy) + plan.Energy;
        }
    }
}
