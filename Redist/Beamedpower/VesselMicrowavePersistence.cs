using System;
using System.Collections.Generic;
using FNPlugin.Redist;
using FNPlugin.Extensions;
using UnityEngine;

namespace FNPlugin.Beamedpower
{
    public class VesselMicrowavePersistence : IVesselMicrowavePersistence
    {
        Vessel vessel;
        private bool isactive;

        private double aperture;
        private double nuclear_power;
        private double solar_power;
        private double power_capacity;

        private CelestialBody localStar;
        public CelestialBody LocalStar
        {
            get
            {
                if (localStar == null)
                {
                    localStar = vessel.GetLocalStar();
                }
                return localStar;
            }
        }

        public VesselMicrowavePersistence(Vessel vessel)
        {
            this.vessel = vessel;
            SupportedTransmitWavelengths = new List<WaveLengthData>();
        }

        public bool HasPower
        {
            get
            {
                return nuclear_power > 0 || solar_power > 0;
            }
        }

        /// <summary>
        /// Fork: the distance to the star, m, at which <see cref="SolarPower"/> was measured; 0 — it is measured now, on a loaded vessel.
        /// </summary>
        public double SolarDistance { get; set; }

        /// <summary>
        /// Fork: how much of <see cref="SolarPower"/> there is now: 0 in shadow; on an unloaded vessel it follows the distance to the star. Upstream
        /// divided by the square of the distance over the orbit of stock Kerbin; the panels had counted the distance already.
        /// </summary>
        public double SolarFactor()
        {
            if (!vessel.LineOfSightToSun(LocalStar)) return 0;
            if (!(SolarDistance > 0)) return 1;
            var now = Vector3d.Distance(vessel.GetVesselPos(), LocalStar.position);
            return now > 0 ? SolarDistance * SolarDistance / (now * now) : 1;
        }

        public double getAvailablePowerInKW()
        {
            var power = nuclear_power + (solar_power > 0.001 ? solar_power * SolarFactor() : 0);
            return Math.Min(1000 * power_capacity, power);
        }

        public double getAvailablePowerInMW()
        {
            return getAvailablePowerInKW()/1000;
        }

        public Vessel Vessel
        {
            get { return this.vessel; }
        }

        public bool IsActive
        {
            get { return this.isactive; }
            set { this.isactive = value; }
        }

        public double SolarPower
        {
            get { return this.solar_power; }
            set { this.solar_power = value; }
        }

        public double NuclearPower
        {
            get { return this.nuclear_power; }
            set { this.nuclear_power = value; }
        }

        public double Aperture
        {
            get { return aperture != 0 ? this.aperture : 5; }
            set { this.aperture = value; }
        }

        public double PowerCapacity
        {
            get { return power_capacity != 0 ? this.power_capacity : 2; }
            set { this.power_capacity = value; }
        }

        public List<WaveLengthData> SupportedTransmitWavelengths { get; private set; }
    }
}
