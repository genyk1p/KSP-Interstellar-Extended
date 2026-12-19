namespace FNPlugin.Background.Core
{
    /// <summary>
    /// What an ISRU refinery activity is told to do (IRefineryActivity.UpdateFrame): its output goes with the power it gets.
    /// The power slider is not a factor here - it already limits the power asked for, so it is in the received ratio. KSPIE
    /// 1.29.6 multiplied by it again: half the power made a quarter or an eighth of the product (KNOWN_ISSUES.md, L13).
    /// The activities use either RateMultiplier, or PowerFraction x ProductionModifier: both are the same share.
    /// One source for the loaded refinery, its catch-up on load and the background model.
    /// </summary>
    public struct RefineryRates
    {
        /// <summary>Share of the activity's nominal rate, with the refinery's size.</summary>
        public readonly double RateMultiplier;
        /// <summary>Power received / full power of this refinery (0..1; the slider included).</summary>
        public readonly double PowerFraction;
        /// <summary>Size of the refinery (productionMult x baseProduction).</summary>
        public readonly double ProductionModifier;

        /// <param name="receivedRatio">Power received / power at full slider.</param>
        /// <param name="productionModifier">productionMult x baseProduction of the refinery part.</param>
        public RefineryRates(double receivedRatio, double productionModifier)
        {
            PowerFraction = Clean(receivedRatio);
            ProductionModifier = Clean(productionModifier);
            RateMultiplier = PowerFraction * ProductionModifier;
        }

        private static double Clean(double value) => value > 0 && !double.IsInfinity(value) ? value : 0;
    }
}
