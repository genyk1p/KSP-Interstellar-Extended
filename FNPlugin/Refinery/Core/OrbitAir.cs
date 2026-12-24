using System;

namespace FNPlugin.Refinery.Core
{
    /// <summary>
    /// The speed of a vessel to the air of its body at a point of its orbit (rules СГ1): the air turns with the body, |v − ω × r|. From the orbit's
    /// elements, so it is right before the physics of a vessel has started (in a module's OnStart Vessel.obt_speed and srfSpeed are still 0) and at points
    /// the vessel is not at. KSP turns every body about the normal of the plane inclinations are counted from. SI, radians.
    /// </summary>
    public struct OrbitAir
    {
        public double GravParameter;
        public double SemiMajorAxis;
        public double Eccentricity;
        public double Inclination;
        public double ArgumentOfPeriapsis;
        /// <summary>The body's rotation, rad/s, seen from the stars; negative — backwards.</summary>
        public double BodySpin;
        public double BodyRadius;

        /// <summary>The altitude at a true anomaly, m.</summary>
        public double Altitude(double trueAnomaly) => Radius(trueAnomaly) - BodyRadius;

        public double Radius(double trueAnomaly) =>
            SemiMajorAxis * (1 - Eccentricity * Eccentricity) / (1 + Eccentricity * Math.Cos(trueAnomaly));

        /// <summary>The speed to the air at a true anomaly, m/s.</summary>
        public double Speed(double trueAnomaly)
        {
            var p = SemiMajorAxis * (1 - Eccentricity * Eccentricity);
            if (!(p > 0) || !(GravParameter > 0)) return 0;
            var r = Radius(trueAnomaly);
            var k = Math.Sqrt(GravParameter / p);
            var radial = k * Eccentricity * Math.Sin(trueAnomaly);
            var along = k * (1 + Eccentricity * Math.Cos(trueAnomaly));
            // the air moves east: of its speed the part along the vessel's way is ω r cos i, the part across the orbit's plane ω r sin i cos u
            var u = ArgumentOfPeriapsis + trueAnomaly;
            var air = BodySpin * r;
            var alongAir = along - air * Math.Cos(Inclination);
            var acrossAir = air * Math.Sin(Inclination) * Math.Cos(u);
            return Math.Sqrt(radial * radial + alongAir * alongAir + acrossAir * acrossAir);
        }
    }
}
