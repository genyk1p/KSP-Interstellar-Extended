using System;
using System.Linq;
using FNPlugin.Propulsion;
using FNPlugin.Propulsion.Core;
using KSP.Localization;
using UnityEngine;

namespace FNPlugin.Extensions
{
    public static class VesselExtension
    {
        //var vesselRegitBody = part.vessel.GetComponent<Rigidbody>();
        //vesselRegitBody.AddForce(part.vessel.velocityD.normalized * -dEffectiveOrbitalVesselDragInNewton * 1e-3, ForceMode.Force);
        //vesselRegitBody.AddForce(solarWindDirectionVector.normalized * -dSolarWindVesselForceInNewton * 1e-3, ForceMode.Force);

        /// <summary>
        /// Holds the direction SAS asks for while the vessel is on rails. Returns 1 when the vessel faces it (and turns the
        /// packed vessel exactly onto it), otherwise the cosine between the two — callers push only on 1.
        /// The facing is the control part's (<see cref="Vessel.ReferenceTransform"/>, what SAS and the navball hold), not the
        /// root part's: a root turned against the probe (quad coupler, decoupler, a re-rooted craft) read as "facing away",
        /// the engines silently never pushed on rails, and a forced turn spun the vessel engines-first (the main project
        /// todo/ion-warp-root-heading-tz.md). The requested direction is the one stock SAS holds in the navball's current
        /// mode (Orbit, Surface, Target). canDropOutOfTimeWarp: when the player's vessel is not facing (or has no SAS) during
        /// a real rails warp with the throttle up, say why and drop to ×1 — from the first steps of the warp (the game zeroes
        /// the throttle when the vessel goes on rails, the engine modules put it back in OnUpdate a frame later).
        /// How far off still counts as facing — <see cref="RailsBurnRules.Tolerance"/>: at high rates loose only for a vessel held on
        /// the direction in the step before. 0 for a pushing engine after the burn ended in this physics step (<see cref="RailsBurn"/>).
        /// </summary>
        public static double PersistHeading(this Vessel vessel, bool forceRotation = false, bool canDropOutOfTimeWarp = true, double tolerance = 0)
        {
            if (canDropOutOfTimeWarp && RailsBurn.EndedThisStep(vessel))
                return 0;

            if (tolerance <= 0)
            {
                // by the step of the rate the warp is going to: on rails fixedDeltaTime = 0.02 s × the current rate, which
                // ramps up over about a second of real time — taken as is, the tolerance on the first steps to ×5 was ~4°
                // instead of ~8°, and a vessel SAS held a few degrees off dropped out with "not facing"
                var stepTime = (double)TimeWarp.fixedDeltaTime;
                if (vessel.packed && TimeWarp.fetch != null && TimeWarp.WarpMode == TimeWarp.Modes.HIGH && TimeWarp.CurrentRate > 1)
                {
                    var targetRate = TimeWarp.fetch.warpRates[TimeWarp.CurrentRateIndex];
                    if (targetRate > TimeWarp.CurrentRate)
                        stepTime = stepTime / TimeWarp.CurrentRate * targetRate;
                }
                tolerance = RailsBurnRules.Tolerance(stepTime, RailsBurn.WasHeld(vessel));
            }

            var canPersistDirection = vessel.situation == Vessel.Situations.SUB_ORBITAL || vessel.situation == Vessel.Situations.ESCAPING || vessel.situation == Vessel.Situations.ORBITING;
            var sasIsActive = vessel.ActionGroups[KSPActionGroup.SAS];

            if (!canPersistDirection)
                return 0;

            if (!sasIsActive)
            {
                // no SAS — no thrust on rails; a pushing engine says so instead of a silent coast
                if (canDropOutOfTimeWarp && IsThrustWarp(vessel))
                    StopThrustWarp(Localizer.Format("#LOC_KSPIE_PersistHeading_NoSas")); //"Persistent Thrust stopped - SAS is off"
                return 0;
            }

            var requestedDirection = Vector3d.zero;
            var universalTime = Planetarium.GetUniversalTime();
            var vesselPosition = vessel.orbit.getPositionAtUT(universalTime);

            // the navball in Surface or Target mode: SAS holds other vectors there (stock VesselAutopilot.SetAutopilotSurface /
            // SetAutopilotTarget) — the same ones here, or the vessel SAS points reads as "not facing"
            var speedMode = FlightGlobals.speedDisplayMode;
            if (speedMode == FlightGlobals.SpeedDisplayModes.Target && vessel.targetObject == null)
                speedMode = FlightGlobals.SpeedDisplayModes.Orbit;
            if (speedMode != FlightGlobals.SpeedDisplayModes.Orbit)
            {
                var velocity = speedMode == FlightGlobals.SpeedDisplayModes.Surface
                    ? vessel.srf_velocity
                    : vessel.obt_velocity - vessel.targetObject.GetObtVelocity();
                switch (vessel.Autopilot.Mode)
                {
                    case VesselAutopilot.AutopilotMode.Prograde:
                        requestedDirection = velocity.normalized;
                        break;
                    case VesselAutopilot.AutopilotMode.Retrograde:
                        requestedDirection = -velocity.normalized;
                        break;
                    // stock names: in these modes "radial in" is the local up and "normal" the body's rotation axis
                    case VesselAutopilot.AutopilotMode.RadialIn:
                        requestedDirection = vessel.upAxis.normalized;
                        break;
                    case VesselAutopilot.AutopilotMode.RadialOut:
                        requestedDirection = -vessel.upAxis.normalized;
                        break;
                    case VesselAutopilot.AutopilotMode.Normal:
                        requestedDirection = vessel.mainBody.RotationAxis.normalized;
                        break;
                    case VesselAutopilot.AutopilotMode.Antinormal:
                        requestedDirection = -vessel.mainBody.RotationAxis.normalized;
                        break;
                }
            }

            // the Orbit navball mode, and the SAS modes that hold the same vector in every navball mode (manoeuvre, target)
            if (requestedDirection == Vector3d.zero)
            {
                switch (vessel.Autopilot.Mode)
                {
                    case VesselAutopilot.AutopilotMode.Prograde:
                        requestedDirection = vessel.obt_velocity.normalized;
                        break;
                    case VesselAutopilot.AutopilotMode.Retrograde:
                        requestedDirection = -vessel.obt_velocity.normalized;
                        break;
                    case VesselAutopilot.AutopilotMode.Maneuver:
                        // no node (deleted during the warp): no direction — the vessel keeps its facing, as stock SAS falls back to
                        // stability assist; it was turned prograde and pushed there
                        var node = vessel.patchedConicSolver == null ? null : vessel.patchedConicSolver.maneuverNodes.FirstOrDefault();
                        if (node != null)
                            requestedDirection = node.GetBurnVector(vessel.orbit).normalized;
                        break;
                    // as stock SAS: by the target's transform — a position target (MechJeb's landing or position target,
                    // stock PositionTarget) has no orbit, and GetOrbit() threw every physics step
                    case VesselAutopilot.AutopilotMode.Target:
                        if (vessel.targetObject != null)
                            requestedDirection = (vessel.targetObject.GetTransform().position - vessel.ReferenceTransform.position).normalized;
                        break;
                    case VesselAutopilot.AutopilotMode.AntiTarget:
                        if (vessel.targetObject != null)
                            requestedDirection = (vessel.ReferenceTransform.position - vessel.targetObject.GetTransform().position).normalized;
                        break;
                    case VesselAutopilot.AutopilotMode.Normal:
                        requestedDirection = Vector3.Cross(vessel.obt_velocity, (vesselPosition - vessel.mainBody.position)).normalized;
                        break;
                    case VesselAutopilot.AutopilotMode.Antinormal:
                        requestedDirection = -Vector3.Cross(vessel.obt_velocity, (vesselPosition - vessel.mainBody.position)).normalized;
                        break;
                    case VesselAutopilot.AutopilotMode.RadialIn:
                        requestedDirection = -Vector3.Cross(vessel.obt_velocity, Vector3.Cross(vessel.obt_velocity, (vesselPosition - vessel.mainBody.position))).normalized;
                        break;
                    case VesselAutopilot.AutopilotMode.RadialOut:
                        requestedDirection = Vector3.Cross(vessel.obt_velocity, Vector3.Cross(vessel.obt_velocity, (vesselPosition - vessel.mainBody.position))).normalized;
                        break;
                }
            }

            if (requestedDirection == Vector3d.zero) return 1;

            Vector3d facing = vessel.ReferenceTransform.up.normalized;
            var ratioHeadingVersusRequest = Vector3d.Dot(facing, requestedDirection);

            if (forceRotation || ratioHeadingVersusRequest > tolerance)
            {
                if (vessel.packed)
                {
                    // a world-space turn of the whole vessel that brings the control part onto the requested direction
                    // (SetRotation puts every part at rotation * orgRot, so the control part turns with the root)
                    vessel.transform.Rotate(
                        Quaternion.FromToRotation(facing, requestedDirection).eulerAngles,
                        Space.World);
                    vessel.SetRotation(vessel.transform.rotation);
                    RailsBurn.Held(vessel);
                }

                return 1;
            }
            else if (!canDropOutOfTimeWarp || !IsThrustWarp(vessel))
            {
                return ratioHeadingVersusRequest;
            }
            else
            {
                if (RailsBurn.EndedAtNode(vessel))
                    return ratioHeadingVersusRequest;

                // only the SAS modes with a direction (the switch above) get here; each has #LOC_KSPIE_PersistHeading_<mode>
                var directionName = Enum.GetName(typeof(VesselAutopilot.AutopilotMode), vessel.Autopilot.Mode);
                StopThrustWarp(Localizer.Format("#LOC_KSPIE_PersistHeading_NotFacing",
                    Localizer.Format("#LOC_KSPIE_PersistHeading_" + directionName))); //"Persistent Thrust stopped - vessel is not facing <mode>"

                return ratioHeadingVersusRequest;
            }
        }

        /// <summary>
        /// The player's vessel in a real rails warp with the throttle up. Only the active vessel: a dropped stage or another
        /// vessel within loading range is packed too and keeps the throttle and SAS it was left with — it must not stop the
        /// player's warp (it just does not push). Only rails (HIGH) warp: during physics warp vessels 350 m – 2.5 km away are
        /// packed at a rate above 1. Not the few packed frames of a vessel being loaded at ×1 (scene start, switching
        /// vessels): the rate is 1 there. Not a second engine in the same physics step after the first one stopped the warp:
        /// SetRate(0, true) sets the current rate to 1 at once, so the player sees one message, not one per engine.
        /// </summary>
        internal static bool IsThrustWarp(Vessel vessel)
        {
            return IsRailsWarp(vessel) && vessel.ctrlState.mainThrottle > 0;
        }

        /// <summary><see cref="IsThrustWarp"/> whatever the throttle.</summary>
        internal static bool IsRailsWarp(Vessel vessel)
        {
            return vessel.packed && vessel == FlightGlobals.ActiveVessel && TimeWarp.WarpMode == TimeWarp.Modes.HIGH && TimeWarp.CurrentRate > 1;
        }

        /// <summary>
        /// Message, log line and back to ×1. Cancels the stock "warp to" (node, orbit point, alarm) first: its coroutine raises
        /// the rate again after every physics step, and the warp would stutter with a new message each time. MechJeb's and
        /// kRPC's warp helpers raise it themselves and are not stopped by this.
        /// </summary>
        internal static void StopThrustWarp(string message)
        {
            ScreenMessages.PostScreenMessage(message, 5, ScreenMessageStyle.UPPER_CENTER);
            Debug.Log("[KSPI]: " + message);
            if (TimeWarp.fetch != null)
                TimeWarp.fetch.CancelAutoWarp();
            TimeWarp.SetRate(0, true);
        }
    }
}
