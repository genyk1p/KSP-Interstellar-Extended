using System;
using System.Collections.Generic;

namespace FNPlugin.Background.Core
{
    /// <summary>A receiver bandwidth converter: the wavelengths it takes and its efficiencies (0..1) in electric and thermal mode.</summary>
    public sealed class BeamBand
    {
        public double MinimumWavelength;
        public double MaximumWavelength;
        public double ElectricEfficiency;
        public double ThermalEfficiency;
    }

    /// <summary>One wavelength a transmitter sends and its own way to the receiver.</summary>
    public sealed class IncomingBeam
    {
        public double Wavelength;
        /// <summary>Power at the transmitter, MW (KSPIE keeps kW).</summary>
        public double PowerMW;
        /// <summary>Efficiency of the best route of this wavelength (distance, facing, atmosphere).</summary>
        public double RouteEfficiency = 1;
        /// <summary>Smallest relay capacity on that route, MW; +∞ for a direct link.</summary>
        public double RelayCapacityMW = double.PositiveInfinity;
    }

    /// <summary>What a receiver takes from one transmitter.</summary>
    public struct BeamIntake
    {
        /// <summary>Power after the receiver's band efficiency, MW (summed into total_beamed_power).</summary>
        public double ReceivedMW;
        /// <summary>
        /// Power at the receiver's input, before its efficiency, MW (AvailablePower, shown in the receiver's window): what is gone from the
        /// beam for the other receivers. Upstream took <see cref="ReceivedMW"/> off, so that several receivers got more than the beam had.
        /// </summary>
        public double InputMW;
        /// <summary>Waste heat of the conversion at full use, MW.</summary>
        public double ConversionHeatMW;
        /// <summary>The wavelengths taken; null when none.</summary>
        public List<double> Wavelengths;
    }

    /// <summary>
    /// Beamed power received from one transmitter, for a loaded receiver (BeamedPowerReceiver.CalculateInputPower) and an unloaded one
    /// (BackgroundBeams): for every wavelength the transmitter sends, its own route, the receiver's band for it, the relays' capacity, what the
    /// other receivers left and what the receiver can still take.
    /// </summary>
    public static class BeamReception
    {
        /// <param name="beams">The transmitter's wavelengths that have a route to the receiver.</param>
        /// <param name="transmitMW">What the transmitter sends on all of them, MW.</param>
        /// <param name="usedByOthersMW">What the other receivers take of it (<see cref="BeamIntake.InputMW"/>).</param>
        /// <param name="bands">The receiver's bands; a wavelength outside all of them is not received.</param>
        /// <param name="thermalMode">Thermal or electric efficiencies.</param>
        /// <param name="capacityMW">What the receiver can still take, MW received: its limit less what it got from the transmitters before.</param>
        public static BeamIntake FromTransmitter(IList<IncomingBeam> beams, double transmitMW, double usedByOthersMW, IList<BeamBand> bands,
            bool thermalMode, double capacityMW)
        {
            var intake = new BeamIntake();
            if (beams == null || bands == null || bands.Count == 0) return intake;
            var transmit = Clean(transmitMW);
            var used = Clean(usedByOthersMW);
            var room = Clean(capacityMW);

            foreach (var beam in beams)
            {
                if (beam == null) continue;
                var band = Find(bands, beam.Wavelength);
                if (band == null) continue;
                var efficiency = Clamp01(thermalMode ? band.ThermalEfficiency : band.ElectricEfficiency);
                if (!(efficiency > 0)) continue;

                // a relay's capacity is counted as if all that the others take went through it too
                var relayCapacity = double.IsNaN(beam.RelayCapacityMW) || beam.RelayCapacityMW < 0 ? 0 : beam.RelayCapacityMW;
                var left = Math.Min(transmit, relayCapacity) - used;
                var input = Math.Min(left, Math.Min(Clean(beam.PowerMW) * Clamp01(beam.RouteEfficiency), room / efficiency));
                if (!(input > 0)) continue;

                var received = input * efficiency;
                used += input;
                room = Math.Max(0, room - received);
                intake.InputMW += input;
                intake.ReceivedMW += received;
                // thermal mode: the loss is small, the heat itself is the product. Electric: all that did not become electricity (upstream
                // multiplied by the efficiency twice and the rest of the beam vanished)
                intake.ConversionHeatMW += thermalMode ? 0.05 * received * (1 - efficiency) : input - received;
                (intake.Wavelengths ?? (intake.Wavelengths = new List<double>())).Add(beam.Wavelength);
            }
            return intake;
        }

        private static BeamBand Find(IList<BeamBand> bands, double wavelength)
        {
            foreach (var band in bands)
                if (band != null && wavelength >= band.MinimumWavelength && wavelength <= band.MaximumWavelength)
                    return band;
            return null;
        }

        private static double Clean(double value) => double.IsNaN(value) || double.IsInfinity(value) || value < 0 ? 0 : value;

        private static double Clamp01(double value) => double.IsNaN(value) ? 0 : value < 0 ? 0 : value > 1 ? 1 : value;
    }
}
