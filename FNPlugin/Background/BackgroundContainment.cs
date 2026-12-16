using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using FNPlugin.Background.Core;
using KSP.Localization;
using UnityEngine;

namespace FNPlugin.Background
{
    /// <summary>
    /// Antimatter containment of unloaded vessels with Kerbalism (todo/kspie-antimatter-background-tz.md; FORK.md, antimatter
    /// containment). An AntimatterStorageTank writes at save time (keys bg*) how its containment power is figured; in the vessel's
    /// background step (InterstellarBackgroundPower) the tanks ask that electricity — for the fill they have now (a factory may
    /// fill them, a reactor drain them) — first of KSPIE's consumers: it is added to the battery charge the generators serve
    /// before any factory, and what the generators cannot give the tanks take from the battery down to empty. Whether they had
    /// it is read at the next step (ContainmentRule): from the plant when it covered them, else from the battery. The reserve holds
    /// or refills, or the first interval without power stops time warp and tells the player, and the next ones run it down; at 0
    /// the vessel is destroyed, as a loaded tank destroys it. A vessel whose power the fork does not know completely, or that is
    /// left to its catch-up, keeps its tanks as they are (taken as powered): InterstellarBackgroundPower.ReadVessel, LeaveAllFromNow.
    /// </summary>
    internal static class BackgroundContainment
    {
        internal const string Kind = "Containment";
        /// <summary>Containment power at save time, kW: used when the values below are missing.</summary>
        internal const string DemandKW = "bgDemandKW";
        internal const string ChargeNeeded = "bgChargeNeeded";
        internal const string FeelsGeeForce = "bgFeelsGeeForce";
        internal const string GeeForce = "bgGeeForce";
        internal const string Temperature = "bgTemperature";
        internal const string Minimum = "bgMinimum";
        internal const string ResourceKey = "bgResource";
        internal const string MaxCharge = "bgMaxCharge";
        internal const string DestroyVessel = "bgDestroyVessel";
        internal const string Pending = "bgPending";
        internal const string PendingCharging = "bgPendingCharging";
        internal const string Warned = "bgWarned";
        internal const string Forgive = "bgForgive";
        internal const string AskOnce = "bgAskOnce";
        internal const string LowEcSaid = "bgLowEcSaid";
        /// <summary>The tank's own persistent field: a loaded tank goes on from the reserve the background left.</summary>
        internal const string Charge = "chargeStatus";

        internal sealed class Tank
        {
            public string Name;
            public ConfigNode Node;
            public ProtoPartSnapshot Part;
            public string Resource;
            public double SavedDemandKW, Minimum, MaxCharge;
            /// <summary>The containment power figured from the fill each step (chargeNeeded saved); else the saved demand.</summary>
            public bool HasFormula;
            public double ChargeNeeded, GeeForce, Temperature;
            public bool FeelsGeeForce;
            public bool DestroyVessel;
            /// <summary>This step's result, written at commit.</summary>
            public ContainmentRule.Outcome Outcome;
        }

        /// <summary>The vessels whose containment failed in a background step: destroyed at the next frame, outside Kerbalism's
        /// loop over the vessels.</summary>
        private static readonly List<KeyValuePair<Guid, string>> Explosions = new List<KeyValuePair<Guid, string>>();

        /// <summary>The tanks of the snapshot written by this version; one whose values do not read is named in
        /// <paramref name="unread"/> and left alone (taken as powered, its reserve not touched).</summary>
        internal static List<Tank> Read(ProtoVessel vessel, List<string> unread)
        {
            var tanks = new List<Tank>();
            foreach (var part in vessel.protoPartSnapshots)
            {
                if (part?.modules == null) continue;
                foreach (var module in part.modules)
                {
                    var node = module?.moduleValues;
                    if (node == null || node.GetValue(BackgroundConsumers.ConsumerMarker) != Kind) continue;
                    var name = Localizer.Format(part.partInfo?.title ?? part.partName);
                    if (node.GetValue(BackgroundSnapshot.Version) != BackgroundSnapshot.CurrentVersion || node.HasValue(BackgroundSnapshot.SaveError)
                        || !BackgroundConsumers.TryGet(node, DemandKW, out var demand) || !BackgroundConsumers.TryGet(node, Minimum, out var minimum)
                        || !BackgroundConsumers.TryGet(node, MaxCharge, out var maxCharge) || string.IsNullOrEmpty(node.GetValue(ResourceKey)))
                    {
                        unread.Add(name);
                        continue;
                    }
                    var tank = new Tank
                    {
                        Name = name, Node = node, Part = part, Resource = node.GetValue(ResourceKey),
                        SavedDemandKW = Math.Max(0, demand), Minimum = Math.Max(0, minimum), MaxCharge = Math.Max(0, maxCharge),
                        DestroyVessel = !bool.TryParse(node.GetValue(DestroyVessel), out var destroy) || destroy,
                    };
                    if (BackgroundConsumers.TryGet(node, ChargeNeeded, out var needed))
                    {
                        tank.HasFormula = true;
                        tank.ChargeNeeded = needed;
                        tank.FeelsGeeForce = BackgroundConsumers.GetBool(node, FeelsGeeForce);
                        BackgroundConsumers.TryGet(node, GeeForce, out tank.GeeForce);
                        BackgroundConsumers.TryGet(node, Temperature, out tank.Temperature);
                    }
                    tanks.Add(tank);
                }
            }
            return tanks;
        }

        /// <summary>
        /// The step's containment, before anything is requested: each tank's reserve for the step before and the electricity they
        /// ask for the coming step, EC/s. <paramref name="powered"/> — the step before had the power anyway (the plant covered the
        /// tanks by itself, or that step is not to be judged); else it had it unless the battery ran empty. <paramref name="free"/>
        /// — the infinite electricity cheat: powered, nothing asked.
        /// </summary>
        internal static double Prepare(List<Tank> tanks, double amount, double capacity, double elapsed, bool powered, bool free)
        {
            if (tanks.Count == 0) return 0;
            // no battery at all: whether the tanks had their power cannot be told — taken as powered
            powered = powered || free || capacity <= 0 || !ContainmentRule.BatteryEmpty(amount, capacity);
            var total = 0.0;
            foreach (var tank in tanks)
            {
                var state = new ContainmentRule.State
                {
                    Charge = BackgroundConsumers.TryGet(tank.Node, Charge, out var charge) ? charge : tank.MaxCharge,
                    PendingSeconds = BackgroundConsumers.TryGet(tank.Node, Pending, out var pending) ? pending : 0,
                    PendingCharging = BackgroundConsumers.GetBool(tank.Node, PendingCharging),
                    Warned = BackgroundConsumers.GetBool(tank.Node, Warned),
                    Forgive = BackgroundConsumers.GetBool(tank.Node, Forgive),
                    AskOnce = BackgroundConsumers.GetBool(tank.Node, AskOnce),
                };
                tank.Outcome = ContainmentRule.Advance(state, tank.MaxCharge, Demand(tank), powered, elapsed);
                total += tank.Outcome.RequestKW;
            }
            return free ? 0 : total; // kW = EC/s
        }

        /// <summary>What the tank needs now, kW: for its fill now when the formula was saved; 0 with antimatter at or below the minimum.</summary>
        private static double Demand(Tank tank)
        {
            var stored = tank.Part.resources?.FirstOrDefault(r => r != null && r.resourceName == tank.Resource);
            if (stored == null || stored.amount <= tank.Minimum) return 0;
            if (!tank.HasFormula) return tank.SavedDemandKW;
            var fill = stored.maxAmount > 0 ? stored.amount / stored.maxAmount : 0;
            return ContainmentRule.DemandKW(tank.ChargeNeeded, fill, tank.FeelsGeeForce, tank.GeeForce, tank.Temperature);
        }

        /// <summary>
        /// Writes the tanks' reserve and stops time warp, warns or queues the explosion. Never throws (it runs in the commit block
        /// of the step): what went wrong is returned for the caller to log once per vessel and message, null when all went well.
        /// <paramref name="secondsLeft"/> — when the battery runs empty at the drain seen over the step before (+∞ — it does not
        /// run down).
        /// </summary>
        internal static string Commit(Vessel vessel, List<Tank> tanks, double secondsLeft)
        {
            if (tanks.Count == 0) return null;
            string error = null;
            try
            {
                // the explosion is queued before anything is said: a message that fails must not lose it
                var exploded = tanks.FirstOrDefault(t => t.Outcome.Explode);
                if (exploded != null && exploded.DestroyVessel)
                    Explosions.Add(new KeyValuePair<Guid, string>(vessel.id, vessel.vesselName));
                else if (exploded != null)
                {
                    // a tank that destroys only itself (none of the antimatter tanks does): its antimatter is gone, the part stays —
                    // an unloaded vessel's part cannot be taken out of the snapshot's tree here
                    var stored = exploded.Part.resources?.FirstOrDefault(r => r != null && r.resourceName == exploded.Resource);
                    if (stored != null) stored.amount = 0;
                }

                var warned = exploded == null ? tanks.Where(t => t.Outcome.Warn).OrderBy(t => t.Outcome.Next.Charge).FirstOrDefault() : null;
                if (exploded != null || warned != null)
                {
                    try
                    {
                        StopWarp();
                        Say(exploded != null
                            ? Localizer.Format(exploded.DestroyVessel ? "#LOC_KSPIE_BgContainment_Exploded" : "#LOC_KSPIE_BgContainment_TankLost",
                                vessel.vesselName, exploded.Name)
                            : Localizer.Format("#LOC_KSPIE_BgContainment_NoPower", vessel.vesselName, warned.Name, Seconds(warned.Outcome.Next.Charge)));
                    }
                    catch (Exception e)
                    {
                        error = "stopping time warp or the message failed: " + e.Message;
                        // not told: the warning comes again at the next interval without power, nothing is spent before it
                        if (warned != null)
                            foreach (var tank in tanks.Where(t => t.Outcome.Warn))
                            {
                                tank.Outcome.Next.Warned = false;
                                tank.Outcome.Next.Forgive = false;
                            }
                    }
                }

                foreach (var tank in tanks)
                {
                    var next = tank.Outcome.Next;
                    tank.Node.SetValue(Charge, BackgroundSnapshot.Number(next.Charge), true);
                    tank.Node.SetValue(Pending, BackgroundSnapshot.Number(next.PendingSeconds), true);
                    tank.Node.SetValue(PendingCharging, next.PendingCharging.ToString(), true);
                    tank.Node.SetValue(Warned, next.Warned.ToString(), true);
                    tank.Node.SetValue(Forgive, next.Forgive.ToString(), true);
                    tank.Node.SetValue(AskOnce, next.AskOnce.ToString(), true);
                }
                if (exploded != null || warned != null) return error;

                // the battery runs empty within a day at the drain now: once per such drain, without stopping time warp
                var asking = tanks.Where(t => t.Outcome.RequestKW > 0).ToList();
                var first = tanks[0];
                var said = BackgroundConsumers.GetBool(first.Node, LowEcSaid);
                if (double.IsPositiveInfinity(secondsLeft))
                {
                    if (said) first.Node.SetValue(LowEcSaid, "False", true);
                }
                else if (!said && asking.Count > 0 && secondsLeft < DaySeconds())
                {
                    first.Node.SetValue(LowEcSaid, "True", true);
                    Say(Localizer.Format("#LOC_KSPIE_BgContainment_LowEc", vessel.vesselName, KSPUtil.PrintTimeCompact(secondsLeft, false),
                        asking.OrderBy(t => t.Outcome.Next.Charge).First().Name));
                }
            }
            catch (Exception e)
            {
                error = e.GetType().Name + ": " + e.Message;
            }
            return error;
        }

        /// <summary>Destroys the vessels queued by the background steps (called every frame by <see cref="ContainmentExplosions"/>).</summary>
        internal static void ExplodeQueued()
        {
            if (Explosions.Count == 0) return;
            var queued = Explosions.ToArray();
            Explosions.Clear();
            foreach (var pair in queued)
            {
                var vessel = FlightGlobals.Vessels.FirstOrDefault(v => v != null && v.id == pair.Key);
                if (vessel == null) continue;
                if (vessel.loaded)
                {
                    // loaded in between: its tank has the reserve 0 and explodes by itself unless it gets power now
                    Debug.Log("[KSPI]: background antimatter containment of " + pair.Value + " failed, but the vessel is loaded now: its tank decides");
                    continue;
                }
                try
                {
                    Debug.Log("[KSPI]: background antimatter containment of " + pair.Value + " failed: the vessel is destroyed");
                    vessel.Die();
                }
                catch (Exception e)
                {
                    Debug.LogError("[KSPI]: destroying " + pair.Value + " after its antimatter containment failed: " + e);
                }
            }
        }

        private static void StopWarp()
        {
            if (TimeWarp.fetch == null) return;
            // the stock «warp to» raises the rate again every frame unless it is cancelled first
            TimeWarp.fetch.CancelAutoWarp();
            TimeWarp.SetRate(0, true);
        }

        private static void Say(string message)
        {
            ScreenMessages.PostScreenMessage(message, 15f, ScreenMessageStyle.UPPER_CENTER);
            Debug.Log("[KSPI]: " + message);
        }

        private static string Seconds(double seconds) => Math.Floor(Math.Max(0, seconds)).ToString("0", CultureInfo.InvariantCulture);

        private static double DaySeconds()
        {
            var day = KSPUtil.dateTimeFormatter?.Day ?? 0;
            return day > 0 ? day : 6 * 3600;
        }
    }

    /// <summary>Destroys, at the next frame, the vessels whose background containment failed (BackgroundContainment).</summary>
    [KSPAddon(KSPAddon.Startup.AllGameScenes, false)]
    public class ContainmentExplosions : MonoBehaviour
    {
        public void Update() => BackgroundContainment.ExplodeQueued();
    }
}
