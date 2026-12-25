using System;

namespace InterstellarFuelSwitch
{
    class InterstellarDynamicResourceBuffer : PartModule
    {
        [KSPField]
        public string resourceName = null;
        [KSPField]
        public double bufferSize = 0;

        public void FixedUpdate()
        {
            // switched off by a part switch: the resource is the store itself now, not a buffer of this size (Patches/HonestStorage.cfg)
            if (!isEnabled)
                return;

            if (bufferSize <= 0)
                return;

            if (string.IsNullOrEmpty(resourceName))
                return;

            var resource = part.Resources[resourceName];

            if (resource != null && resource.maxAmount > 0)
            {
                var ratio = Math.Min(1, resource.amount / resource.maxAmount);
                // fork: with Kerbalism ElectricCharge is a store counted as it is, at any warp: a buffer growing with the step and keeping its fill
                // made 200 000 EC out of 200 at ×1000. KSPIE's own machines take megajoules, which their manager buffers by itself
                var newMaxAmount = resourceName == "ElectricCharge" && Kerbalism.IsLoaded
                    ? bufferSize
                    : bufferSize * (double)(decimal)TimeWarp.fixedDeltaTime * 50;
                resource.maxAmount = IsValidNumber(newMaxAmount) ? newMaxAmount : resource.maxAmount;
                var newAmount = resource.maxAmount * ratio;
                resource.amount = IsValidNumber(newAmount) ? newAmount : resource.amount;
            }
        }

        private bool IsValidNumber(double number)
        {
            return !double.IsNaN(number) && !double.IsInfinity(number);
        }
    }
}
