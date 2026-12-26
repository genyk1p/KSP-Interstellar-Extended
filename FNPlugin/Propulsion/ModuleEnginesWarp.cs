using System;
using System.Collections.Generic;
using FNPlugin.Extensions;
using FNPlugin.Propulsion.Core;
using KSP.Localization;
using UnityEngine;

namespace FNPlugin.Propulsion
{
    public class ModuleEnginesThermalNozzle : ModuleEnginesWarp { }

    public class ModuleEnginesMagneticNozzle : ModuleEnginesWarp { }

    public class ModuleEnginesWarp : ModuleEnginesFX, IRailsThrottle
    {
        [KSPField(isPersistant = true)]
        bool IsForceActivated;

        [KSPField] public double GThreshold = 15;
        [KSPField] public string propellant1 = "LqdHydrogen";
        [KSPField] public string propellant2;
        [KSPField] public string propellant3;
        [KSPField] public string propellant4;

        [KSPField] public double ratio1 = 1;
        [KSPField] public double ratio2;
        [KSPField] public double ratio3;
        [KSPField] public double ratio4;

        [KSPField] public double demandMass;
        [KSPField] public double remainingMass;

        [KSPField] public double fuelRatio;
        [KSPField] private double averageDensityInTonPerLiter;
        [KSPField] private double massPropellantRatio;
        [KSPField] private double ratioSumWithoutMass;

        [KSPField] public double massDelta;
        [KSPField] public double deltaV;

        /// <summary>
        /// Set by a patch that puts this module in place of a stock ModuleEnginesFX (local modification № 29,
        /// GameData/zzz_IonWarpThrust: the stock ion engine): the Kerbalism planner then counts the engine's propellants as it
        /// did for the stock module (<see cref="PlannerUpdate"/>). Off for KSPI's own engines, which the planner never counted.
        /// </summary>
        [KSPField] public bool plannerAsStockEngine;

        [KSPField(guiActive = false, guiName = "#LOC_KSPIE_ModuleEnginesWarp_MassFlow")]//Mass Flow
        public double requestedFlow;
        [KSPField(guiActive = true, guiName = "#autoLOC_6001377", guiUnits = "#autoLOC_7001408", guiFormat = "F6")]
        public double thrust_d;

        private Transform _engineThrustTransform;
        private Vector3d _engineThrustTransformUp;

        private int _vesselChangedSoiCountdown;

        private double _realIsp;
        private double _thrustPersistent;
        private double _throttlePersistent;
        private double _ratioHeadingVersusRequest;
        private double _totalMassVessel;

        private double fuelWithMassPercentage1;
        private double fuelWithMassPercentage2;
        private double fuelWithMassPercentage3;
        private double fuelWithMassPercentage4;

        private double masslessFuelPercentage1;
        private double masslessFuelPercentage2;
        private double masslessFuelPercentage3;
        private double masslessFuelPercentage4;

        private double fuelRequestAmount1;
        private double fuelRequestAmount2;
        private double fuelRequestAmount3;
        private double fuelRequestAmount4;

        private double consumedPropellant1;
        private double consumedPropellant2;
        private double consumedPropellant3;
        private double consumedPropellant4;

        private PartResourceDefinition propellantResourceDefinition1;
        private PartResourceDefinition propellantResourceDefinition2;
        private PartResourceDefinition propellantResourceDefinition3;
        private PartResourceDefinition propellantResourceDefinition4;

        // Are we transitioning from timewarp to realtime?
        private bool _warpToReal;

        // The last physics step on rails pushed the vessel (orbit.Perturb), and the plume's power for it: DeactivateLoopingFX
        // keeps the engine's effects lit then (todo/ion-warp-thrust-tz.md, Д1).
        private bool _railsPushed;
        private float _railsPower;

        // Steps on rails in a row without thrust (RailsBurn.NoThrust).
        private int _idleRailsSteps;

        // At ×1 the engine's controller left it without power: KSPI's thermal, magnetic and fusion controllers then set maxFuelFlow to
        // exactly 1e-10. Remembered for the rails: what they set there says nothing (the push keeps the flow of ×1).
        private const float NoPowerFuelFlow = 1e-10f;
        private bool _noPower;

        // On rails the push keeps the flow of the last step at ×1; what the engine's controller gets there against that step scales it: a radiator full, the reactor
        // turned down or a beam lost in the middle of a warp left the thrust whole (testers' 9-П11).
        private const double SamePower = 0.95;
        private const int LowSteps = 3;
        private double _powerOffRails;
        private double _railsPowerShare = 1;
        private int _lowPowerSteps;

        /// <summary>
        /// From the engine's controller, every step with the throttle open: MW received (0 — it cannot run: the flow kept from ×1 is then of an older step and does not push
        /// on rails). A controller that says nothing leaves the push whole.
        /// </summary>
        public void ReportPower(double received)
        {
            if (vessel == null) return;
            if (!vessel.packed)
            {
                if (received > 0) _powerOffRails = received;
                _railsPowerShare = 1;
                _lowPowerSteps = received > 0 ? 0 : LowSteps;
                return;
            }
            var share = _powerOffRails > 0 ? received / _powerOffRails : received > 0 ? 1 : 0;
            // the first steps after a change of the rate come out short by themselves
            _lowPowerSteps = share < SamePower ? _lowPowerSteps + 1 : 0;
            _railsPowerShare = _lowPowerSteps >= LowSteps ? Math.Max(0, share) : 1;
        }

        public void ForgetRailsThrottle()
        {
            _throttlePersistent = 0;
            // a slow engine would otherwise spool down past the node at ×1, and a step still packed would push by the flow kept
            currentThrottle = 0;
            requestedMassFlow = 0;
        }

        public void VesselChangedSoi()
        {
            _vesselChangedSoiCountdown = 10;
        }

        // Update
        public override void OnUpdate()
        {
            // stop engines and drop out of timewarp when the throttle cut-off key (X by default) is pressed
            if (vessel.packed && _throttlePersistent > 0 && GameSettings.THROTTLE_CUTOFF.GetKeyDown())
            {
                // Return to realtime
                TimeWarp.SetRate(0, true);

                _throttlePersistent = 0;
                vessel.ctrlState.mainThrottle = (float)_throttlePersistent;
            }

            // When transitioning from timewarp to real update throttle
            if (_warpToReal)
            {
                vessel.ctrlState.mainThrottle = (float)_throttlePersistent;
                _warpToReal = false;
            }

            // hide stock thrust
            Fields[nameof(finalThrust)].guiActive = false;

            if (IsForceActivated || !isEnabled || !isOperational) return;

            IsForceActivated = true;
            Debug.Log("[KSPI]: ModuleEngineWarp on " + part.name + " was Force Activated");
            part.force_activate();
        }

        private void UpdateFuelFactors()
        {
            propellantResourceDefinition1 = !string.IsNullOrEmpty(propellant1) ? PartResourceLibrary.Instance.GetDefinition(propellant1) : null;
            propellantResourceDefinition2 = !string.IsNullOrEmpty(propellant2) ? PartResourceLibrary.Instance.GetDefinition(propellant2) : null;
            propellantResourceDefinition3 = !string.IsNullOrEmpty(propellant3) ? PartResourceLibrary.Instance.GetDefinition(propellant3) : null;
            propellantResourceDefinition4 = !string.IsNullOrEmpty(propellant4) ? PartResourceLibrary.Instance.GetDefinition(propellant4) : null;

            var ratioSumOverall = 0.0;
            var ratioSumWithMass = 0.0;
            var densitySum = 0.0;

            if (propellantResourceDefinition1 != null)
            {
                ratioSumOverall += ratio1;
                if (MassOf(propellantResourceDefinition1) > 0)
                {
                    ratioSumWithMass = ratio1;
                    densitySum += propellantResourceDefinition1.density * ratio1;
                }
            }
            if (propellantResourceDefinition2 != null)
            {
                ratioSumOverall += ratio2;
                if (MassOf(propellantResourceDefinition2) > 0)
                {
                    ratioSumWithMass = ratio2;
                    densitySum += propellantResourceDefinition2.density * ratio2;
                }
            }
            if (propellantResourceDefinition3 != null)
            {
                ratioSumOverall += ratio3;
                if (MassOf(propellantResourceDefinition3) > 0)
                {
                    ratioSumWithMass = ratio3;
                    densitySum += propellantResourceDefinition3.density * ratio3;
                }
            }
            if (propellantResourceDefinition4 != null)
            {
                ratioSumOverall += ratio4;
                if (MassOf(propellantResourceDefinition4) > 0)
                {
                    ratioSumWithMass = ratio4;
                    densitySum += propellantResourceDefinition4.density * ratio4;
                }
            }

            averageDensityInTonPerLiter = densitySum / ratioSumWithMass;
            massPropellantRatio = ratioSumWithMass / ratioSumOverall;
            ratioSumWithoutMass = ratioSumOverall - ratioSumWithMass;

            fuelWithMassPercentage1 = propellantResourceDefinition1 != null && MassOf(propellantResourceDefinition1) > 0 ? ratio1 / ratioSumWithMass : 0;
            fuelWithMassPercentage2 = propellantResourceDefinition2 != null && MassOf(propellantResourceDefinition2) > 0 ? ratio2 / ratioSumWithMass : 0;
            fuelWithMassPercentage3 = propellantResourceDefinition3 != null && MassOf(propellantResourceDefinition3) > 0 ? ratio3 / ratioSumWithMass : 0;
            fuelWithMassPercentage4 = propellantResourceDefinition4 != null && MassOf(propellantResourceDefinition4) > 0 ? ratio4 / ratioSumWithMass : 0;

            masslessFuelPercentage1 = propellantResourceDefinition1 != null && MassOf(propellantResourceDefinition1) <= 0 ? ratio1 / ratioSumWithoutMass : 0;
            masslessFuelPercentage2 = propellantResourceDefinition2 != null && MassOf(propellantResourceDefinition2) <= 0 ? ratio2 / ratioSumWithoutMass : 0;
            masslessFuelPercentage3 = propellantResourceDefinition3 != null && MassOf(propellantResourceDefinition3) <= 0 ? ratio3 / ratioSumWithoutMass : 0;
            masslessFuelPercentage4 = propellantResourceDefinition4 != null && MassOf(propellantResourceDefinition4) <= 0 ? ratio4 / ratioSumWithoutMass : 0;
        }

        /// <summary>
        /// Fork: the propellant's density as the specific impulse counts it: 0 for one with ignoreForIsp (the air), it is drawn by its share
        /// beside the fuel, as a massless one.
        /// </summary>
        private double MassOf(PartResourceDefinition definition)
        {
            if (propellants != null)
                foreach (var propellant in propellants)
                    if (propellant.id == definition.id && propellant.ignoreForIsp)
                        return 0;
            return definition.density;
        }

        /// <summary>
        /// Fork: where the engine takes a propellant from at ×1 — its own flow mode, else the resource's (upstream: from the whole vessel,
        /// through closed crossfeed too; a docked lander lost its fuel to the ship's burn on rails).
        /// </summary>
        private ResourceFlowMode FlowOf(PartResourceDefinition definition)
        {
            if (propellants != null)
                foreach (var propellant in propellants)
                    if (propellant.id == definition.id)
                        return propellant.GetFlowMode();
            return definition.resourceFlowMode;
        }

        private double CollectFuel(double requestedMass)
        {
            fuelRequestAmount1 = 0;
            fuelRequestAmount2 = 0;
            fuelRequestAmount3 = 0;
            fuelRequestAmount4 = 0;

            if (CheatOptions.InfinitePropellant)
                return 1;

            if (requestedMass == 0 || double.IsNaN(requestedMass) || double.IsInfinity(requestedMass))
                return 0;

            var propellantWithMassNeededInLiter = requestedMass / averageDensityInTonPerLiter;
            var overallAmountNeeded = propellantWithMassNeededInLiter / massPropellantRatio;
            var masslessResourceNeeded = overallAmountNeeded - propellantWithMassNeededInLiter;

            // first determine lowest available resource ratio
            double availableRatio = 1;
            if (propellantResourceDefinition1 != null && ratio1 > 0)
            {
                fuelRequestAmount1 = fuelWithMassPercentage1 > 0 ? fuelWithMassPercentage1 * propellantWithMassNeededInLiter : masslessFuelPercentage1 * masslessResourceNeeded;
                availableRatio = Math.Min(availableRatio, part.GetResourceAvailable(propellantResourceDefinition1, FlowOf(propellantResourceDefinition1)) / fuelRequestAmount1);
            }
            if (propellantResourceDefinition2 != null && ratio2 > 0)
            {
                fuelRequestAmount2 = fuelWithMassPercentage2 > 0 ? fuelWithMassPercentage2 * propellantWithMassNeededInLiter : masslessFuelPercentage2 * masslessResourceNeeded;
                availableRatio = Math.Min(availableRatio, part.GetResourceAvailable(propellantResourceDefinition2, FlowOf(propellantResourceDefinition2)) / fuelRequestAmount2);
            }
            if (propellantResourceDefinition3 != null && ratio3 > 0)
            {
                fuelRequestAmount3 = fuelWithMassPercentage3 > 0 ? fuelWithMassPercentage3 * propellantWithMassNeededInLiter : masslessFuelPercentage3 * masslessResourceNeeded;
                availableRatio = Math.Min(availableRatio, part.GetResourceAvailable(propellantResourceDefinition3, FlowOf(propellantResourceDefinition3)) / fuelRequestAmount3);
            }
            if (propellantResourceDefinition4 != null && ratio4 > 0)
            {
                fuelRequestAmount4 = fuelWithMassPercentage4 > 0 ? fuelWithMassPercentage4 * propellantWithMassNeededInLiter : masslessFuelPercentage4 * masslessResourceNeeded;
                availableRatio = Math.Min(availableRatio, part.GetResourceAvailable(propellantResourceDefinition4, FlowOf(propellantResourceDefinition4)) / fuelRequestAmount4);
            }

            // ignore insignificant amount
            if (availableRatio < 1e-6)
                return 0;

            consumedPropellant1 = 0;
            consumedPropellant2 = 0;
            consumedPropellant3 = 0;
            consumedPropellant4 = 0;

            double receivedRatio = 1;
            if (fuelRequestAmount1 > 0 && !double.IsNaN(fuelRequestAmount1) && !double.IsInfinity(fuelRequestAmount1))
            {
                consumedPropellant1 = part.RequestResource(propellantResourceDefinition1.id, fuelRequestAmount1 * availableRatio, FlowOf(propellantResourceDefinition1));
                receivedRatio = Math.Min(receivedRatio, fuelRequestAmount1 > 0 ? consumedPropellant1 / fuelRequestAmount1 : 0);
            }
            if (fuelRequestAmount2 > 0 && !double.IsNaN(fuelRequestAmount2) && !double.IsInfinity(fuelRequestAmount2))
            {
                consumedPropellant2 = part.RequestResource(propellantResourceDefinition2.id, fuelRequestAmount2 * availableRatio, FlowOf(propellantResourceDefinition2));
                receivedRatio = Math.Min(receivedRatio, fuelRequestAmount2 > 0 ? consumedPropellant2 / fuelRequestAmount2 : 0);
            }
            if (fuelRequestAmount3 > 0 && !double.IsNaN(fuelRequestAmount3) && !double.IsInfinity(fuelRequestAmount3))
            {
                consumedPropellant3 = part.RequestResource(propellantResourceDefinition3.id, fuelRequestAmount3 * availableRatio, FlowOf(propellantResourceDefinition3));
                receivedRatio = Math.Min(receivedRatio, fuelRequestAmount3 > 0 ? consumedPropellant3 / fuelRequestAmount3 : 0);
            }
            if (fuelRequestAmount4 > 0 && !double.IsNaN(fuelRequestAmount4) && !double.IsInfinity(fuelRequestAmount4))
            {
                consumedPropellant4 = part.RequestResource(propellantResourceDefinition4.id, fuelRequestAmount4 * availableRatio, FlowOf(propellantResourceDefinition4));
                receivedRatio = Math.Min(receivedRatio, fuelRequestAmount4 > 0 ? consumedPropellant4 / fuelRequestAmount4 : 0);
            }

            return Math.Min (receivedRatio, 1);
        }

        // Physics update
        public override void OnFixedUpdate()
        {
            if (_vesselChangedSoiCountdown > 0)
                _vesselChangedSoiCountdown--;

            // Lit again only by a step that pushes (below); every other way out of this method leaves the plume to the stock code.
            // (A module switched off is not called at all — Part calls OnFixedUpdate of enabled modules only — so the plume
            // also checks isEnabled itself, DeactivateLoopingFX.)
            _railsPushed = false;

            if (FlightGlobals.fetch == null || !isEnabled) return;

            UpdateFuelFactors();

            if (double.IsNaN(requestedMassFlow) || double.IsInfinity(requestedMassFlow))
                Debug.LogWarning("[KSPI]: requestedMassFlow  is " + requestedMassFlow);
            if (double.IsNaN(realIsp) || double.IsInfinity(realIsp))
                Debug.LogWarning("[KSPI]: realIsp  is " + realIsp);
            if (double.IsNaN(finalThrust) || double.IsInfinity(finalThrust))
                Debug.LogWarning("[KSPI]: maxEffectiveThrust  is " + finalThrust);

            _realIsp = realIsp;

            requestedFlow = requestedMassFlow;
            _totalMassVessel = vessel.totalMass;

            // Check if we are in time warp mode
            if (!vessel.packed)
            {
                // allow throttle to be used up to Geeforce threshold
                if (finalThrust > 0)
                    WarpAcceleration.Allow(vessel, GThreshold);

                demandMass = requestedFlow * (double)(decimal)TimeWarp.fixedDeltaTime;

                // if not transitioning from warp to real
                // Update values to use during timewarp
                if (!_warpToReal)
                {
                    _throttlePersistent = vessel.ctrlState.mainThrottle;

                    if (_throttlePersistent == 0 && finalThrust < 0.0000005)
                        _thrustPersistent = 0;
                    else
                        _thrustPersistent = finalThrust;
                }

                _ratioHeadingVersusRequest = 0;
                _noPower = Mathf.Approximately(maxFuelFlow, NoPowerFuelFlow);
            }
            else
            {
                // Timewarp mode: perturb orbit using thrust
                _warpToReal = true; // Set to true for transition to realtime

                requestedFlow *= _railsPowerShare;
                _thrustPersistent = requestedFlow * PhysicsGlobals.GravitationalAcceleration * _realIsp;

                // only persist thrust if active and non zero throttle or significant thrust
                if (getIgnitionState && (currentThrottle > 0 || _thrustPersistent > 0.0000005))
                {
                    // not facing (or no SAS) stops the warp with a message from the first steps on rails too: with
                    // "_ratioHeadingVersusRequest == 1" (reset to 0 on ×1) a vessel not facing from the start warped on
                    // silently without thrust (todo/ion-warp-root-heading-tz.md); PersistHeading itself skips
                    // the packed frames of a vessel loading at ×1
                    _ratioHeadingVersusRequest = vessel.PersistHeading(_vesselChangedSoiCountdown > 0, canDropOutOfTimeWarp: true);
                    if (_ratioHeadingVersusRequest != 1)
                        return;

                    if (_noPower || !(_thrustPersistent > RailsBurnRules.NoThrust))
                    {
                        RailsBurn.NoThrust(vessel, part, this, ref _idleRailsSteps);
                        thrust_d = 0;
                        return;
                    }
                    _idleRailsSteps = 0;

                    // determine maximum deltaV during this frame
                    demandMass = requestedFlow * (double)(decimal)TimeWarp.fixedDeltaTime;
                    remainingMass = _totalMassVessel - demandMass;

                    deltaV = _realIsp * PhysicsGlobals.GravitationalAcceleration * Math.Log(_totalMassVessel / remainingMass);

                    // not past the maneuver node (a step that takes the whole vessel's mass has no deltaV to compare)
                    var share = IsPositiveValidNumber(deltaV) ? RailsBurn.StepShare(vessel, deltaV) : 1;
                    demandMass *= share;
                    deltaV *= share;

                    _engineThrustTransform = part.FindModelTransform(thrustVectorTransformName);
                    if (_engineThrustTransform == null)
                    {
                        _engineThrustTransform = part.transform;
                        _engineThrustTransformUp = _engineThrustTransform.up;
                    }
                    else
                        _engineThrustTransformUp = (Vector3d)_engineThrustTransform.forward * -1;

                    double persistentThrustDot = Vector3d.Dot(_engineThrustTransformUp, vessel.obt_velocity);
                    if (persistentThrustDot < 0 && (vessel.obt_velocity.magnitude <= deltaV * 2))
                    {
                        VesselExtension.StopThrustWarp(Localizer.Format("#LOC_KSPIE_ModuleEnginesWarp_PostMsg1"));//"Thrust warp stopped - orbital speed too low"
                        return;
                    }

                    fuelRatio = CollectFuel(demandMass);

                    // Calculate thrust and deltaV if demand output > 0
                    if (IsPositiveValidNumber(fuelRatio) && IsPositiveValidNumber(demandMass) && IsPositiveValidNumber(_totalMassVessel) && IsPositiveValidNumber(_realIsp))
                    {
                        remainingMass = vessel.totalMass - (demandMass * fuelRatio); // Mass at end of burn

                        massDelta = Math.Log(_totalMassVessel / remainingMass);
                        deltaV = _realIsp * PhysicsGlobals.GravitationalAcceleration * massDelta; // Delta V from burn
                        vessel.orbit.Perturb(deltaV * _engineThrustTransformUp, Planetarium.GetUniversalTime()); // Update vessel orbit
                        RailsWear.Add(part, TimeWarp.fixedDeltaTime * share);   // Э4: the burn on rails wears the engine's failure node
                        _railsPushed = true;
                        _railsPower = maxThrust > 0 ? Mathf.Clamp01((float)(_thrustPersistent * fuelRatio / maxThrust)) : 0;

                        // return to realtime (and cancel the stock "warp to", which would raise the rate again)
                        if (fuelRatio < 0.999)
                            VesselExtension.StopThrustWarp(Localizer.Format("#LOC_KSPIE_ModuleEnginesWarp_PostMsg2"));//"Thrust warp stopped - running out of propellant"
                        else
                            RailsBurn.Pushed(vessel, deltaV, share);
                    }
                    else if (demandMass > 0)
                        VesselExtension.StopThrustWarp(Localizer.Format("#LOC_KSPIE_ModuleEnginesWarp_PostMsg3"));//"Thrust warp stopped - propellant depleted"
                }
                else
                {
                    // an engine that does not push keeps the heading and does not stop the warp for it; ignited with the throttle open,
                    // it says that it does not push (flamed out before the warp: out of propellant or power)
                    _ratioHeadingVersusRequest = vessel.PersistHeading(_vesselChangedSoiCountdown > 0, canDropOutOfTimeWarp: false);
                    RailsBurn.NoThrust(vessel, part, this, ref _idleRailsSteps);

                    _thrustPersistent = 0;
                    requestedFlow = 0;
                    demandMass = 0;
                    fuelRatio = 0;
                }
            }

            // Update display numbers
            thrust_d = _thrustPersistent;
        }

        /// <summary>
        /// The plume while the engine pushes on rails (todo/ion-warp-thrust-tz.md, Д1: the player took the dark ion
        /// engine for a stopped one). Stock ModuleEngines.FixedUpdate puts out the looping effects on every physics step of a
        /// warp (TimeWarping → this method) and returns before FXUpdate. Lighting them again later in the frame is no good:
        /// a particle emitter (KSPParticleEmitter.Update) emits only if «emit» is on during its Update, and the next physics
        /// step had put it out by then (tried with LateUpdate in the game: no plume). So while the last step on rails really
        /// pushed (orbit.Perturb), the effects are lit here instead of put out, as ModuleEnginesFX.FXUpdate lights them on ×1:
        /// spool and running by the throttle, power by the thrust's share of the maximum. Only an engine still ignited, not
        /// flamed out and enabled: the flag may be a step old (the stock FixedUpdate and this module's OnFixedUpdate run in
        /// no fixed order), and Kerbalism's engine failures (KEF Apply) call this right after shutting a broken engine down.
        /// No SAS or not aligned, no fuel, warp over, shutdown — the stock behaviour. The throttle cannot stop it: on rails
        /// the stock FixedUpdate never reads a new throttle, the push (and so the plume) keeps the last one from ×1; X
        /// (OnUpdate) drops the warp. The looping sound of the effect plays too.
        /// </summary>
        public override void DeactivateLoopingFX()
        {
            if (_railsPushed && EngineIgnited && !flameout && isEnabled && vessel != null && vessel.packed)
            {
                part.Effect(spoolEffectName, currentThrottle);
                part.Effect(runningEffectName, currentThrottle);
                part.Effect(powerEffectName, _railsPower);
                return;
            }
            base.DeactivateLoopingFX();
        }

        private bool IsPositiveValidNumber(double variable)
        {
            return !double.IsNaN(variable) && !double.IsInfinity(variable) && variable > 0;
        }

        /// <summary>
        /// Kerbalism's planner API, found by name and signature: in the editor Kerbalism calls it for every enabled module
        /// that has it, on parts whose planner toggle is on. Kerbalism's planner counts engines only by module name
        /// (ModuleEngines, ModuleEnginesFX), so without this method a ModuleEnginesWarp is skipped; with it, a module whose
        /// patch set <see cref="plannerAsStockEngine"/> consumes what the stock module did (PlannerEngineRates), and every
        /// other one adds nothing — as before. The returned name is Kerbalism's category of the consumption.
        /// </summary>
        public string PlannerUpdate(List<KeyValuePair<string, double>> resources, CelestialBody body, Dictionary<string, double> environment)
        {
            if (!plannerAsStockEngine || propellants == null)
                return PlannerEngineRates.Category;

            var list = new List<PlannerPropellant>(propellants.Count);
            float electricMaxFuelFlow = 0;
            foreach (var p in propellants)
            {
                bool isElectric = p.id == PartResourceLibrary.ElectricityHashcode;
                if (isElectric)
                    electricMaxFuelFlow = getMaxFuelFlow(p);
                var definition = PartResourceLibrary.Instance.GetDefinition(p.name);
                list.Add(new PlannerPropellant(p.name, p.ratio, definition != null ? definition.density : 0f, isElectric));
            }
            float ispVacuum = atmosphereCurve != null ? atmosphereCurve.Evaluate(0f) : 0f;

            foreach (var rate in PlannerEngineRates.Compute(list, maxThrust, ispVacuum, thrustPercentage, electricMaxFuelFlow))
                resources.Add(new KeyValuePair<string, double>(rate.Key, -rate.Value));
            return PlannerEngineRates.Category;
        }

        // Format thrust into mN, N, kN
        public static string FormatThrust(double thrust)
        {
            if (thrust < 1e-6)
                return Math.Round(thrust * 1e+9, 3) + " µN";
            if (thrust < 1e-3)
                return Math.Round(thrust * 1e+6, 3) + " mN";
            else if (thrust < 1)
                return Math.Round(thrust * 1e+3, 3) + " N";
            else
                return Math.Round(thrust, 3) + " kN";
        }
    }

}
