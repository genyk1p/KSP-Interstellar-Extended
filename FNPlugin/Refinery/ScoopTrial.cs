using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using FNPlugin.Background;
using FNPlugin.Powermanagement;
using FNPlugin.Propulsion;
using FNPlugin.Refinery.Activity;
using FNPlugin.Refinery.Core;
using FNPlugin.Resources;
using KSP.UI.Screens;
using UnityEngine;

namespace FNPlugin.Refinery
{
    /// <summary>
    /// The trial of ScoopOrbitKeeping on the live ship, 10–15 seconds at ×1 (todo/scoop-tz.md К3 of the main project; rules СГ6). First, if the engine's tank is empty, the
    /// dish collects its propellant (no thrust yet). Then the engines are brought by their own independent throttle to the thrust the gas pushes back with at the periapsis,
    /// and held; every physics step the ship loses exactly the speed the engines gave it, so the orbit does not move whether the trial succeeds or breaks off. What
    /// the engines take in the second half is the record.
    /// Power: an engine with a gear (VASIMR, the wakefield one) asks for everything the plant shows, and the plant shows two or three times more than it holds
    /// for long while its radiators are cold. So the dish asks before the engines (priority 2) for its liquefaction and for all that is above
    /// 90 % of the plant's long power (Background/LongPower); the engine finds its gear with the rest.
    /// </summary>
    internal sealed class ScoopTrial
    {
        /// <summary>Something that has to be put right first: a few words for the part's menu and the whole sentence.</summary>
        public struct Obstacle
        {
            public string Short, Long;
        }

        private sealed class Engine
        {
            public Part Part;
            public ModuleEngines Stock;
            public ElectricEngineControllerFX Controller;
            public bool WasIndependent;
            public float WasPercent;
            public string Propellant => Controller.CurrentPropellant.PropellantName;
            /// <summary>The thrust limit of the part's cfg, kN: in flight the controller changes maxThrust every frame.</summary>
            public double RatedKN => Part.partInfo.partPrefab.FindModuleImplementing<ModuleEngines>().maxThrust;
        }

        /// <summary>The dish and SAS hold the prograde to a degree; more than this is another direction.</summary>
        /// <summary>m/s taken back before the jet is judged.</summary>
        private const double JetCheckMS = 0.3;
        /// <summary>In scoopTrialEngines: «power:4», the dish's own priority before the trial.</summary>
        public const string PriorityMark = "power";
        private const double AngleLimit = 2;
        /// <summary>rad/s, 0.2 degrees, over the turn of the orbit itself: a ship still swinging to its heading would leave it during the trial, and the engine would be blamed.</summary>
        private const double TurnLimit = 0.0035;
        /// <summary>Physics steps between two changes of the throttle: the controller reads the throttle a step later, the thrust comes a step after.</summary>
        private const int Settle = 4;
        private const int PowerEvery = 25;
        /// <summary>The priority the dish asks for power with during the trial: before the engines (3).</summary>
        private const int TrialPriority = 2;

        // the record, filled by a successful trial: by the average over a turn
        public Dictionary<string, double> Gas = new Dictionary<string, double>(), Propellant = new Dictionary<string, double>();
        public double EngineMW, LiquefyMW, HeatShare;
        public ScoopPass Pass;
        public List<Part> Dishes, Engines;
        /// <summary>The plant holds the load, but not with the reserve.</summary>
        public bool NoReserve;
        public string Log = "";

        private readonly ScoopOrbitKeeping _keeper;
        private readonly InterstellarPowerSupply _power;
        private readonly Vessel _vessel;
        private readonly ScoopNumbers _n = ScoopConfig.Numbers;
        private List<Engine> _engines;
        private double _energy;             // of the orbit, J/kg, when the engines were lit
        private Vector3d _takenBack;        // what the engines gave the ship, by their word
        private LongPower _plant;
        private float _priority;
        private int _parts, _frames, _atFull;
        private bool _burning;
        private double _time;
        private double _force;                                   // to hold, kN
        private readonly Dictionary<string, double> _need = new Dictionary<string, double>();   // propellant in the tank before the burn, t
        private ThrottleSearch _search;
        private double _longMW, _chargeMW;
        private double _lastThrust;
        // sums over the second half
        private double _seconds, _sumThrust, _sumEngineMW, _sumHeatMW, _sumLiquefied, _sumJetMW;
        private readonly Dictionary<string, double> _sumPropellant = new Dictionary<string, double>();

        public ScoopTrial(ScoopOrbitKeeping keeper, InterstellarPowerSupply power)
        {
            _keeper = keeper;
            _power = power;
            _vessel = keeper.vessel;
        }

        public double SecondsLeft => _burning ? Math.Max(0, _n.TestS - _time) : _n.TestS + Math.Max(0, _n.FillS - _time);

        private static string MW => ResourceSettings.Config.ElectricPowerInMegawatt;
        private static string L(string key, params object[] args) => ScoopTexts.L(key, args);
        private static string Num(double v, int decimals = 0) => ScoopTexts.N(v, decimals);

        // ---------------------------------------------------------------- what hinders

        public static List<Part> DishesOf(Vessel vessel) =>
            vessel.parts.Where(p => AtmosphereProcessor.IsDish(p) && p.FindModuleImplementing<ScoopOrbitKeeping>() != null
                                    && p.FindModuleImplementing<AtmosphereProcessor>().Unfolded).ToList();

        /// <summary>The engines of the vessel that may hold the orbit; <paramref name="ignited"/> — those switched on.</summary>
        private static List<Engine> EnginesOf(Vessel vessel, bool ignited)
        {
            var found = new List<Engine>();
            foreach (var part in vessel.parts)
            {
                if (!ScoopConfig.Engines.Contains(part.partInfo.name)) continue;
                var engine = new Engine
                {
                    Part = part, Stock = part.FindModuleImplementing<ModuleEngines>(), Controller = part.FindModuleImplementing<ElectricEngineControllerFX>()
                };
                if (engine.Stock == null || engine.Controller?.CurrentPropellant == null) continue;
                if (!ignited || engine.Stock.EngineIgnited) found.Add(engine);
            }
            return found;
        }

        /// <summary>What the liquefiers of these dishes can take of the body's gas, t/s: the power of their refineries, at the sliders.</summary>
        public static double LiquefierT(ScoopOrbitKeeping keeper, List<Part> dishes)
        {
            keeper.Process.Composition(keeper.vessel.mainBody);   // sets EnergyPerTon
            var mw = 0.0;
            foreach (var dish in dishes.Count > 0 ? dishes : new List<Part> { keeper.part })
            {
                var refinery = dish.FindModuleImplementing<InterstellarRefineryController>();
                if (refinery != null)
                    mw += refinery.powerReqMult * refinery.baseProduction * keeper.Process.PowerRequirements * refinery.powerPercentage / 100;
            }
            return keeper.Process.EnergyPerTon > 0 ? mw / keeper.Process.EnergyPerTon : 0;
        }

        private static Vector3d ThrustDirection(Engine engine)
        {
            var sum = Vector3d.zero;
            for (var i = 0; i < engine.Stock.thrustTransforms.Count; i++)
                sum -= (Vector3d)engine.Stock.thrustTransforms[i].forward
                       * (i < engine.Stock.thrustTransformMultipliers.Count ? engine.Stock.thrustTransformMultipliers[i] : 1);
            return sum;
        }

        /// <summary>The angle between what pushes the ship and the way it flies, degrees; without an engine — the dish's axis.</summary>
        private static double Angle(Vessel vessel, List<Engine> engines, Part dish)
        {
            var push = Vector3d.zero;
            foreach (var engine in engines) push += ThrustDirection(engine) * engine.RatedKN;
            if (engines.Count == 0) push = dish.transform.up;
            return Vector3d.Angle(push, vessel.obt_velocity);
        }

        /// <summary>СГ5, СГ6 п. 1: everything that does not fit, at once; empty — the trial may start.</summary>
        public static List<Obstacle> Obstacles(ScoopOrbitKeeping keeper)
        {
            var list = new List<Obstacle>();
            void Add(string key, params object[] args) => list.Add(new Obstacle { Short = L("Short_" + key), Long = L("Long_" + key, args) });

            var n = ScoopConfig.Numbers;
            var vessel = keeper.vessel;
            var body = vessel.mainBody;
            var place = AtmosphereProcessor.PlaceOf(vessel);
            if (place == AirPlace.NoAir || !body.atmosphere) { Add("NoAir"); return list; }
            if (place != AirPlace.Above) { Add("InAir", Num(body.atmosphereDepth / 1000)); return list; }
            if (TimeWarp.CurrentRateIndex > 0) Add("Warp");
            var folded = !keeper.Process.Unfolded;
            if (folded) Add("Folded");

            var orbit = vessel.orbit;
            if (!(orbit.eccentricity < 1)) { Add("NoOrbit"); return list; }
            if (orbit.PeA < body.atmosphereDepth) { Add("OrbitInAir", Num(orbit.PeA / 1000), Num(body.atmosphereDepth / 1000)); return list; }

            var dishes = DishesOf(vessel);
            var area = dishes.Count > 0 ? ScoopOrbitKeeping.AreaOf(dishes) : keeper.Process.surfaceArea;
            var air = AtmosphereProcessor.OrbitAirOf(vessel);
            double Density(double h) => ScoopOrbitKeeping.Density(body, h);
            var pass = ScoopPass.Over(air, Density, area);
            var on = EnginesOf(vessel, true);
            var able = EnginesOf(vessel, false);
            var rated = on.Count > 0 ? on.Sum(e => e.RatedKN) : able.Count > 0 ? able.Min(e => e.RatedKN) : 0;
            var least = rated * n.MinThrustShare;
            var most = n.MaxForceKN * area / n.AreaM2;
            if (pass.PeriapsisKN > most)
                Add("TooLow", ScoopTexts.Short(pass.PeriapsisKN), ScoopTexts.Short(most),
                    Num(Math.Ceiling(ScoopRules.AltitudeOf(most, air, Density, area, body.atmosphereDepth, body.atmosphereDepth * 3) / 1000)));
            else if (pass.PeriapsisKN < least)
                Add("TooHigh", ScoopTexts.Short(least), ScoopTexts.Short(pass.PeriapsisKN),
                    Num(Math.Floor(ScoopRules.AltitudeOf(least, air, Density, area, body.atmosphereDepth, body.atmosphereDepth * 3) / 1000)));
            if (pass.PeriapsisKN > pass.ApoapsisKN * n.OrbitForceRatio)
                Add("Uneven", Num(orbit.PeA / 1000), Num(orbit.ApA / 1000));

            if (on.Count == 0)
                Add("NoEngine", ScoopTexts.Quoted(able.Count > 0 ? able.Select(e => e.Part.partInfo.title) : ScoopConfig.Engines.Select(ScoopTexts.PartTitle)));
            foreach (var engine in on)
            {
                var title = ScoopTexts.Inner(engine.Part.partInfo.title);
                if (engine.Stock.thrustPercentage < 99.5f) Add("Limited", title);
                if (RailsWear.LifeOf(engine.Part)?.Broken == true || !engine.Stock.isEnabled) Add("Broken", title);
                var id = engine.Controller.CurrentPropellant.ResourceDefinition.id;
                engine.Part.GetConnectedResourceTotals(id, out _, out var max);
                if (max > 0) continue;
                vessel.GetConnectedResourceTotals(id, out _, out var anywhere);
                Add(anywhere > 0 ? "NotConnected" : "NoPropellantTank", ScoopTexts.Gas(engine.Propellant, true), title);
            }
            if (Angle(vessel, on, keeper.part) > AngleLimit) Add("Nose");
            else if (vessel.angularVelocity.magnitude > TurnLimit + 2 * Math.PI / orbit.period) Add("Turning");

            if (dishes.Count > 0)
            {
                var gas = Math.Min(pass.GasT, LiquefierT(keeper, dishes));
                if (!keeper.Process.Composition(body).Any(g => ScoopRules.Counts(gas * g.Value, CapacityT(vessel, g.Key), n)))
                    Add("NoTank", keeper.TankGases(body), Num(n.FullDays));
            }
            return list;
        }

        /// <summary>The room of the vessel's tanks for a resource, full or not, the tap open, t.</summary>
        private static double CapacityT(Vessel vessel, string resource)
        {
            var units = 0.0;
            foreach (var part in vessel.parts)
            {
                var r = part.Resources.Get(resource);
                if (r != null && r.flowState) units += r.maxAmount;
            }
            return units * (PartResourceLibrary.Instance.GetDefinition(resource)?.density ?? 0);
        }

        // ---------------------------------------------------------------- the trial

        /// <summary>Null — it goes on; else why it cannot (nothing is changed on the ship then).</summary>
        public string Start()
        {
            _plant = new LongPower(_vessel);
            if (_plant.Blockers.Count > 0)
                return L("Refused_Blocked", ScoopTexts.Quoted(_plant.Blockers.Select(ScoopTexts.PartTitle)));
            if (_plant.NoPlant) return L("Refused_NoPlant");

            Dishes = DishesOf(_vessel);
            _engines = EnginesOf(_vessel, true);
            Engines = _engines.Select(e => e.Part).ToList();
            var body = _vessel.mainBody;
            Pass = ScoopPass.Over(AtmosphereProcessor.OrbitAirOf(_vessel), h => ScoopOrbitKeeping.Density(body, h), ScoopOrbitKeeping.AreaOf(Dishes));
            _force = Pass.PeriapsisKN;
            var gas = Math.Min(Pass.GasT, LiquefierT(_keeper, Dishes));
            foreach (var share in _keeper.Process.Composition(body))
                if (share.Value > 0) Gas[share.Key] = gas * share.Value;
            LiquefyMW = gas * _keeper.Process.EnergyPerTon;

            var rated = _engines.Sum(e => e.RatedKN);
            foreach (var engine in _engines)
            {
                engine.WasIndependent = engine.Stock.independentThrottle;
                engine.WasPercent = engine.Stock.independentThrottlePercentage;
                // the hungriest: its gear at the full throttle
                var perSecond = _force * engine.RatedKN / rated / (engine.Controller.LowestIsp * ScoopRules.G0);
                _need.TryGetValue(engine.Propellant, out var before);
                _need[engine.Propellant] = before + perSecond;
            }
            // t/s so far; the dish goes on collecting while the engine burns: the tank gives what it cannot, and a second of the whole
            foreach (var propellant in _need.Keys.ToList())
            {
                Gas.TryGetValue(propellant, out var comes);
                _need[propellant] = Math.Max(0, _need[propellant] - comes) * (_n.TestS + 1) + _need[propellant];
            }
            _keeper.scoopTrialEngines = string.Join(";", _engines.Select(e => e.Part.flightID + ":" + e.WasIndependent + ":"
                + e.WasPercent.ToString("R", CultureInfo.InvariantCulture)).ToArray()) + ";" + PriorityMark + ":" + _power.powerPriority;
            FlightInputHandler.state.mainThrottle = 0;
            _vessel.ctrlState.mainThrottle = 0;
            _parts = _vessel.parts.Count;
            _priority = _power.powerPriority;
            _power.powerPriority = TrialPriority;
            return null;
        }

        /// <summary>A physics step. True — the trial is over: <paramref name="refused"/> null — the record is ready, else why it did not succeed.</summary>
        public bool Step(double dt, out string refused)
        {
            refused = null;
            _time += dt;
            _frames++;
            if (_vessel.packed || TimeWarp.CurrentRateIndex > 0 || _vessel.parts.Count != _parts || _vessel != FlightGlobals.ActiveVessel
                || _engines.Any(e => e.Part == null || !e.Stock.EngineIgnited))
                refused = L("Trial_Broken");
            else if (!_burning)
                refused = Fill(dt);
            else
                return Burn(dt, out refused);
            return refused != null;
        }

        /// <summary>СГ6 п. 2: the dish pours the propellant into the engine's tank until there is enough for the trial.</summary>
        private string Fill(double dt)
        {
            var enough = true;
            foreach (var need in _need)
            {
                var definition = PartResourceLibrary.Instance.GetDefinition(need.Key);
                var have = 0.0;
                foreach (var engine in _engines.Where(e => e.Propellant == need.Key))
                {
                    engine.Part.GetConnectedResourceTotals(definition.id, out var amount, out _);
                    have = Math.Max(have, amount * definition.density);
                }
                if (have >= need.Value * 0.99) continue;   // a cold tank boils meanwhile
                enough = false;
                if (!Gas.TryGetValue(need.Key, out var comes) || _time > _n.FillS)
                    return L("Refused_NoPropellant", ScoopTexts.Gas(need.Key), Num(need.Value * 1000, 1));
                _keeper.part.RequestResource(definition.id, -Math.Min(comes * dt, need.Value - have) / definition.density, ResourceFlowMode.ALL_VESSEL);
            }
            if (!enough) return null;
            _burning = true;
            _time = 0;
            _frames = 0;
            _search = new ThrottleSearch(0.05);
            _energy = Energy;
            foreach (var engine in _engines) engine.Stock.independentThrottle = true;
            SetThrottle();
            return null;
        }

        private double Energy => -_vessel.mainBody.gravParameter / (2 * _vessel.orbit.semiMajorAxis);

        private void SetThrottle()
        {
            foreach (var engine in _engines) engine.Stock.independentThrottlePercentage = (float)(_search.Throttle * 100);
        }

        private bool Burn(double dt, out string refused)
        {
            refused = null;
            // what the engines gave the ship in this step is taken back
            var push = Vector3d.zero;
            var thrust = 0.0;
            foreach (var engine in _engines)
            {
                push += ThrustDirection(engine) * engine.Stock.finalThrust;
                thrust += engine.Stock.finalThrust;
            }
            var back = push / _vessel.totalMass * dt;
            _vessel.ChangeWorldVelocity(-back);
            _takenBack += back;
            // a jet that ends in a part of the same ship pushes nothing, though the engine shows its thrust (the game puts the force on both): what was taken back
            // braked the ship then — given back, and the trial is over
            var drift = (Energy - _energy) / _vessel.obt_speed;
            if (_takenBack.magnitude > JetCheckMS && drift < -0.5 * _takenBack.magnitude)
            {
                _vessel.ChangeWorldVelocity(_takenBack);
                refused = L("Refused_Jet");
                return true;
            }

            // the propellant the dish collects meanwhile: the tank may hold no more than the trial needs
            foreach (var need in _need)
                if (Gas.TryGetValue(need.Key, out var comes))
                    _keeper.part.RequestResource(need.Key, -comes * dt / PartResourceLibrary.Instance.GetDefinition(need.Key).density, ResourceFlowMode.ALL_VESSEL);

            // power
            var engineMW = _engines.Sum(e => e.Controller.actualPowerReceived);
            var heatMW = _engines.Sum(e => e.Controller.actualPowerReceived * Math.Max(0, 1 - e.Controller.currentPropellantEfficiency)
                * e.Controller.CurrentPropellant.WasteHeatMultiplier);
            var shows = _power.GetStableResourceSupply(MW);
            var mine = _power.GetAvailablePrioritizedStableSupply(MW);   // less what is served before the dish: the charge of the batteries, the plasma's upkeep
            if (_frames % PowerEvery == 1)
            {
                _chargeMW = Math.Max(0, shows - mine - _plant.ServedFirstMW());
                // until the engine burns its heat is not known: half of its power, as VASIMR at the full throttle
                _longMW = Long(engineMW > 0 ? heatMW / (engineMW + LiquefyMW) : 0.5);
            }
            var forEngines = Math.Max(0, _longMW * (NoReserve ? 1 : 1 - _n.PowerReserve) - LiquefyMW);
            var asked = Math.Max(LiquefyMW, mine - forEngines);
            var got = CheatOptions.InfiniteElectricity ? asked : _power.ConsumeMegajoulesPerSecond(asked);

            // the throttle
            if (_frames % Settle == 0)
            {
                _search.Next((thrust + _lastThrust) / 2, _force);
                SetThrottle();
            }
            _lastThrust = thrust;
            _atFull = _search.AtFull && thrust < _force * (1 - _n.TestTol) ? _atFull + 1 : 0;
            if (_atFull * dt > 1)
            {
                if (!NoReserve)
                {
                    NoReserve = true;   // «the plant works at its limit»
                    _atFull = 0;
                }
                else
                {
                    // at the full throttle the engine takes the least power for its thrust
                    var needs = (thrust > 0 ? engineMW / thrust * _force : 0) + LiquefyMW;
                    refused = Weak(needs, shows);
                    return true;
                }
            }

            if (_time > _n.TestS / 2)
            {
                _seconds += dt;
                _sumThrust += thrust * dt;
                _sumEngineMW += engineMW * dt;
                _sumHeatMW += heatMW * dt;
                _sumLiquefied += Math.Min(1, LiquefyMW > 0 ? got / LiquefyMW : 1) * dt;
                foreach (var engine in _engines)
                {
                    _sumJetMW += ScoopRules.JetMW(engine.Stock.finalThrust, engine.Stock.realIsp) * dt;
                    _sumPropellant.TryGetValue(engine.Propellant, out var sum);
                    _sumPropellant[engine.Propellant] = sum + engine.Stock.requestedMassFlow * dt;
                }
            }
            if (_time < _n.TestS) return false;
            refused = Judge(shows);
            return true;
        }

        /// <summary>MW the plant holds for long (LongPower); with the cheat «infinite electricity» — no limit.</summary>
        private double Long(double heatShare) => CheatOptions.InfiniteElectricity ? 1e9 : _plant.MW(_chargeMW, heatShare);

        /// <summary>What the engine lacks when it does not hold the force. The plant gives what is needed — then it is not the plant: no thrust, a starved engine.</summary>
        private string Weak(double needs, double shows) => needs < Math.Min(_longMW, shows) * 0.98 ? L("Refused_Unsteady") : _longMW < shows * 0.98
            ? L("Refused_Radiators", ScoopTexts.Short(_longMW), ScoopTexts.Short(needs))
            : L("Refused_NoPower", ScoopTexts.Short(shows), ScoopTexts.Short(needs));

        /// <summary>СГ6 п. 4, 5: null — it holds, and the record is filled.</summary>
        private string Judge(double shows)
        {
            var thrust = _sumThrust / _seconds;
            // СГ5 в: not less than the jet carries away
            var engineMW = Math.Max(_sumEngineMW, _sumJetMW) / _seconds;
            HeatShare = engineMW > 0 ? Math.Min(1, _sumHeatMW / _seconds / engineMW) : 0;
            _longMW = Long(engineMW * HeatShare / (engineMW + LiquefyMW));
            var angle = Angle(_vessel, _engines, _keeper.part);
            Log = "force " + F(_force) + " kN, thrust " + F(thrust) + " kN at throttle " + F(_search.Throttle) + ", engines " + F(_sumEngineMW / _seconds) + " MW (jet "
                + F(_sumJetMW / _seconds) + "), heat " + F(HeatShare) + ", liquefaction " + F(LiquefyMW) + " MW (got " + F(_sumLiquefied / _seconds) + "), plant shows " + F(shows)
                + " MW, holds " + F(_longMW) + " MW, charge " + F(_chargeMW) + ", off the way " + F(angle) + "°, gas " + F(Gas.Values.Sum() * _n.DayS) + " t/day";
            if (engineMW + LiquefyMW > _longMW * 1.001) return Weak(engineMW + LiquefyMW, shows);
            if (Math.Abs(thrust / _force - 1) > _n.TestTol) return L("Refused_Unsteady");
            if (angle > AngleLimit) return L("Refused_Spins");
            if (_sumLiquefied / _seconds < _n.PowerShare) return Weak(engineMW + LiquefyMW, shows);

            // the trial held the force of the periapsis; the record is the average of a turn
            var turn = Pass.MeanKN / Pass.PeriapsisKN;
            EngineMW = engineMW * turn;
            foreach (var sum in _sumPropellant) Propellant[sum.Key] = sum.Value / _seconds * turn;
            NoReserve = engineMW + LiquefyMW > _longMW * (1 - _n.PowerReserve) * 1.005;
            if (!ScoopRules.Net(Gas, Propellant).Any(net => ScoopRules.Counts(net.Value, CapacityT(_vessel, net.Key), _n)))
                return L("Long_NoTank", _keeper.TankGases(_vessel.mainBody), Num(_n.FullDays));
            return null;
        }

        private static string F(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);

        /// <summary>The end, whatever it is: the throttles as the player had them; after a success the engines are shut down — nothing burns in the mode.</summary>
        public void Release(bool success)
        {
            if (_engines == null || _power.powerPriority == TrialPriority && _keeper.scoopTrialEngines.Length == 0) return;   // refused before it touched anything
            _power.powerPriority = _priority;
            foreach (var engine in _engines)
            {
                if (engine.Part == null || engine.Stock == null) continue;
                engine.Stock.independentThrottle = engine.WasIndependent;
                engine.Stock.independentThrottlePercentage = engine.WasPercent;
                // a vessel without control (a probe that lost its signal) keeps the last throttle asked for: the trial's one would burn on for ever
                if (!engine.WasIndependent) engine.Stock.requestedThrottle = engine.Stock.currentThrottle = 0;
                if (!success) continue;
                engine.Stock.Shutdown();
                // Shutdown leaves currentThrottle, and on warp the controller would go on asking for the whole plant
                engine.Controller.ForgetRailsThrottle();
            }
        }
    }
}
