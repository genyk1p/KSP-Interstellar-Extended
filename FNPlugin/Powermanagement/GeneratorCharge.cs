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
            if (vessel == null) return 0;
            var overmanager = ResourceOvermanager.GetResourceOvermanagerForResource(ResourceSettings.Config.ElectricPowerInMegawatt);
            if (overmanager == null || !overmanager.HasManagerForVessel(vessel)) return 0;
            if (!(overmanager.GetManagerForVessel(vessel) is MegajoulesResourceManager manager)) return 0;
            var others = Math.Max(0, manager.ResourceDemand - manager.LastMjConverted);
            var left = (manager.StableResourceSupply - others) * GameConstants.ecPerMJ;
            return double.IsNaN(left) || double.IsInfinity(left) ? 0 : Math.Max(0, left);
        }
    }
}
