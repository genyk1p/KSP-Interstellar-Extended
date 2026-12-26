using System;
using FNPlugin.Constants;
using FNPlugin.Resources;

namespace FNPlugin.Powermanagement
{
    /// <summary>
    /// For CryoCooling's guard (found by name): what KSPIE's generators and beam receivers can give the batteries of a loaded vessel. With
    /// Kerbalism they hold them at a half and no higher (MegajoulesResourceManager.SupplyPriority), so a rule that waits for more never
    /// comes true, and at a high warp the charge seen between the consumption and the refill says nothing of the supply.
    /// </summary>
    public static class GeneratorCharge
    {
        /// <summary>
        /// EC/s of the stable supply that the KSPIE consumers leave to the batteries (what is converted now included); 0 — no generator
        /// works on the vessel.
        /// </summary>
        public static double AvailableEcPerSecond(Vessel vessel)
        {
            var manager = Manager(vessel);
            if (manager == null) return 0;
            var others = Math.Max(0, manager.ResourceDemand - manager.LastMjConverted);
            var left = (manager.StableResourceSupply - others) * GameConstants.ecPerMJ;
            return double.IsNaN(left) || double.IsInfinity(left) ? 0 : Math.Max(0, left);
        }

        /// <summary>
        /// The caller makes this much ElectricCharge a second inside Kerbalism's step (a steady consumer balanced there at any step length: a battery
        /// carries half its capacity through a step and no more) and the generators pay for it in megajoules. No more than
        /// <see cref="AvailableEcPerSecond"/>; anew every step. The managers count a step as 20 s at most (MaxResourceProcessingTimewarp): for a longer one the caller
        /// asks for the whole charge of it over those 20 s.
        /// </summary>
        public static void TakeInStep(Vessel vessel, double ecPerSecond)
        {
            if (ecPerSecond > 0 && !double.IsInfinity(ecPerSecond))
                Manager(vessel)?.TakeInStep(ecPerSecond / GameConstants.ecPerMJ);
        }

        /// <summary>ElectricCharge the generators have put into the vessel's batteries so far: the caller takes the difference of two readings (0 — no manager yet).</summary>
        public static double SuppliedEc(Vessel vessel) => AnyManager(vessel)?.SuppliedEc ?? 0;   // a total: also of one that rests for a while

        private static MegajoulesResourceManager Manager(Vessel vessel)
        {
            // one that no supplier steps any more, or of a part that has left with another vessel, tells of generators that are gone
            var manager = AnyManager(vessel);
            return manager != null && manager.Stepping && manager.PartModule.vessel == vessel ? manager : null;
        }

        private static MegajoulesResourceManager AnyManager(Vessel vessel)
        {
            if (vessel == null) return null;
            var overmanager = ResourceOvermanager.GetResourceOvermanagerForResource(ResourceSettings.Config.ElectricPowerInMegawatt);
            return overmanager != null && overmanager.HasManagerForVessel(vessel) ? overmanager.GetManagerForVessel(vessel) as MegajoulesResourceManager : null;
        }
    }
}
