using System.Linq;
using FNPlugin.Extensions;
using FNPlugin.Propulsion.Core;
using KSP.Localization;
using UnityEngine;

namespace FNPlugin.Propulsion
{
    /// <summary>An engine that keeps the throttle for the time on rails and gives it back at ×1.</summary>
    public interface IRailsThrottle
    {
        /// <summary>The throttle was closed on rails: do not give the kept one back, and no thrust from the first step at ×1.</summary>
        void ForgetRailsThrottle();
    }

    /// <summary>
    /// The burn of the player's vessel on rails, shared by its engines (ModuleEnginesWarp, ElectricEngineControllerFX, Daedalus): they push one
    /// after another within a physics step, each changes the orbit at once. With SAS on the maneuver node the burn ends at the node.
    /// Before 2026-12-13 nothing ended it: a step at ×1000 is 20 s long, the engines pushed past the node, the rest of the maneuver
    /// pointed back, the vessel turned and pushed back, and so on until the propellant ran out (measured in the game: 2 700 units of
    /// xenon where 700 were enough); at lower rates the warp stopped with "not facing", the throttle still open, and at ×1 the engines
    /// pushed past the node. Now the step that would pass the node is shortened (<see cref="StepShare"/>), and when the maneuver is
    /// done, or the burn brings it no closer, or the vessel enters another sphere of influence, the warp stops with a message and the
    /// throttle closes (<see cref="Pushed"/>).
    /// Only the active vessel (others within loading range push too, and leave this state alone) and only a real rails warp
    /// (<see cref="VesselExtension.IsRailsWarp"/>): elsewhere every share is 1. Whatever the vessel's throttle: it is still 0 on the first
    /// step, and that step pushes too.
    /// </summary>
    internal static class RailsBurn
    {
        private const int IdleStepsToStop = 5;

        private static Vessel _vessel;
        private static float _pushedAt = -1;
        private static float _stoppedAt = -1;
        private static Vessel _heldVessel;
        private static VesselAutopilot.AutopilotMode _heldMode;
        private static float _heldAt = -1;
        private static CelestialBody _body;
        private static ManeuverNode _node;
        private static RailsBurnProgress _progress;
        private static double _leftBefore;

        /// <summary>An engine of the vessel pushed in this physics step or in the one before (Time.fixedTime: real seconds, 0.02 s a step
        /// at any rails rate).</summary>
        public static bool Pushing(Vessel vessel)
        {
            return vessel == _vessel && IsLastStep(_pushedAt);
        }

        private static bool IsLastStep(float fixedTime)
        {
            return Time.fixedTime >= fixedTime && Time.fixedTime - fixedTime < 1.5f * Time.fixedDeltaTime;
        }

        /// <summary>
        /// PersistHeading held the vessel on the direction of its present SAS mode in this physics step or in the one before. Any caller
        /// counts — an engine that pushes, one that does not, FNPersistentRotation — and none may turn a vessel that was not: an idle
        /// engine turned a vessel facing away, and the next one found it facing and pushed. A vessel other than the active one: always.
        /// </summary>
        public static bool WasHeld(Vessel vessel)
        {
            return vessel != FlightGlobals.ActiveVessel
                   || vessel == _heldVessel && vessel.Autopilot.Mode == _heldMode && IsLastStep(_heldAt);
        }

        public static void Held(Vessel vessel)
        {
            if (vessel != FlightGlobals.ActiveVessel)
                return;
            _heldVessel = vessel;
            _heldMode = vessel.Autopilot.Mode;
            _heldAt = Time.fixedTime;
        }

        /// <summary>The burn ended in this physics step: the vessel's other engines (and Daedalus' other parts of the step) do not push.</summary>
        public static bool EndedThisStep(Vessel vessel)
        {
            return vessel == _vessel && Time.fixedTime == _stoppedAt;
        }

        /// <summary>
        /// The share of its step an engine may push, <paramref name="stepDeltaV"/> m/s being the whole. Called after PersistHeading let
        /// the engine push, before it takes propellant; <see cref="Pushed"/> follows. 0 — the burn ended here: no push.
        /// </summary>
        public static double StepShare(Vessel vessel, double stepDeltaV)
        {
            if (vessel != FlightGlobals.ActiveVessel)
                return 1;
            var node = NodeOf(vessel);
            if (node == null || !VesselExtension.IsRailsWarp(vessel))
            {
                _node = null;
                return 1;
            }
            _leftBefore = node.GetBurnVector(vessel.orbit).magnitude;
            if (node != _node || !Pushing(vessel))
            {
                _node = node;
                _body = vessel.orbit.referenceBody;
                _progress = new RailsBurnProgress(_leftBefore);
            }
            else if (vessel.orbit.referenceBody != _body)
            {
                // stock lays the flight plan anew from the node's whole delta-v: what was burnt is forgotten
                End(vessel, "#LOC_KSPIE_RailsBurn_NewSphere", _leftBefore); //"Thrust warp stopped - another sphere of influence: plan the rest of the maneuver anew; throttle closed"
                return 0;
            }
            return RailsBurnRules.StepShare(stepDeltaV, _leftBefore);
        }

        /// <summary>The engine changed the orbit by <paramref name="deltaV"/> m/s, <paramref name="share"/> of its step.</summary>
        public static void Pushed(Vessel vessel, double deltaV, double share)
        {
            if (vessel != FlightGlobals.ActiveVessel)
                return;
            _vessel = vessel;
            _pushedAt = Time.fixedTime;
            if (_node == null || _node != NodeOf(vessel))
                return;
            var left = _node.GetBurnVector(vessel.orbit).magnitude;
            if (share < 1)
            {
                if (RailsBurnRules.Done(_leftBefore, left))
                    EndAtNode(vessel, left);
                return;
            }
            _progress.Pushed(deltaV, left);
            if (_progress.NoCloser)
                EndAtNode(vessel, left);
        }

        private static void EndAtNode(Vessel vessel, double left)
        {
            End(vessel, RailsBurnRules.Reached(_progress.First, left)
                ? "#LOC_KSPIE_RailsBurn_Done" //"Maneuver done, <<1>> m/s left: warp stopped, throttle closed"
                : "#LOC_KSPIE_RailsBurn_NoCloser", left); //"Thrust warp stopped - the burn brings the maneuver no closer, <<1>> m/s left; throttle closed"
        }

        /// <summary>
        /// The direction to the node swung away from the vessel while the engines pushed: usually what is left is about a step's push,
        /// across the way it was (or the player moved the node). The burn ends as at the node, not as "not facing" with the throttle
        /// open. False: no such burn.
        /// </summary>
        public static bool EndedAtNode(Vessel vessel)
        {
            if (_node == null || !Pushing(vessel) || _node != NodeOf(vessel))
                return false;
            EndAtNode(vessel, _node.GetBurnVector(vessel.orbit).magnitude);
            return true;
        }

        /// <summary>
        /// An ignited engine with the throttle open and no thrust on rails used to coast on in silence: its reactor or battery is out,
        /// or it flamed out before the warp (the stock module then holds its own throttle at 0). Several steps in a row, so that the
        /// first steps of a warp do not count, and only when no other engine of the vessel pushes: a spare engine left on does not
        /// stop the burn. The player's throttle is asked, not only the vessel's: the game closes the latter when the vessel goes on rails,
        /// and only an engine that pushes opens it again.
        /// </summary>
        public static void NoThrust(Vessel vessel, Part part, ModuleEngines engine, ref int idleSteps)
        {
            if (!engine.EngineIgnited || !(engine.thrustPercentage > 0) || Pushing(vessel) || !VesselExtension.IsRailsWarp(vessel)
                || !(vessel.ctrlState.mainThrottle > 0 || FlightInputHandler.state.mainThrottle > 0))
            {
                idleSteps = 0;
                return;
            }
            if (++idleSteps < IdleStepsToStop)
                return;
            idleSteps = 0;
            VesselExtension.StopThrustWarp(Localizer.Format("#LOC_KSPIE_RailsBurn_NoThrust", part.partInfo.title)); //"Thrust warp stopped - <<1>> gives no thrust: out of power or propellant. To coast, close the throttle"
        }

        /// <summary>The node SAS holds; null — another SAS mode, or no node.</summary>
        private static ManeuverNode NodeOf(Vessel vessel)
        {
            if (vessel.Autopilot.Mode != VesselAutopilot.AutopilotMode.Maneuver || vessel.patchedConicSolver == null)
                return null;
            return vessel.patchedConicSolver.maneuverNodes.FirstOrDefault();
        }

        private static void End(Vessel vessel, string message, double left)
        {
            _stoppedAt = Time.fixedTime;
            _node = null;
            VesselExtension.StopThrustWarp(Localizer.Format(message, left.ToString("0.0")));
            // the engines give the throttle kept for the warp back at ×1, and would push past the node there
            vessel.ctrlState.mainThrottle = 0;
            FlightInputHandler.state.mainThrottle = 0;
            foreach (var engine in vessel.FindPartModulesImplementing<IRailsThrottle>())
                engine.ForgetRailsThrottle();
        }
    }
}
