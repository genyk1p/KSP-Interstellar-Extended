using System;

namespace InterstellarFuelSwitch.Background
{
    /// <summary>
    /// One resource gone from the game for another that is the same substance (todo/hydrazine-tz.md of the main project: Hydrazine — MonoPropellant). A tank of
    /// so many units of the old one holds <see cref="CapacityShare"/> as many of the new; an amount in it becomes <see cref="AmountShare"/> as many — the same mass —
    /// and what does not fit is lost. References no KSP assembly (tested in Background.Tests); the node of the config — FuelSwitch/ReplacedResource.cs.
    /// </summary>
    public sealed class ResourceReplacement
    {
        public string From, To;
        /// <summary>Units of the new resource a tank holds per unit of the old one it held (1 / 5: a litre against 5 litres).</summary>
        public double CapacityShare;
        /// <summary>Units of the new resource of the mass of one unit of the old one (1.004 kg / 4 kg).</summary>
        public double AmountShare;

        public bool IsValid => !string.IsNullOrEmpty(From) && !string.IsNullOrEmpty(To) && From != To
                               && CapacityShare > 0 && !double.IsInfinity(CapacityShare) && AmountShare > 0 && !double.IsInfinity(AmountShare);

        public double Capacity(double old) => old > 0 ? old * CapacityShare : 0;

        /// <summary>The amount in a tank of <paramref name="oldCapacity"/> units of the old resource with <paramref name="old"/> units in it.</summary>
        public double Amount(double old, double oldCapacity) => old > 0 ? Math.Min(old * AmountShare, Capacity(oldCapacity)) : 0;

        /// <summary>A list of names («Hydrazine;Oxidizer») with the old one changed; null stays null.</summary>
        public string Renamed(string names, char separator)
        {
            if (string.IsNullOrEmpty(names)) return names;
            var parts = names.Split(separator);
            for (var i = 0; i < parts.Length; i++)
                if (parts[i].Trim() == From) parts[i] = To;
            return string.Join(separator.ToString(), parts);
        }
    }
}
