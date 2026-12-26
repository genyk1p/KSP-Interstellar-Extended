using System;
using System.Collections.Generic;
using System.Linq;
using System.Globalization;
using System.Text;

namespace FNPlugin.Refinery.Core
{
    /// <summary>What the keeping of the orbit does now (rules СГ7). The names are saved and read by Homestead: do not change them.</summary>
    public enum ScoopState
    {
        Off,
        /// <summary>Collects gas, spends propellant, power and the engine's hours; the orbit stays.</summary>
        Working,
        /// <summary>Every tank that counts is full: nothing is collected or spent, goes on by itself.</summary>
        WaitFull,
        /// <summary>Parts are on board that were not there when it was switched on (a docked ship): the same, until they leave.</summary>
        WaitDocked
    }

    /// <summary>The numbers of the keeping: node SCOOP_KEEPING (Parts/Utility/ParticleScoop/ScoopKeeping.cfg), written from the economy model.</summary>
    public sealed class ScoopNumbers
    {
        /// <summary>The engines must hold at least this share of the sum of their rated thrusts.</summary>
        public double MinThrustShare;
        /// <summary>The most a dish of <see cref="AreaM2"/> stands, kN; another size — in proportion to its area.</summary>
        public double MaxForceKN, AreaM2;
        /// <summary>How many times the force at the periapsis may be above the one at the apoapsis.</summary>
        public double OrbitForceRatio;
        /// <summary>The trial on the live ship, s; how close the thrust must be to the force; the longest filling of the propellant before it, s.</summary>
        public double TestS, TestTol, FillS;
        /// <summary>How far the force at the periapsis or the apoapsis may go from the recorded one.</summary>
        public double ForceDrift;
        /// <summary>Less than this share of its power on average over PowerAvgS seconds — it stops.</summary>
        public double PowerShare, PowerAvgS;
        /// <summary>Physics steps after a load or a change of warp that are not judged: the generators are still spinning up.</summary>
        public double GraceFrames;
        /// <summary>The free share of a tank a full scoop goes on with.</summary>
        public double ResumeRoom;
        /// <summary>Days before the engine's failure point the player is told.</summary>
        public double WarnDays;
        /// <summary>The share of the plant's long power the keeping does not take.</summary>
        public double PowerReserve;
        /// <summary>A tank keeps the scoop working only if it would fill from empty within this many days.</summary>
        public double FullDays;
        /// <summary>A day of Kerbin, s.</summary>
        public double DayS;

        /// <summary>The name of a number that is missing or not positive; null — all are there.</summary>
        public string Bad()
        {
            foreach (var field in typeof(ScoopNumbers).GetFields())
                if (field.FieldType == typeof(double) && !((double)field.GetValue(this) > 0))
                    return field.Name;
            return null;
        }
    }

    /// <summary>The gas and its force over one turn of an orbit (СГ1, СГ5): the force at the two ends, the averages by time.</summary>
    public struct ScoopPass
    {
        public double PeriapsisKN, ApoapsisKN, MeanKN;
        /// <summary>Gas met, t/s, on average.</summary>
        public double GasT;

        /// <summary>The same dish over the orbit; <paramref name="density"/> — kg/m³ by altitude, m.</summary>
        public static ScoopPass Over(OrbitAir orbit, Func<double, double> density, double area, int points = 72)
        {
            var pass = new ScoopPass
            {
                PeriapsisKN = ScoopRules.ForceKN(density(orbit.Altitude(0)), orbit.Speed(0), area),
                ApoapsisKN = ScoopRules.ForceKN(density(orbit.Altitude(Math.PI)), orbit.Speed(Math.PI), area)
            };
            double time = 0, force = 0, gas = 0;
            for (var i = 0; i < points; i++)
            {
                var nu = 2 * Math.PI * (i + 0.5) / points;
                var r = orbit.Radius(nu);
                var dt = r * r;   // the area swept: equal areas in equal times
                var d = density(orbit.Altitude(nu));
                var v = orbit.Speed(nu);
                time += dt;
                force += dt * ScoopRules.ForceKN(d, v, area);
                gas += dt * ScoopRules.GasT(d, v, area);
            }
            pass.MeanKN = time > 0 ? force / time : 0;
            pass.GasT = time > 0 ? gas / time : 0;
            return pass;
        }
    }

    /// <summary>A tank resource as a step sees it.</summary>
    public struct ScoopTank
    {
        public string Resource;
        /// <summary>What comes in less what the engine takes, t/s; negative — the engine empties it.</summary>
        public double NetT;
        public double AmountT, CapacityT;
    }

    /// <summary>What a step is to do (ScoopRules.Before).</summary>
    public struct ScoopStep
    {
        public ScoopState State;
        /// <summary>The key of the reason it stopped by; null — it did not.</summary>
        public string Stop;
        /// <summary>The part of the step it works for: the tanks fill up or the propellant runs out within it.</summary>
        public double Work;
    }

    /// <summary>
    /// The rules of keeping a low orbit with an electric engine while a dish collects gas (todo/scoop-tz.md К3 of the main project; rules
    /// economy/rules_scoop.txt СГ1–СГ7). One count for a ship in the player's hands, on warp and unloaded: the module
    /// (ScoopOrbitKeeping) and the background step (Background/ScoopConsumer) both come here. No KSP types: tested in Background.Tests.
    /// </summary>
    public static class ScoopRules
    {
        public const double G0 = 9.80665;

        // the reasons it stops by: the ends of the localization keys #LOC_KSPIE_Scoop_Stop_…
        public const string StopNoTank = "NoTank", StopNoPropellant = "NoPropellant", StopNoPower = "NoPower";

        /// <summary>The gas pushes back with all it brings: density × speed² × area.</summary>
        public static double ForceKN(double densityKgM3, double speed, double area) => densityKgM3 * speed * speed * area / 1000;

        public static double GasT(double densityKgM3, double speed, double area) => densityKgM3 * speed * area * AirCollecting.TonnesPerKilogram;

        /// <summary>The power in the jet, MW: an engine that asks for less takes energy from nowhere (СГ5 в).</summary>
        public static double JetMW(double thrustKN, double isp) => thrustKN * isp * G0 / 2 / 1000;

        /// <summary>
        /// The altitude of a round orbit where the force on the dish is <paramref name="forceKN"/>, between two altitudes; NaN — it is nowhere there.
        /// The force only falls with height. <paramref name="like"/> gives the body and the inclination.
        /// </summary>
        public static double AltitudeOf(double forceKN, OrbitAir like, Func<double, double> density, double area, double low, double high)
        {
            double At(double altitude)
            {
                var orbit = like;
                orbit.SemiMajorAxis = like.BodyRadius + altitude;
                orbit.Eccentricity = 0;
                return ForceKN(density(altitude), orbit.Speed(0), area);
            }
            // right above the edge of the air: at the edge itself the density is counted as inside it, by the pressure, and for a thin air it is
            // tens of times less than a metre higher
            low += 1;
            if (!(At(low) >= forceKN) || !(At(high) <= forceKN)) return double.NaN;
            for (var i = 0; i < 60; i++)
            {
                var middle = (low + high) / 2;
                if (At(middle) >= forceKN) low = middle;
                else high = middle;
            }
            return low;
        }

        /// <summary>СГ7: the tank keeps the scoop working — it fills, and from empty it would within FullDays.</summary>
        public static bool Counts(double netT, double capacityT, ScoopNumbers n) =>
            netT > 0 && capacityT > 0 && capacityT / netT <= n.FullDays * n.DayS;

        /// <summary>
        /// The state and the working part of a step of <paramref name="seconds"/>, before its power is asked. <paramref name="vent"/> — Homestead measures:
        /// full tanks do not make it wait, what does not fit goes overboard.
        /// </summary>
        public static ScoopStep Before(ScoopState state, IList<ScoopTank> tanks, double seconds, bool vent, ScoopNumbers n)
        {
            var step = new ScoopStep { State = state };
            if (state != ScoopState.Working && state != ScoopState.WaitFull) return step;

            bool any = false, room = false, resume = false;
            double toFull = 0;
            foreach (var tank in tanks)
            {
                if (!Counts(tank.NetT, tank.CapacityT, n)) continue;
                any = true;
                var free = Math.Max(0, tank.CapacityT - tank.AmountT);
                room |= free > tank.CapacityT * 1e-6;
                resume |= free >= tank.CapacityT * n.ResumeRoom;
                toFull = Math.Max(toFull, free / tank.NetT);
            }
            if (!any) return new ScoopStep { State = ScoopState.Off, Stop = StopNoTank };
            if (!vent && !(state == ScoopState.WaitFull ? resume : room))
                return new ScoopStep { State = ScoopState.WaitFull };

            step.State = ScoopState.Working;
            step.Work = vent || !(seconds > 0) ? 1 : Math.Min(1, toFull / seconds);
            foreach (var tank in tanks)
            {
                if (!(tank.NetT < 0)) continue;
                if (!(tank.AmountT > 0)) return new ScoopStep { State = ScoopState.Off, Stop = StopNoPropellant };
                if (seconds > 0) step.Work = Math.Min(step.Work, tank.AmountT / (-tank.NetT * seconds));
            }
            return step;
        }

        /// <summary>
        /// The amount of a tank after a step it worked <paramref name="share"/> of (the working part × the share of the power it got). Never above the
        /// capacity: what does not fit is not asked of the tanks at all.
        /// </summary>
        public static double AmountAfter(ScoopTank tank, double seconds, double share) =>
            Math.Max(0, Math.Min(Math.Max(tank.CapacityT, tank.AmountT), tank.AmountT + tank.NetT * seconds * share));

        /// <summary>«Resource=tonnes a second;…» of the save.</summary>
        public static string Write(IEnumerable<KeyValuePair<string, double>> rates)
        {
            var text = new StringBuilder();
            foreach (var rate in rates)
            {
                if (!(rate.Value > 0)) continue;
                if (text.Length > 0) text.Append(';');
                text.Append(rate.Key).Append('=').Append(rate.Value.ToString("R", CultureInfo.InvariantCulture));
            }
            return text.ToString();
        }

        /// <summary>Reads <see cref="Write"/>; an entry that does not read is a FormatException (the keeping stops: it must not work on half of its record).</summary>
        public static Dictionary<string, double> Read(string text)
        {
            var rates = new Dictionary<string, double>();
            foreach (var entry in (text ?? "").Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var at = entry.LastIndexOf('=');
                if (at <= 0 || !double.TryParse(entry.Substring(at + 1), NumberStyles.Float, CultureInfo.InvariantCulture, out var rate)
                    || !(rate >= 0) || double.IsInfinity(rate))
                    throw new FormatException("scoop: unreadable rate '" + entry + "'");
                rates[entry.Substring(0, at)] = rate;
            }
            return rates;
        }

        /// <summary>Whether the recorded gas is split as the body's air is by the tables of now: every share within a twentieth of itself (a trace of
        /// helium-3 is what the gas is collected for). Nothing to compare — yes.</summary>
        public static bool SameAir(IDictionary<string, double> gas, IDictionary<string, double> air)
        {
            double all = gas.Values.Sum(), whole = air.Values.Sum();
            if (!(all > 0) || !(whole > 0)) return true;
            foreach (var name in gas.Keys.Union(air.Keys))
            {
                gas.TryGetValue(name, out var g);
                air.TryGetValue(name, out var a);
                g /= all;
                a /= whole;
                if (Math.Abs(g - a) > 0.05 * Math.Max(g, a)) return false;
            }
            return true;
        }

        /// <summary>The gas less what the engine eats, t/s by resource (СГ4: the engine eats of the collected first).</summary>
        public static Dictionary<string, double> Net(IDictionary<string, double> gas, IDictionary<string, double> propellant)
        {
            var net = new Dictionary<string, double>(gas);
            foreach (var eaten in propellant)
            {
                net.TryGetValue(eaten.Key, out var come);
                net[eaten.Key] = come - eaten.Value;
            }
            return net;
        }
    }

    /// <summary>
    /// СГ7: the power it gets, judged on average. Seconds are gathered until there are PowerAvgS of them (or one longer step), judged once, and
    /// gathered anew. Started anew after a load, a change of warp, an unloading and at Homestead's word.
    /// </summary>
    public struct ScoopAverage
    {
        public double Seconds, Got;

        /// <summary>False — over the time gathered it got too little.</summary>
        public bool Add(double seconds, double share, ScoopNumbers n)
        {
            if (!(seconds > 0)) return true;
            Seconds += seconds;
            Got += seconds * Math.Max(0, Math.Min(1, share));
            if (Seconds < n.PowerAvgS) return true;
            var enough = Got >= Seconds * n.PowerShare;
            Seconds = Got = 0;
            return enough;
        }
    }

    /// <summary>
    /// Finds the throttle at which the engines hold a force, on the live ship: a step in the logarithm of the throttle, longer while the error keeps its
    /// sign, shorter when it changes. It goes on during the holding, so it follows a generator that spins up. The thrust of every engine grows with the
    /// throttle, but not evenly: with a gear (VASIMR) as its square below a tenth and very steeply near the full one.
    /// </summary>
    public sealed class ThrottleSearch
    {
        const double Lowest = 1e-4, Longest = 0.7, Shortest = 2e-4;
        double _log, _step = 0.5;
        int _sign;

        public ThrottleSearch(double start)
        {
            _log = Math.Log(Math.Max(Lowest, Math.Min(1, start)));
        }

        public double Throttle => Math.Exp(_log);
        public bool AtFull => _log >= 0;

        /// <param name="have">The thrust at the throttle set before, any unit.</param>
        public void Next(double have, double want)
        {
            if (!(want > 0)) return;
            // how far the throttle must go if the thrust followed it one to one; where it grows faster that is too far, and the step shrinks
            var error = have > 0 ? Math.Log(want / have) : Longest;
            if (Math.Abs(error) < 0.001) return;
            var sign = Math.Sign(error);
            _step = _sign == 0 ? _step : sign == _sign ? Math.Min(Longest, _step * 1.5) : Math.Max(Shortest, _step * 0.35);
            _sign = sign;
            _step = Math.Max(Shortest, Math.Min(_step, Math.Abs(error)));
            _log = Math.Max(Math.Log(Lowest), Math.Min(0, _log + sign * _step));
        }
    }
}
