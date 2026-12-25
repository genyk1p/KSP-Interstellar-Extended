using System;
using System.Collections.Generic;

// Steady-state model of the KSPIE power plant of an unloaded vessel (task todo/kspie-rails-warp.md, option A).
// Files under Background/Core reference no KSP or Unity assembly: they are compiled into Interstellar.dll and,
// linked, into the test project Background.Tests (dotnet test), so the model is checked without the game.
// The numbers here come from what the KSPIE part modules computed themselves while loaded (upgrades, TweakScale,
// the player's sliders and the subclasses' own power factors applied) and wrote into the save (see
// Background/BackgroundSnapshot.cs); the model combines them into the vessel's operating point.
namespace FNPlugin.Background.Core
{
    /// <summary>Amount of a real resource per MJ of total reactor energy (fuel consumed or product made).</summary>
    public sealed class ResourcePerMJ
    {
        public string Resource;
        public double UnitsPerMJ;
        /// <summary>
        /// Taken from (put into) the reactor's own tank only, whatever its flow switch says (KSPIE: consumeGlobal, produceGlobal =
        /// false); false — the vessel's stock.
        /// </summary>
        public bool Own;

        public ResourcePerMJ(string resource, double unitsPerMJ, bool own = false)
        {
            Resource = resource;
            UnitsPerMJ = unitsPerMJ;
            Own = own;
        }
    }

    /// <summary>One of the fuels a reactor's fuel mode can burn (ReactorFuelMode: gas or liquid deuterium, …), in the mode's order.</summary>
    public sealed class FuelVariant
    {
        public string Name;
        public readonly List<ResourcePerMJ> Fuels = new List<ResourcePerMJ>();
        public readonly List<ResourcePerMJ> Products = new List<ResourcePerMJ>();
    }

    /// <summary>
    /// Electric power a fusion reactor's plasma needs while it runs, MW, as a function of its power ratio ρ (fork, step Т6-0
    /// of todo/trials-tz.md): U(ρ) = FullMW × max(x^Exponent, MinimumShare), x = max(MinimumRatio, min(ρ, RatioCap)) — x is
    /// KSPIE's required_reactor_ratio (reactor_power_ratio is capped by the power slider, not less than minReactorRatio).
    /// Tokamak (InterstellarTokamakFusionReactor.HeatingPowerRequirements): FullMW = NormalizedPowerRequirement, Exponent =
    /// heatingRequestExponent (1.5), MinimumShare = minimumHeatingRequirements (0.1) — while reactor_power_ratio > 0 it never
    /// asks for less (at 0 it asks for nothing and the plasma fades; the model keeps a fed reactor's ratio above 0, see
    /// SteadyStateSolver.Draw). Inertial confinement (LaserPowerRequirements × required_reactor_ratio): FullMW =
    /// LaserPowerRequirements, Exponent 1, MinimumShare 0. The generators feed the plasma before the vessel
    /// (SteadyStateSolver); WasteHeatShare of it becomes waste heat in the reactor (maintenancePowerWasteheatRatio), the rest
    /// goes into the plasma.
    /// </summary>
    public sealed class PlasmaUpkeep
    {
        public double FullMW;
        public double Exponent = 1;
        public double MinimumShare;
        public double MinimumRatio;
        public double RatioCap = 1;
        public double WasteHeatShare;
        /// <summary>
        /// The reactor's powerPriority is 0: KSPIE counts its upkeep in ResourceDemandHighPriority, which the available
        /// stable supply of factories and transmitters is less by (GetAvailableStableSupply). False for the cyclotron
        /// (FNParticleAccelerator, powerPriority 1).
        /// </summary>
        public bool HighPriority = true;

        /// <summary>The upkeep at power ratio <paramref name="ratio"/>, MW (inputs are expected clean: SteadyStateSolver cleans them).</summary>
        public double PowerMW(double ratio)
        {
            if (!(FullMW > 0)) return 0;
            var x = Math.Max(MinimumRatio, Math.Min(Math.Max(0, ratio), RatioCap));
            var share = x > 0 ? Math.Pow(x, Exponent) : 0;
            return FullMW * Math.Max(share, MinimumShare);
        }
    }

    public sealed class ReactorSpec
    {
        /// <summary>
        /// Maximum thermal power, MW: InterstellarReactor.MaximumThermalPower (power slider, subclass factors such as
        /// the pebble bed's thermal ratio efficiency or the molten salt reactor's actinide poisoning) with the
        /// momentary gee force and overheat modifiers and a fusion reactor's plasma factor (PlasmaModifier) divided out
        /// (InterstellarReactor.BackgroundPowers; 0 when the plasma factor is 0: no plasma, no power).
        /// </summary>
        public double ThermalMW;
        /// <summary>Maximum charged particle power, MW (InterstellarReactor.MaximumChargedPower, same treatment).</summary>
        public double ChargedMW;
        /// <summary>Hot bath temperature of thermal generators fed by this reactor, K (InterstellarReactor.HotBathTemperature).</summary>
        public double HotBathK;
        /// <summary>
        /// Minimum power ratio, 0..1 (max of MinimumThrottle and the forced minimum). Only a reactor with a working
        /// generator runs at it: the generator asks for the minimum power (FNGenerator "post" request) and converts it.
        /// </summary>
        public double MinimumThrottle;
        /// <summary>Charged particle power also becomes waste heat in the reactor (chargedPowerProducesWasteheat).</summary>
        public bool ChargedProducesWasteHeat;
        /// <summary>
        /// Fill fraction of the vessel waste heat bar at which the reactor starts to throttle (overheatThreshHold). Above it the
        /// reactor's power is OverheatFactor of its full one — this reactor's only: the others on the vessel have their own.
        /// </summary>
        public double OverheatFill = 0.95;
        /// <summary>InterstellarReactor.overheatMultiplier, overheatExponent, minOverheatModifier (its own defaults).</summary>
        public double OverheatMultiplier = 10, OverheatExponent = 2, MinimumOverheat = 0.01;
        /// <summary>
        /// The source throttles itself at OverheatFill (reactors). False for a thermal beamed power receiver's
        /// pseudo-reactor: BeamedPowerReceiver cuts only non-thermal receivers for heat (at a 95 % bar), a thermal one
        /// runs on with a full bar. A plant made only of such sources is solved with the bar capped (SteadyStateSolver).
        /// </summary>
        public bool ThrottlesOnOverheat = true;
        /// <summary>Fuels and fission products per MJ of total power (ρ × (thermal + charged)).</summary>
        public readonly List<ResourcePerMJ> Fuels = new List<ResourcePerMJ>();
        public readonly List<ResourcePerMJ> Products = new List<ResourcePerMJ>();
        /// <summary>
        /// Tritium breeding per MJ of total power: lithium in, tritium and helium out (InterstellarReactor.BreedTritium,
        /// thermal neutrons). Kept apart from the fuels: it stops on its own when the lithium or the tritium room runs out,
        /// without stopping the reactor.
        /// </summary>
        public readonly List<ResourcePerMJ> BreedingInputs = new List<ResourcePerMJ>();
        public readonly List<ResourcePerMJ> BreedingOutputs = new List<ResourcePerMJ>();
        /// <summary>A fusion reactor's plasma upkeep; null — none (fission and the rest).</summary>
        public PlasmaUpkeep Upkeep;
        /// <summary>
        /// The most the reactor can run at in this step, as a share of its full power averaged over the step: less than 1 when
        /// its fuel lasts for a part of the step, 0 — it has none, it stands (PlantFuel).
        /// </summary>
        public double PowerCap = 1;
        /// <summary>Share of the step it has fuel for: a fusion reactor's plasma takes its upkeep only then.</summary>
        public double FuelShare = 1;

        public double TotalMW => ThermalMW + ChargedMW;

        /// <summary>
        /// The share of its full power the reactor makes with the waste heat bar at <paramref name="fill"/>, as
        /// InterstellarReactor.OnFixedUpdate: 1 − ((fill − OverheatFill) × OverheatMultiplier)^OverheatExponent, not less than
        /// MinimumOverheat. 1 for a source that does not throttle on heat.
        /// </summary>
        public double OverheatFactor(double fill)
        {
            if (!ThrottlesOnOverheat || !(fill > OverheatFill)) return 1;
            var scaled = Math.Pow((fill - OverheatFill) * Math.Max(0, OverheatMultiplier), OverheatExponent > 0 ? OverheatExponent : 1);
            if (double.IsNaN(scaled)) return 1;
            return Math.Min(1, Math.Max(1 - scaled, Math.Max(0, MinimumOverheat)));
        }
    }

    public enum GeneratorMode
    {
        /// <summary>Heat engine: efficiency drops as the radiators get hotter (FNGenerator, not charged particle mode).</summary>
        Thermal,
        /// <summary>Direct conversion of charged particles at a fixed efficiency (FNGenerator.chargedParticleMode).</summary>
        Charged
    }

    public sealed class GeneratorSpec
    {
        /// <summary>Index of the reactor in VesselSpec.Reactors the generator is attached to.</summary>
        public int Reactor;
        public GeneratorMode Mode;
        /// <summary>FNGenerator.maxEfficiency (upgrades applied).</summary>
        public double MaxEfficiency;
        /// <summary>
        /// Fraction of the reactor power this generator may draw: CapacityRatio × min(1, PowerControlRatio) × the
        /// reactor's usage ratio for this kind of generator (ThermalEnergyEfficiency, ChargedParticleEnergyEfficiency, or
        /// PlasmaEnergyEfficiency for an MHD generator; 1 for fission, 0.01 for antimatter thermal power;
        /// FNGenerator.BackgroundShare).
        /// </summary>
        public double Share = 1;
        /// <summary>
        /// A thermal generator also converts the reactor's charged particle power when the reactor has no charged
        /// particle generator (checked in game on Lazer1: a thermoelectric generator received 742 MW thermal and
        /// 3758 MW charged of a 4500 MW pebble bed reactor).
        /// </summary>
        public bool UsesChargedPower;
        /// <summary>An engine's integrated generator: never draws more than the reactor's minimum power (FNGenerator.isLimitedByMinThrottle).</summary>
        public bool LimitedToMinimumThrottle;
        /// <summary>
        /// Hot bath of this generator, K; 0 — its reactor's (ReactorSpec.HotBathK). An MHD generator (FNGenerator.isMHD) runs
        /// on the plasma temperature (FNGenerator.GetHotBathTemperature: the core temperature up to the reactor's hot bath,
        /// above it hot bath + (core - hot bath)^0.7; when the reactor does not support MHD, mixed with the hot bath by the
        /// square of the charged power ratio), which it writes itself; it is a thermal mode generator otherwise (its Share
        /// uses the reactor's PlasmaEnergyEfficiency).
        /// </summary>
        public double HotBathK;
    }

    public sealed class RadiatorSpec
    {
        /// <summary>Stefan-Boltzmann constant × effective area × 1e-6, MW/K⁴ (FNRadiator._stefanArea).</summary>
        public double StefanArea;
        /// <summary>FNRadiator.MaxRadiatorTemperature, K.</summary>
        public double MaxTemperatureK;
        /// <summary>Limit set by the environment (FNRadiator.maxCurrentRadiatorTemperature), K.</summary>
        public double EnvironmentMaxK;
        /// <summary>
        /// Temperature the radiator radiates against, K: max(atmosphere temperature × min(1, √density), space temperature)
        /// as FNRadiator uses it; 0 = VesselSpec.ExternalTemperatureK. Convection in an atmosphere is not modelled.
        /// </summary>
        public double ExternalK;
        /// <summary>Part mass, t: weight of the radiator in the vessel's average radiator temperature.</summary>
        public double Mass = 1;
        /// <summary>
        /// A retracted or disabled radiator (FNRadiator: radiatorIsEnabled false) sheds nothing: FNRadiator computes half,
        /// but ConsumeWasteHeatPerSecond returns 0 for it. So does one that cannot radiate (canRadiateHeat false: a thermal
        /// receiver's own radiator outside radiator mode). Either still counts in the vessel's average radiator
        /// temperature and as a radiator the vessel has (FNRadiator.HasRadiatorsForVessel: generators run only with one).
        /// </summary>
        public bool Enabled = true;
    }

    public sealed class VesselSpec
    {
        public readonly List<ReactorSpec> Reactors = new List<ReactorSpec>();
        public readonly List<GeneratorSpec> Generators = new List<GeneratorSpec>();
        public readonly List<RadiatorSpec> Radiators = new List<RadiatorSpec>();
        /// <summary>Temperature a radiator without its own ExternalK radiates against, K (PhysicsGlobals.SpaceTemperature).</summary>
        public double ExternalTemperatureK = 4;
        /// <summary>
        /// The infinite electricity cheat is on: the plasma takes no electricity, as KSPIE does not draw it then; its waste
        /// heat share is still made (KSPIE counts the requested upkeep as received).
        /// </summary>
        public bool FreeElectricity;
    }

    /// <summary>Operating point the vessel settles at for a given electric demand.</summary>
    public sealed class SteadyState
    {
        /// <summary>Electric power delivered, MW (×1000 = ElectricCharge per second).</summary>
        public double ElectricMW;
        /// <summary>Electric power asked for, MW.</summary>
        public double RequestedElectricMW;
        /// <summary>
        /// What the generators could make at the radiators' temperature of this operating point, MW — KSPIE's stable
        /// supply on a loaded vessel (generator maximum at the current efficiency). Gross: the vessel can get at most
        /// CapacityMW less the plasma upkeep (ReactorUpkeepMW). 0 when the plant is stopped or has no radiators or generators.
        /// </summary>
        public double CapacityMW;
        /// <summary>
        /// Electric power the generators make at this operating point besides <see cref="ElectricMW"/>, MW: the reactors'
        /// minimum power is converted whether it is asked for or not (FNGenerator.OnPostResourceSuppliable). Nobody pays for it.
        /// </summary>
        public double SpareElectricMW;
        /// <summary>Fill fraction of the waste heat bar at equilibrium.</summary>
        public double WasteHeatFill;
        /// <summary>
        /// Waste heat produced, MW: = radiated at equilibrium; with a capped full bar (a plant of thermal receivers
        /// only, SteadyStateSolver.SolveCappedBar) more than radiated — the rest is lost, as KSPIE caps the bar.
        /// </summary>
        public double WasteHeatMW;
        /// <summary>
        /// Less than requested is delivered because of the radiators. Reactors: they cannot shed more heat, the plant
        /// runs at the fullest bar the model lets it hold (SteadyStateSolver.MaximumFill), or a reactor that throttles from a
        /// colder bar on (the gas core reactor, from 20 %) has settled below its full power. Thermal receivers only (capped bar): the bar is full and the generators' capacity at its temperature
        /// is below the request, or the radiators are so hot that the generators' efficiency fell to 0.
        /// </summary>
        public bool HeatLimited;
        /// <summary>
        /// Reactors: even their minimum power with their plasma upkeep (its conversion heat and waste heat share) cannot be
        /// cooled. In the game the reactor keeps running hot (overheat
        /// modifier ≥ 0.75 at a full waste heat bar) until the radiators explode. Thermal receivers only: the bar ends
        /// full and an enabled radiator reaches its maximum temperature there, which blows it up in the game. The model
        /// stops the plant instead (conservative): nothing runs, nothing is burnt, nothing is delivered.
        /// </summary>
        public bool Overheated;
        /// <summary>
        /// The generators cannot feed the fusion reactors' plasma upkeep (PlasmaUpkeep) at any operating point below the
        /// overheat threshold: in the game the plasma fades and the reactor stops making power. The model stops the plant
        /// (nothing runs, nothing is burnt, nothing is delivered), as for Overheated.
        /// </summary>
        public bool PlasmaUnsustained;
        /// <summary>Power ratio of every reactor, 0..1 (same order as VesselSpec.Reactors).</summary>
        public double[] ReactorPowerRatio;
        /// <summary>Plasma upkeep every reactor takes from the generators, MW (0 for reactors without one).</summary>
        public double[] ReactorUpkeepMW;
        /// <summary>
        /// Electric power every generator delivers to the vessel, MW (same order as VesselSpec.Generators): what it makes
        /// less its share of the plasma upkeep (the upkeep spread over all generators by output), so that they add up to
        /// ElectricMW.
        /// </summary>
        public double[] GeneratorElectricMW;
        /// <summary>
        /// What every generator makes in all, MW (plasma upkeep included): with reactors short of fuel the vessel gets
        /// Σ GeneratorGrossMW × its reactor's fuel share − Σ ReactorUpkeepMW × that reactor's share (InterstellarBackgroundPower).
        /// </summary>
        public double[] GeneratorGrossMW;
        /// <summary>Efficiency of every generator at equilibrium.</summary>
        public double[] GeneratorEfficiency;
    }
}
