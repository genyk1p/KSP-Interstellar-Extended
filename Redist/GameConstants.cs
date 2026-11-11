namespace FNPlugin.Constants
{
    public class GameConstants
    {
        public const double kerbin_sun_distance = 13599840256;
        public const double averageKerbinSolarFlux = 1409.285;  // this seems to be the average flux at Kerbin just above the atmosphere (from my tests)
        public const double avogadroConstant = 6.022140857e+23; // number of atoms in 1 mol
        public const double basePowerConsumption = 5;
        public const double baseAMFPowerConsumption = 5000;
        public const double baseCentriPowerConsumption = 43.5;
        public const double baseELCPowerConsumption = 40;
        public const double baseAnthraquiononePowerConsumption = 5;
        public const double basePechineyUgineKuhlmannPowerConsumption = 5;
        public const double baseHaberProcessPowerConsumption = 20;
        public const double baseUraniumAmmonolysisPowerConsumption = 12;
        public const double anthraquinoneEnergyPerTon = 1834.321;
        // chemistry stage 2 (todo/chem-tz.md 2.1, decisions XV4, XV8, XV11), MJ per ton of the activity's input or output
        // as its file counts it; PluginSettings reads each so WarpPluginSettings.cfg can override it
        public const double haberProcessEnergyPerTon = 2880; // was 34200
        public const double partialMethaneOxidationEnergyPerTon = 453;
        public const double waterGasShiftEnergyPerTon = 158;
        public const double reverseWaterGasShiftEnergyPerTon = 1950; // per ton of CO2 + H2 in; = 0.89 MWh per ton of CO out (XV11)
        public const double methanePyrolysisEnergyPerTon = 5921.6; // 95 kJ/mol (XV8)
        // atmosphere separation (chem 2.7): MJ per ton of a product, its liquefaction (= kJ/kg; the same prices as the
        // zzz_ChemLiquefaction patch, XV8, KR4). The default is also the price of every product without its own, and the
        // energy per ton of an atmosphere none of whose products the extractor knows
        public const double atmosphereSeparationDefaultEnergyPerTon = 3240;
        public const double liquefactionEnergyPerTonHydrogen = 36000;
        public const double liquefactionEnergyPerTonHelium = 20340;
        public const double liquefactionEnergyPerTonDeuterium = 20130;
        public const double liquefactionEnergyPerTonNitrogen = 3240;
        public const double liquefactionEnergyPerTonOxygen = 3240;
        public const double liquefactionEnergyPerTonMethane = 2200;
        public const double liquefactionEnergyPerTonAmmonia = 356.5;
        public const double liquefactionEnergyPerTonArgon = 1430;
        public const double liquefactionEnergyPerTonCarbonMonoxide = 2230;
        public const double liquefactionEnergyPerTonNeon = 3910;
        public const double liquefactionEnergyPerTonKrypton = 550;
        public const double liquefactionEnergyPerTonXenon = 250;
        public const double liquefactionEnergyPerTonCarbonDioxide = 700;
        public const double waterElectrolysisEnergyPerTon = 18159;
        public const double aluminiumElectrolysisEnergyPerTon = 35485.714;
        public const double pechineyUgineKuhlmannEnergyPerTon = 1021;
        public const double EarthAtmospherePressureAtSeaLevel = 101.325;
        public const double EarthRadius = 6371000;
        public const double aluminiumElectrolysisMassRatio = 1.5; // no longer read: AluminiumElectrolyzer splits alumina by molar masses (chem 2.2)
        public const double deuterium_abudance = 0.00015625;
        public const double deuterium_timescale = 0.0016667;
        public const double baseReprocessingRate = 400;
        public const double baseScienceRate = 0.1;
        public const double baseUraniumAmmonolysisRate = 0.0002383381;
        public const double microwave_angle = 3.64773814E-10;
        public const double microwave_dish_efficiency = 0.85;
        public const double microwave_alpha = 0.00399201596806387225548902195609;
        public const double microwave_beta = 1 - microwave_alpha;
        public const double stefan_const = 5.67036713e-8;  // Stefan-Botzman const for watts / m2
        public const double rad_const_h = 1000;
        public const double atmospheric_non_precooled_limit = 740;
        public const double initial_alcubierre_megajoules_required = 100;
        // energy of an Alcubierre charge per unit of exotic matter, × the 1000 MJ the drive counted before: charging needs this
        // much more electricity, and a discharge (capped at the average charging power, YaV10 B) and the maintenance decay during it are
        // this much slower (AlcubierreDrive.WarpDriveCharging). The charge target, the warp field and the flight power stay.
        // Decided YaV1 B ([nuc.mod_fix] alcubierre_charge_mult, todo/nuc-tz.md N5); 1 returns KSPIE's charging cost (the
        // discharge cap stays, so a charge then leaves about as fast as KSPIE charged it)
        public const double alcubierre_charge_energy_multiplier = 1e7;
        // highest antimatter (and positron) mass made per unit of electricity, as AntimatterGenerator efficiency:
        // kg = efficiency × MJ × 1e6 / (2 c²). Decided YaV3 A ([nuc.mod_fix] antimatter_eff_cap, todo/nuc-tz.md N2.7); 1 switches it off
        public const double antimatter_production_efficiency_cap = 8.32e-5;
        public const double telescopePerformanceTimescale = 2.1964508725630127431022388314009e-8;
        public const double telescopeBaseScience = 0.1666667;
        public const double telescopeGLensScience = 5;
        public const double speedOfLight = 299792458;
        public const double lightSpeedSquared = speedOfLight * speedOfLight;
        public const double tritiumBreedRate = 428244.662271 / 0.17639 / 1.25;  // 0.222678566;
        public const double helium_boiloff_fraction = 1.667794e-8;
        public const double ammoniaHydrogenFractionByMass = 0.17647;
        public const double KERBIN_YEAR_IN_DAYS = 426.08;
        public const double ELECTRON_CHARGE = 1.602176565e-19;
        public const double ATOMIC_MASS_UNIT =  1.660538921e-27;
        public const double STANDARD_GRAVITY = 9.80665;
        public const double dilution_factor = 15000.0;
        public const double IspCoreTemperatureMultiplier = 22.371670613;
        public const double BaseThrustPowerMultiplier = 2000;
        public const double HighCoreTempThrustMultiplier = 1600;
        public const float MaxThermalNozzleIsp = 2997.13f;
        public const double EngineHeatProduction = 1000;
        public const double AirflowHeatMultiplier = 1;
        public const double ecPerMJ = 1000.0;

        public const int KEBRIN_HOURS_DAY = 8;
        public const int SECONDS_IN_HOUR = 3600;
        public const int KEBRIN_DAY_SECONDS = SECONDS_IN_HOUR * KEBRIN_HOURS_DAY;

        public const int defaultSupportedPropellantAtoms = 511; // any atom type
        public const int defaultSupportedPropellantTypes = 127; // any molecular type
    }
}
