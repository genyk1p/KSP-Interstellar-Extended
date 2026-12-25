using System;
using System.Collections.Generic;
using System.Linq;
using FNPlugin.Background.Core;
using UnityEngine;
using FNPlugin.Extensions;
using FNPlugin.Constants;

namespace FNPlugin.Beamedpower
{
    public static class InterstellarBeamedPowerHelper
    {
        private static double ComputeSpotSize(WaveLengthData waveLengthData, double distanceToSpot, double transmitterAperture, double apertureMultiplier = 1)
        {
            if (transmitterAperture == 0)
                transmitterAperture = 1;

            if (waveLengthData.wavelength == 0)
                waveLengthData.wavelength = 1;

            var effectiveAperureBonus = waveLengthData.wavelength >= 0.001
                ? 10 * apertureMultiplier
                : apertureMultiplier;

            var spotsize = (PluginSettings.Config.SpotsizeMult * distanceToSpot * waveLengthData.wavelength) / (transmitterAperture * effectiveAperureBonus);

            return spotsize;
        }

        private static double ComputeDistanceFacingEfficiency(double spotSizeDiameter, double facingFactor, double diameter, double facingEfficiencyExponent = 1, double spotsizeNormalizationExponent = 1)
        {
            if (spotSizeDiameter <= 0
                || Double.IsInfinity(spotSizeDiameter)
                || Double.IsNaN(spotSizeDiameter)
                || facingFactor <= 0
                || diameter <= 0)
                return 0;

            var effectiveDistanceFacingEfficiency = Math.Pow(facingFactor, facingEfficiencyExponent) * Math.Pow(Math.Min(1, diameter * facingFactor / spotSizeDiameter), spotsizeNormalizationExponent);

            return effectiveDistanceFacingEfficiency;
        }

        private static double ComputeFacingFactor(Vessel transmitterVessel, IBeamedPowerReceiver receiver)
        {
            if (transmitterVessel == null)
                return 0;

            // return if no recieval is possible
            if (receiver.HighSpeedAtmosphereFactor == 0 && !receiver.CanBeActiveInAtmosphere)
                return 0;
            return ComputeFacingFactor(transmitterVessel.GetVesselPos(), receiver);
        }

        private static double ComputeFacingFactor(Vector3d transmitPosition, IBeamedPowerReceiver receiver)
        {
            if (receiver.Vessel == null)
                return 0;

            Vector3d directionVector = (transmitPosition - receiver.Vessel.GetVesselPos()).normalized;
            // fork: an unloaded receiver (background step A3) has no part transform; it gives its saved orientation
            var oriented = receiver as IBeamedPowerReceiverOrientation;
            var receiverTransform = oriented == null ? new ReceiverAxes(receiver.Part.transform) : new ReceiverAxes(oriented);

            double facingFactor;
            switch (receiver.ReceiverType)
            {
                case 0:
                    //Scale energy reception based on angle of reciever to transmitter from top
                    facingFactor = Math.Max(0, Vector3d.Dot(receiverTransform.up, directionVector));
                    break;
                case 1:
                    // recieve from sides
                    facingFactor = Math.Min(1 - Math.Abs(Vector3d.Dot(receiverTransform.up, directionVector)), 1);
                    break;
                case 2:
                    // get the best result of inline and directed reciever
                    facingFactor = Math.Min(1 - Math.Abs(Vector3d.Dot(receiverTransform.up, directionVector)), 1);
                    break;
                case 3:
                    //Scale energy reception based on angle of reciever to transmitter from back
                    facingFactor = Math.Max(0, -Vector3d.Dot(receiverTransform.forward, directionVector));
                    break;
                case 4:
                    // used by single pivoting solar arrays
                    facingFactor = Math.Min(1 - Math.Abs(Vector3d.Dot(receiverTransform.right, directionVector)), 1);
                    break;
                case 5:
                    //Scale energy reception based on angle of reciever to transmitter from bottom
                    facingFactor = Math.Max(0, -Vector3d.Dot(receiverTransform.up, directionVector));
                    break;
                case 6:
                    facingFactor = Math.Min(1, Math.Abs(Vector3d.Dot(receiverTransform.forward, directionVector)));
                    break;
                case 7:
                    //Scale energy reception based on angle of reciever to transmitter from top or bottom
                    facingFactor = Math.Max(0, Math.Abs(Vector3d.Dot(receiverTransform.up, directionVector)));
                    break;
                case 8:
                    // used by single pivoting solar arrays
                    facingFactor = Math.Min(1 - Math.Abs(Vector3d.Dot(receiverTransform.forward, directionVector)), 1);
                    break;
                case 9:
                    facingFactor = 1;
                    break;
                default:
                    //Scale energy reception based on angle of reciever to transmitter from top
                    facingFactor = Math.Max(0, Vector3d.Dot(receiverTransform.up, directionVector));
                    break;
            }

            if (facingFactor > receiver.FacingThreshold)
                facingFactor = Math.Pow(facingFactor, receiver.FacingSurfaceExponent);
            else
                facingFactor = 0;

            if (receiver.ReceiverType == 2)
                facingFactor = Math.Max(facingFactor, Math.Round(0.4999 + Math.Max(0, Vector3d.Dot(receiverTransform.up, directionVector))));

            return receiver.CanBeActiveInAtmosphere ? facingFactor : receiver.HighSpeedAtmosphereFactor * facingFactor;
        }

        /// <summary>The receiver's axes in world space: from its part, or from an unloaded receiver's saved orientation.</summary>
        private struct ReceiverAxes
        {
            public readonly Vector3d up, forward, right;

            public ReceiverAxes(Transform transform)
            {
                up = transform.up;
                forward = transform.forward;
                right = transform.right;
            }

            public ReceiverAxes(IBeamedPowerReceiverOrientation orientation)
            {
                up = orientation.Up;
                forward = orientation.Forward;
                right = orientation.Right;
            }
        }

        private static double ComputeVisibilityAndDistance(VesselRelayPersistence relay, Vessel targetVessel)
        {
            if (targetVessel == null)
                return -1;

            var result = relay.Vessel.HasLineOfSightWith(targetVessel, 0)
                ? Vector3d.Distance(relay.Vessel.GetVesselPos(), targetVessel.GetVesselPos())
                : -1;

            return result;
        }

        private static double ComputeDistance(Vessel v1, Vessel v2)
        {
            if (v1 == null || v2 == null)
                return 0;

            return Vector3d.Distance(v1.GetVesselPos(), v2.GetVesselPos());
        }

        private static double GetAtmosphericEfficiency(double transmitterPresure, double recieverPressure, double waveLengthAbsorbtion, double distanceInMeter, Vessel recieverVessel, Vessel transmitterVessel)
        {
            // if both in space, efficiency is 100%
            if (transmitterPresure <= 0 && recieverPressure <= 0)
                return 1;

            var atmosphereDepthInMeter = Math.Max(transmitterVessel.mainBody.atmosphereDepth, recieverVessel.mainBody.atmosphereDepth);

            // calculate the weighted distance a signal
            double atmosphericDistance;
            if (recieverVessel.mainBody == transmitterVessel.mainBody)
            {
                double recieverAltitudeModifier = atmosphereDepthInMeter > 0 && recieverVessel.altitude > atmosphereDepthInMeter ? atmosphereDepthInMeter / recieverVessel.altitude : 1;
                double transmitterAltitudeModifier = atmosphereDepthInMeter > 0 && transmitterVessel.altitude > atmosphereDepthInMeter ? atmosphereDepthInMeter / transmitterVessel.altitude : 1;
                atmosphericDistance = transmitterAltitudeModifier * recieverAltitudeModifier * distanceInMeter;
            }
            else
            {
                var altitudeModifier = transmitterPresure > 0 && recieverPressure > 0 && transmitterVessel.mainBody.atmosphereDepth > 0 && recieverVessel.mainBody.atmosphereDepth > 0
                    ? Math.Max(0, 1 - transmitterVessel.altitude / transmitterVessel.mainBody.atmosphereDepth)
                    + Math.Max(0, 1 - recieverVessel.altitude / recieverVessel.mainBody.atmosphereDepth)
                    : 1;

                atmosphericDistance = altitudeModifier * atmosphereDepthInMeter;
            }

            var absortionRatio = atmosphericDistance * Math.Sqrt((transmitterPresure * transmitterPresure) + (recieverPressure * recieverPressure)) / atmosphereDepthInMeter * waveLengthAbsorbtion;

            return Math.Exp(-absortionRatio);
        }

        /// <summary>
        /// The transmitters the receiver can take a beam of, and for each the best route of every wavelength it sends (the most efficient first);
        /// the relays of a route start with the one the receiver sees.
        /// Fork, rewritten: upstream kept one route per transmitter, of its best wavelength, and gave all its power that efficiency; a relay counted
        /// the spot by its own wavelength and two mirrors on one satellite passed nothing on; a transmitter or relay in sight that the receiver did
        /// not face was not looked for through (other) relays.
        /// </summary>
        public static IDictionary<VesselMicrowavePersistence, IList<KeyValuePair<MicrowaveRoute, IList<VesselRelayPersistence>>>> GetConnectedTransmitters(IBeamedPowerReceiver receiver)
        {
            var result = new Dictionary<VesselMicrowavePersistence, IList<KeyValuePair<MicrowaveRoute, IList<VesselRelayPersistence>>>>();
            if (receiver.Vessel == null) return result;

            // not from the receiver's own vessel
            var transmitters = BeamedPowerSources.instance.globalTransmitters.Values.Cast<VesselMicrowavePersistence>()
                .Where(t => t.HasPower && t.Vessel != null && t.Vessel != receiver.Vessel).ToList();
            if (transmitters.Count == 0) return result;
            var relays = BeamedPowerSources.instance.globalRelays.Values.Cast<VesselRelayPersistence>()
                .Where(r => r.IsActive && r.Vessel != null && r.Vessel != receiver.Vessel).ToList();

            var receiverPressure = Pressure(receiver.Vessel);
            var transmitterPressure = transmitters.Select(t => Pressure(t.Vessel)).ToArray();
            var relayPressure = relays.Select(r => Pressure(r.Vessel)).ToArray();
            var transmitterFacing = transmitters.Select(t => receiver.Vessel.HasLineOfSightWith(t.Vessel) ? ComputeFacingFactor(t.Vessel, receiver) : 0).ToArray();
            var relayFacing = relays.Select(r => receiver.Vessel.HasLineOfSightWith(r.Vessel) ? ComputeFacingFactor(r.Vessel, receiver) : 0).ToArray();
            var relayDistance = relays.Select(r => ComputeDistance(receiver.Vessel, r.Vessel)).ToArray();

            // distances between relays and to the transmitters, −1 out of sight; found when first needed
            var betweenRelays = new double?[relays.Count, relays.Count];
            double Between(int a, int b)
            {
                if (betweenRelays[a, b] == null)
                    betweenRelays[a, b] = betweenRelays[b, a] = ComputeVisibilityAndDistance(relays[a], relays[b].Vessel);
                return betweenRelays[a, b].Value;
            }
            var toTransmitters = new double?[relays.Count, transmitters.Count];

            var waves = transmitters.SelectMany((t, index) => t.SupportedTransmitWavelengths.Select(wave => new { index, wave }))
                .Where(m => m.wave.nuclearPower + m.wave.solarPower > 0 && !m.wave.wavelength.NotWithin(receiver.MaximumWavelength, receiver.MinimumWavelength));

            // the way through the relays is the same for the transmitters of one wave
            foreach (var group in waves.GroupBy(m => new { m.wave.wavelength, m.wave.atmosphericAbsorption }))
            {
                var wave = group.First().wave;
                var mirrors = relays.Select(r => Passing(r, wave.wavelength)).ToArray();
                var toReceiver = new double[relays.Count];
                for (var r = 0; r < relays.Count; r++)
                    if (mirrors[r] != null && relayFacing[r] > 0)
                        toReceiver[r] = ComputeDistanceFacingEfficiency(ComputeSpotSize(wave, relayDistance[r], mirrors[r].Aperture), relayFacing[r],
                                receiver.Diameter, receiver.FacingEfficiencyExponent, receiver.SpotsizeNormalizationExponent)
                            * GetAtmosphericEfficiency(relayPressure[r], receiverPressure, wave.atmosphericAbsorption, relayDistance[r], receiver.Vessel, relays[r].Vessel);

                BeamPaths.Solve(toReceiver, (from, to) =>
                {
                    if (mirrors[from] == null || mirrors[to] == null) return 0;
                    var distance = Between(from, to);
                    return distance <= 0 ? 0 : LegToRelay(wave, distance, mirrors[from].Aperture, relays[from].Vessel, relayPressure[from], relays[to].Vessel, mirrors[to].Diameter, relayPressure[to]);
                }, out var relayEfficiency, out var next);

                foreach (var sent in group)
                {
                    var transmitter = transmitters[sent.index];
                    // of the transmitters of this wave alone: a small laser beside a dish narrowed the dish's beam (and got the dish's own)
                    var aperture = sent.wave.apertureSum / Math.Sqrt(Math.Max(1, sent.wave.count));
                    var bestRelay = BeamPaths.Receiver;
                    double best = 0, spotsize = 0, lastDistance = 0;

                    if (transmitterFacing[sent.index] > 0)
                    {
                        lastDistance = ComputeDistance(receiver.Vessel, transmitter.Vessel);
                        spotsize = ComputeSpotSize(wave, lastDistance, aperture, receiver.ApertureMultiplier);
                        best = ComputeDistanceFacingEfficiency(spotsize, transmitterFacing[sent.index], receiver.Diameter, receiver.FacingEfficiencyExponent, receiver.SpotsizeNormalizationExponent)
                            * GetAtmosphericEfficiency(transmitterPressure[sent.index], receiverPressure, wave.atmosphericAbsorption, lastDistance, receiver.Vessel, transmitter.Vessel);
                    }

                    for (var r = 0; r < relays.Count; r++)
                    {
                        if (!(relayEfficiency[r] > best)) continue;     // no leg is above 1
                        if (toTransmitters[r, sent.index] == null)
                            toTransmitters[r, sent.index] = ComputeVisibilityAndDistance(relays[r], transmitter.Vessel);
                        var distance = toTransmitters[r, sent.index].Value;
                        if (distance <= 0) continue;
                        var efficiency = relayEfficiency[r] * LegToRelay(wave, distance, aperture, transmitter.Vessel, transmitterPressure[sent.index], relays[r].Vessel, mirrors[r].Diameter, relayPressure[r]);
                        if (!(efficiency > best)) continue;
                        best = efficiency;
                        bestRelay = r;
                        lastDistance = distance;
                        spotsize = ComputeSpotSize(wave, distance, aperture);
                    }
                    if (!(best > 0)) continue;

                    var chain = BeamPaths.Chain(bestRelay, next);
                    var facing = chain.Count > 0 ? relayFacing[chain[0]] : transmitterFacing[sent.index];
                    var length = lastDistance;
                    for (var c = 0; c < chain.Count; c++)
                        length += c == 0 ? relayDistance[chain[0]] : Between(chain[c], chain[c - 1]);

                    if (!result.TryGetValue(transmitter, out var routes))
                        result[transmitter] = routes = new List<KeyValuePair<MicrowaveRoute, IList<VesselRelayPersistence>>>();
                    var place = 0;
                    while (place < routes.Count && routes[place].Key.Efficiency >= best) place++;
                    routes.Insert(place, new KeyValuePair<MicrowaveRoute, IList<VesselRelayPersistence>>(
                        new MicrowaveRoute(best, length, facing, spotsize, sent.wave), chain.Select(c => relays[c]).ToList()));
                }
            }
            return result;
        }

        /// <summary>The transmitter's beams as they come to the receiver, one for each route of <see cref="GetConnectedTransmitters"/>.</summary>
        public static List<IncomingBeam> Beams(VesselMicrowavePersistence transmitter, IEnumerable<KeyValuePair<MicrowaveRoute, IList<VesselRelayPersistence>>> routes)
        {
            var sun = transmitter.SolarFactor();
            return routes.Select(route => new IncomingBeam
            {
                Wavelength = route.Key.WaveLength,
                PowerMW = (route.Key.WavelengthData.nuclearPower + route.Key.WavelengthData.solarPower * sun) * 0.001,
                RouteEfficiency = route.Key.Efficiency,
                RelayCapacityMW = route.Value.Count > 0 ? route.Value.Min(m => Passing(m, route.Key.WaveLength)?.CapacityMW ?? 0) : double.PositiveInfinity
            }).ToList();
        }

        private static double Pressure(Vessel vessel) => FlightGlobals.getStaticPressure(vessel.GetVesselPos()) / GameConstants.EarthAtmospherePressureAtSeaLevel;

        /// <summary>The mirrors and dishes of a relay that pass one wave, together.</summary>
        private sealed class RelayMirrors
        {
            public double Aperture, Diameter, CapacityMW;
        }

        /// <summary>Those of the relay's mirrors and dishes that pass the wave on (a satellite may carry several, with a gap between their ranges); null — none.</summary>
        private static RelayMirrors Passing(VesselRelayPersistence relay, double wavelength)
        {
            var passing = relay.SupportedTransmitWavelengths.Where(m => wavelength >= m.minWavelength && wavelength <= m.maxWavelength).ToList();
            var count = passing.Sum(m => m.count);
            if (count == 0) return null;
            var aperture = passing.Sum(m => m.apertureSum) / Math.Sqrt(count);
            var diameter = passing.Sum(m => m.diameterSum) / count;
            return new RelayMirrors { Aperture = aperture, Diameter = diameter > 0 ? diameter : aperture, CapacityMW = passing.Sum(m => m.powerCapacity) };
        }

        private static double LegToRelay(WaveLengthData wave, double distance, double aperture, Vessel from, double fromPressure, Vessel relay, double diameter, double relayPressure) =>
            ComputeDistanceFacingEfficiency(ComputeSpotSize(wave, distance, aperture), 1, diameter)
            * GetAtmosphericEfficiency(fromPressure, relayPressure, wave.atmosphericAbsorption, distance, relay, from);
    }
}
