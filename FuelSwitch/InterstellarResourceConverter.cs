using System;
using System.Collections.Generic;
using System.Linq;
using InterstellarFuelSwitch.Background;

namespace InterstellarFuelSwitch
{
    class ResourceStats
    {
        public PartResourceDefinition definition;
        public double maxAmount;
        public double currentAmount;
        public double amountRatio;
        public double retrieveAmount;
        public double transferRate = 1;
        public double normalizedDensity;
        public double conversionRatio;
    }

    class InterstellarEquilibrium : InterstellarResourceConverter
    {
        // Kerbalism looks BackgroundUpdate up on the exact module class (static methods are not inherited by reflection)
        // ReSharper disable once UnusedMember.Global - called by Kerbalism through reflection
        public new static string BackgroundUpdate(Vessel v, ProtoPartSnapshot part_snapshot, ProtoPartModuleSnapshot module_snapshot,
            PartModule proto_part_module, Part proto_part, Dictionary<string, double> availableResources,
            List<KeyValuePair<string, double>> resourceChangeRequest, double elapsed_s) =>
            ConverterBackground.Step(proto_part_module as InterstellarResourceConverter, v, part_snapshot, module_snapshot,
                availableResources, resourceChangeRequest, elapsed_s);
    }

    class InterstellarResourceConverter : PartModule
    {
        public const string GROUP = "InterstellarResourceConverter";
        public const string GROUP_TITLE = "";

        // configs
        [KSPField] public bool showPowerUsageFloatRange = false;
        [KSPField] public bool showControlToggle = false;
        [KSPField] public string sliderText = string.Empty;
        [KSPField] public float percentageMaxValue = 100;
        [KSPField] public float percentageMinValue = -100;
        [KSPField] public float percentageStepIncrement = 1;
        [KSPField] public bool percentageSymetry = true;
        [KSPField] public string primaryResourceNames = string.Empty;
        [KSPField] public string secondaryResourceNames = string.Empty;
        [KSPField] public double primaryConversionEnergyCost = 0.001;
        [KSPField] public double secondaryConversionEnergyCost = 0.001;
        [KSPField] public string primaryConversionEnergyResource = "ElectricCharge";
        [KSPField] public string secondaryConversionEnergResource = "ElectricCharge";
        [KSPField] public float primaryConversionEnergyMult = 1;
        [KSPField] public float secondaryConversionEnergMult = 1; [KSPField(guiActive = false, guiUnits = " U/s")] public float primaryChange;
        [KSPField(guiUnits = " U/s")] public float secondaryChange;

        [KSPField] public double primaryconversionRatio;
        [KSPField] public double secondaryconversionRatio;

        [KSPField] public double neededAmount;
        [KSPField] public double availableSpaceInTarget;
        [KSPField] bool retreivePrimary;
        [KSPField] bool retrieveSecondary;
        [KSPField] public double transferRate = 0;
        [KSPField] public double conversionRatio = 0;

        [KSPField] public double maxPowerPrimary = 10;
        [KSPField] public double maxPowerSecondary = 10;
        [KSPField] public bool requiresPrimaryLocalInEditor = true;
        [KSPField] public bool requiresPrimaryLocalInFlight = true;
        [KSPField] public bool primaryConversionCostPower = true;
        [KSPField] public bool secondaryConversionCostPower = true;

        [KSPField] public double primaryNormalizedDensity = 0.001;
        [KSPField] public double secondaryNormalizedDensity = 0.001;
        [KSPField] public double requestedPower;

        // persistent control
        [KSPField(isPersistant = true, guiActive = true, guiActiveEditor = true, guiName = "#LOC_IFS_ResourceConverter_ConvertPercentage", guiUnits = "%"), UI_FloatRange]
        public float convertPercentage = 0;
        [KSPField(isPersistant = true, guiActive = false, guiActiveEditor = false, guiName = "#LOC_IFS_ResourceConverter_PowerPercentage", guiUnits = "%"), UI_FloatRange(minValue = 0, maxValue = 100, stepIncrement = 1)]
        public float powerUsagePercentage = 0;

        PartResourceDefinition definitionPrimaryPowerResource;
        PartResourceDefinition definitionSecondaryPowerResource;

        BaseField primaryChangeField;
        BaseField secondaryChangeField;
        BaseField convertPercentageField;
        List<ResourceStats> primaryResources;
        List<ResourceStats> secondaryResources;
        UI_FloatRange convertPercentageEditorFloatRange;
        UI_FloatRange convertPercentageFlightFloatRange;

        int changedFieldCounter;
        bool hasNullDefinitions;

        public float PowerUsagePercentageRatio => 1 - (showPowerUsageFloatRange  ? powerUsagePercentage / 100 : 1);

        public override void OnStart(StartState state)
        {
            definitionPrimaryPowerResource = PartResourceLibrary.Instance.GetDefinition(primaryConversionEnergyResource);
            definitionSecondaryPowerResource = PartResourceLibrary.Instance.GetDefinition(secondaryConversionEnergResource);

            primaryChangeField = Fields[nameof(primaryChange)];
            secondaryChangeField = Fields[nameof(secondaryChange)];

            Fields[nameof(powerUsagePercentage)].guiActiveEditor = showPowerUsageFloatRange;
            Fields[nameof(powerUsagePercentage)].guiActive = showPowerUsageFloatRange;

            convertPercentageField = Fields[nameof(convertPercentage)];

            primaryResources = primaryResourceNames.Split(';').Select(m => new ResourceStats() { definition = PartResourceLibrary.Instance.GetDefinition(m.Trim()) } ).ToList();
            secondaryResources = secondaryResourceNames.Split(';').Select(m => new ResourceStats() { definition = PartResourceLibrary.Instance.GetDefinition(m.Trim()) }).ToList();

            primaryChangeField.guiName = primaryResources.First().definition.name;
            secondaryChangeField.guiName = secondaryResources.First().definition.name;

            hasNullDefinitions = primaryResources.Any(m => m.definition == null) || secondaryResources.Any(m => m.definition == null);
            if (hasNullDefinitions)
            {
                convertPercentageField.guiActiveEditor = false;
                convertPercentageField.guiActive = false;
                return;
            }

            foreach (var resource in primaryResources)
            {
                if (resource.definition.density > 0)
                    resource.normalizedDensity = resource.definition.density;
            }

            foreach (var resource in secondaryResources)
            {
                if (resource.definition.density > 0)
                    resource.normalizedDensity = resource.definition.density;
            }

            if (primaryResources.Count == 1 && secondaryResources.Count == 1)
            {
                var primary = primaryResources.First();
                var secondary = secondaryResources.First();

                if (primary.normalizedDensity > 0 && secondary.normalizedDensity > 0)
                {
                    primary.conversionRatio = secondary.normalizedDensity / primary.normalizedDensity;
                    secondary.conversionRatio = primary.normalizedDensity / secondary.normalizedDensity;
                }
                else if (primary.definition.unitCost > 0 && secondary.definition.unitCost > 0)
                {
                    primary.conversionRatio = (double)(decimal)secondary.definition.unitCost / (double)(decimal)primary.definition.unitCost;
                    secondary.conversionRatio = (double)(decimal)primary.definition.unitCost / (double)(decimal)secondary.definition.unitCost;
                }

                if (primary.normalizedDensity == 0)
                    primary.normalizedDensity = primaryNormalizedDensity;
                if (secondary.normalizedDensity == 0)
                    secondary.normalizedDensity = secondaryNormalizedDensity;

                if (primary.conversionRatio == 0 && secondary.conversionRatio == 0)
                {
                    if (primary.normalizedDensity > 0 && secondary.normalizedDensity > 0)
                    {
                        primary.conversionRatio = secondary.normalizedDensity / primary.normalizedDensity;
                        secondary.conversionRatio = primary.normalizedDensity / secondary.normalizedDensity;
                    }
                    else
                    {
                        primary.conversionRatio = 1;
                        secondary.conversionRatio = 1;
                    }
                }
            }

            primaryconversionRatio = primaryResources.First().conversionRatio;
            secondaryconversionRatio = secondaryResources.First().conversionRatio;

            primaryResources.ForEach(m => m.transferRate = maxPowerPrimary / primaryConversionEnergyCost / 1000 / m.normalizedDensity);
            secondaryResources.ForEach(m => m.transferRate = maxPowerSecondary / secondaryConversionEnergyCost / 1000 / m.normalizedDensity);

            // if slider text is missing, generate it
            if (string.IsNullOrEmpty(sliderText))
                convertPercentageField.guiName = String.Join("+", primaryResources.Select(m => m.definition.name).ToArray()) + "<->" + String.Join("+", secondaryResources.Select(m => m.definition.name).ToArray());
            else
                convertPercentageField.guiName = sliderText;

            convertPercentageFlightFloatRange = convertPercentageField.uiControlFlight as UI_FloatRange;
            if (convertPercentageFlightFloatRange != null)
            {
                convertPercentageFlightFloatRange.maxValue = percentageMaxValue;
                convertPercentageFlightFloatRange.minValue = percentageMinValue;
                convertPercentageFlightFloatRange.stepIncrement = percentageStepIncrement;
                convertPercentageFlightFloatRange.affectSymCounterparts = percentageSymetry ? UI_Scene.All : UI_Scene.None;
            }

            convertPercentageEditorFloatRange = convertPercentageField.uiControlEditor as UI_FloatRange;
            if (convertPercentageEditorFloatRange != null)
            {
                convertPercentageEditorFloatRange.maxValue = percentageMaxValue;
                convertPercentageEditorFloatRange.minValue = percentageMinValue;
                convertPercentageEditorFloatRange.stepIncrement = percentageStepIncrement;
                convertPercentageEditorFloatRange.affectSymCounterparts = percentageSymetry ? UI_Scene.All : UI_Scene.None;
            }
        }

        public void Update()
        {
            // exit if definition was not found
            if (hasNullDefinitions)
            {
                convertPercentageField.guiActive = false;
                primaryChangeField.guiActive = false;
                secondaryChangeField.guiActive = false;
                return;
            }

            // in edit mode only show when primary resources are present
            if (requiresPrimaryLocalInEditor && HighLogic.LoadedSceneIsEditor)
            {
                convertPercentageField.guiActiveEditor = primaryResources.All(m => part.Resources.Contains( m.definition.id));
                return;
            }

            // in flight mode, hide control if primary resources are not present
            if (requiresPrimaryLocalInFlight && HighLogic.LoadedSceneIsFlight && !primaryResources.All(m => part.Resources.Contains(m.definition.id)))
            {
                 // hide interface and exit
                 convertPercentageField.guiActive = false;
                 primaryChangeField.guiActive = false;
                 secondaryChangeField.guiActive = false;
                 return;
            }

            if (!HighLogic.LoadedSceneIsFlight)
                return;

            foreach (var resource in primaryResources)
            {
                part.GetConnectedResourceTotals(resource.definition.id, out var currentAmount, out var maxAmount);

                if (maxAmount == 0)
                {
                    convertPercentageField.guiActive = false;
                    primaryChangeField.guiActive = false;
                    secondaryChangeField.guiActive = false;
                    return;
                }

                resource.currentAmount = currentAmount;
                resource.maxAmount = maxAmount;
            }

            foreach (var resource in secondaryResources)
            {
                part.GetConnectedResourceTotals(resource.definition.id, out var currentAmount, out var maxAmount);

                if (maxAmount == 0)
                {
                    convertPercentageField.guiActive = false;
                    primaryChangeField.guiActive = false;
                    secondaryChangeField.guiActive = false;
                    return;
                }

                resource.currentAmount = currentAmount;
                resource.maxAmount = maxAmount;
            }

            convertPercentageField.guiActive = true;
        }

        public void FixedUpdate()
        {
            if (HighLogic.LoadedSceneIsEditor)
                return;

            _fixedUpdates++;
            if (KerbalismConverts)
            {
                ShowKerbalismRates();
                return;
            }

            var fixedDeltaTime = (double)(decimal)TimeWarp.fixedDeltaTime;

            // only process if we have some meaningfull resource
            if (!convertPercentageField.guiActive)
                return;

            changedFieldCounter++;

            foreach (var resource in primaryResources)
            {
                part.GetConnectedResourceTotals(resource.definition.id, out var currentAmount, out var maxAmount);

                if (maxAmount == 0)
                    return;

                resource.currentAmount = currentAmount;
                resource.maxAmount = maxAmount;
            }

            foreach (var resource in secondaryResources)
            {
                part.GetConnectedResourceTotals(resource.definition.id, out var currentAmount, out var maxAmount);

                if (maxAmount == 0)
                    return;

                resource.currentAmount = currentAmount;
                resource.maxAmount = maxAmount;
            }

            primaryResources.ForEach(m => m.amountRatio = m.currentAmount / m.maxAmount);
            secondaryResources.ForEach(m => m.amountRatio = m.currentAmount / m.maxAmount);

            var percentageRatio = Math.Abs(convertPercentage) / 100d;

            retreivePrimary = false;
            retrieveSecondary = false;

            if (convertPercentage > 0)
            {
                if (secondaryResources.Any(m => percentageRatio > m.amountRatio))
                {
                    retreivePrimary = true;
                    neededAmount = secondaryResources.Min(m => Math.Max(percentageRatio - m.amountRatio, 0) * m.maxAmount / m.conversionRatio);
                    primaryResources.ForEach(m => m.retrieveAmount = neededAmount);
                }
                else if (percentageMinValue < 0)
                {
                    retrieveSecondary = true;
                    availableSpaceInTarget = primaryResources.Min(m => (m.maxAmount - m.currentAmount) / m.conversionRatio);
                    secondaryResources.ForEach(m => m.retrieveAmount = Math.Min((Math.Max(m.amountRatio - percentageRatio, 0)) * m.maxAmount, availableSpaceInTarget));
                }
            }
            else if (convertPercentage < 0)
            {
                if (primaryResources.Any(m => percentageRatio > m.amountRatio))
                {
                    retrieveSecondary = true;
                    neededAmount = primaryResources.Min(m => Math.Max(percentageRatio - m.amountRatio, 0) * m.maxAmount / m.conversionRatio);
                    secondaryResources.ForEach(m => m.retrieveAmount = neededAmount);
                }
                else if (percentageMaxValue > 0)
                {
                    retreivePrimary = true;
                    availableSpaceInTarget = secondaryResources.Min(m => (m.maxAmount - m.currentAmount) / m.conversionRatio);
                    primaryResources.ForEach(m => m.retrieveAmount = Math.Min((Math.Max(m.amountRatio - percentageRatio, 0)) * m.maxAmount, availableSpaceInTarget));
                }
            }

            transferRate = 0;
            conversionRatio = 0;

            if (retreivePrimary && primaryResources.Any(r => r.retrieveAmount > 0))
            {
                foreach (var primaryResource in primaryResources)
                {
                    transferRate = primaryResource.transferRate;
                    var fixedTransferRate = transferRate * fixedDeltaTime;

                    if (fixedTransferRate == 0)
                        continue;

                    double powerReceivedRatio = 1;
                    if (primaryConversionCostPower)
                    {
                        part.GetConnectedResourceTotals(definitionPrimaryPowerResource.id, out var powerCurrentAmount, out var powerMaxAmount);

                        var powerStorageRatio = powerMaxAmount > 0 ? powerCurrentAmount / powerMaxAmount : 0;
                        var availablePower = powerMaxAmount * Math.Max(0, powerStorageRatio - PowerUsagePercentageRatio);

                        var transferRatio = primaryResource.retrieveAmount >= fixedTransferRate ? 1 : primaryResource.retrieveAmount / fixedTransferRate;
                        var maximumPower = transferRatio * maxPowerPrimary * fixedDeltaTime * primaryConversionEnergyMult;

                        requestedPower = Math.Min(availablePower, maximumPower);
                        var receivedPower = part.RequestResource(definitionPrimaryPowerResource.id, requestedPower);
                        powerReceivedRatio = requestedPower > 0 ? receivedPower / requestedPower : 0;
                    }

                    var fixedRequest = Math.Min(fixedTransferRate, primaryResource.retrieveAmount);

                    var fixedPrimaryRequest = fixedRequest * powerReceivedRatio;

                    var receivedSourceAmountFixed = part.RequestResource(primaryResource.definition.id, fixedPrimaryRequest);

                    primaryChange = -(float)(receivedSourceAmountFixed / fixedDeltaTime);

                    if (primaryChange != 0)
                        changedFieldCounter = 0;

                    primaryChangeField.guiActive = changedFieldCounter < 50;

                    double createdAmount = 0;

                    foreach (var secondary in secondaryResources)
                    {
                        conversionRatio = secondary.conversionRatio;
                        var requestedTargetAmount = -receivedSourceAmountFixed * conversionRatio;

                        var secondaryRequestResult = part.RequestResource(secondary.definition.id, requestedTargetAmount);

                        secondaryChange = -(float)(secondaryRequestResult / fixedDeltaTime);
                        secondaryChangeField.guiActive = secondaryChange != 0;

                        var receivedTargetAmount = secondaryRequestResult / conversionRatio;

                        createdAmount += receivedTargetAmount;
                    }

                    var returned = part.RequestResource(primaryResource.definition.id, createdAmount + receivedSourceAmountFixed);
                    primaryResource.retrieveAmount = primaryResource.retrieveAmount - receivedSourceAmountFixed - returned;
                }
            }
            else if (retrieveSecondary && secondaryResources.Any(r => r.retrieveAmount > 0))
            {
                foreach (var secondaryResource in secondaryResources)
                {
                    transferRate = secondaryResource.transferRate;

                    var fixedTransferRate = transferRate * fixedDeltaTime;

                    if (fixedTransferRate == 0)
                        continue;

                    double powerReceiverRatio = 1;
                    if (secondaryConversionCostPower)
                    {
                        part.GetConnectedResourceTotals(definitionSecondaryPowerResource.id, out var powerCurrentAmount, out var powerMaxAmount);

                        var powerStorageRatio = powerMaxAmount > 0 ? powerCurrentAmount / powerMaxAmount : 0;
                        var availablePower = powerMaxAmount * Math.Max(0, powerStorageRatio - PowerUsagePercentageRatio);

                        var transferRatio = secondaryResource.retrieveAmount >= fixedTransferRate ? 1 : secondaryResource.retrieveAmount / fixedTransferRate;
                        var maximumPower = transferRatio * maxPowerPrimary * fixedDeltaTime * secondaryConversionEnergMult;

                        requestedPower = Math.Min(availablePower, maximumPower);
                        var receivedPower = part.RequestResource(definitionSecondaryPowerResource.id, requestedPower);
                        powerReceiverRatio = requestedPower > 0 ? receivedPower / requestedPower : 0;
                    }

                    var fixedRequest = Math.Min(fixedTransferRate, secondaryResource.retrieveAmount);
                    var receivedSourceAmountFixed = part.RequestResource(secondaryResource.definition.id, fixedRequest * powerReceiverRatio);

                    secondaryChange = -(float)(receivedSourceAmountFixed / fixedDeltaTime);
                    secondaryChangeField.guiActive = secondaryChange != 0;

                    double createdAmount = 0;

                    foreach (var primary in primaryResources)
                    {
                        conversionRatio = primary.conversionRatio;
                        var requestedTargetAmount = -receivedSourceAmountFixed * conversionRatio;

                        var primaryRequestResult = part.RequestResource(primary.definition.id, requestedTargetAmount);

                        primaryChange = -(float)(primaryRequestResult / fixedDeltaTime);

                        if (primaryChange != 0)
                            changedFieldCounter = 0;

                        primaryChangeField.guiActive = changedFieldCounter < 50;

                        var receivedTargetAmount = primaryRequestResult / conversionRatio;

                        createdAmount += receivedTargetAmount;
                    }

                    var returned = part.RequestResource(secondaryResource.definition.id, createdAmount + receivedSourceAmountFixed);
                    secondaryResource.retrieveAmount = secondaryResource.retrieveAmount - receivedSourceAmountFixed - returned;
                }
            }
            else
            {
                secondaryChangeField.guiActive = changedFieldCounter < 50;
                primaryChangeField.guiActive = changedFieldCounter < 50;
            }
        }

        public override string GetInfo()
        {
            // Fork: a converter of a resource that is gone does nothing; the module stays — the saved ones are told by their order (Г1 п. 5)
            var gone = ReplacedResource.Rule?.From;
            if (gone != null && (primaryResourceNames + ";" + secondaryResourceNames).Split(';', ',').Any(n => n.Trim() == gone)) return string.Empty;
            return "Primary: " + primaryResourceNames + "\n" + "Secondary: " + secondaryResourceNames ;
        }

        // ---------- loaded vessel simulated by Kerbalism (see ConverterLoaded) ----------

        /// <summary>FixedUpdate calls of this module, and the count at Kerbalism's last ResourceUpdate of a pair it runs.</summary>
        [NonSerialized] private int _fixedUpdates;
        [NonSerialized] private int _kerbalismAtUpdate = int.MinValue / 2;
        /// <summary>Rates of Kerbalism's last step, units per second: negative — taken, positive — made.</summary>
        [NonSerialized] private float _kerbalismPrimaryRate;
        [NonSerialized] private float _kerbalismSecondaryRate;

        /// <summary>
        /// Kerbalism converts for this module: it called ResourceUpdate within the last two physics steps of the module
        /// (the order of Kerbalism's and the module's FixedUpdate within a step is not fixed). It stops calling — Kerbalism
        /// removed, the vessel no longer simulated — and FixedUpdate converts again from the third step.
        /// </summary>
        private bool KerbalismConverts => _fixedUpdates - _kerbalismAtUpdate <= 2;

        /// <summary>
        /// Kerbalism, loaded vessel, every physics step of the vessel (found by name, as Kerbalism looks it up:
        /// ResourceUpdateDelegate; no Kerbalism type in the signature). Pairs the background does not run stay in
        /// FixedUpdate. The step counts as Kerbalism's (FixedUpdate stands aside) only when it went through: on an
        /// exception FixedUpdate converts as before — Kerbalism does not catch around this call, so nothing may escape
        /// it (an exception would end Kerbalism's whole physics step, for every vessel).
        /// </summary>
        // ReSharper disable once UnusedMember.Global - called by Kerbalism through reflection
        public string ResourceUpdate(Dictionary<string, double> availableResources, List<KeyValuePair<string, double>> resourceChangeRequest)
        {
            try
            {
                if (!HighLogic.LoadedSceneIsFlight || hasNullDefinitions || primaryResources == null || secondaryResources == null
                    || primaryResources.Count != 1 || secondaryResources.Count != 1)
                    return ConverterLoaded.Title;
                var cfg = BackgroundConfig;
                if (cfg == null || !cfg.Runs)
                    return ConverterLoaded.Title;

                _kerbalismPrimaryRate = 0;
                _kerbalismSecondaryRate = 0;
                // FixedUpdate's own gate: the slider at 0, or hidden by Update (no tank of the pair in the part's crossfeed
                // set, e.g. behind a closed docking port) — the player cannot see or stop it, so nothing is converted
                if (convertPercentage == 0 || convertPercentageField == null || !convertPercentageField.guiActive
                    || (requiresPrimaryLocalInFlight && !part.Resources.Contains(cfg.Primary)))
                {
                    _kerbalismAtUpdate = _fixedUpdates;
                    return ConverterLoaded.Title;
                }

                // FixedUpdate's numbers (OnStart, after TweakScale): the rates, the ratio and the price of a unit
                var primary = primaryResources[0];
                var secondary = secondaryResources[0];
                var pair = new ConverterPair
                {
                    SecondaryPerPrimary = secondary.conversionRatio,
                    PrimaryRate = primary.transferRate,
                    SecondaryRate = secondary.transferRate,
                };
                // Kerbalism's step: it multiplies the rates by TimeWarp.fixedDeltaTime of this FixedUpdate (Kerbalism.elapsed_s)
                double seconds = TimeWarp.fixedDeltaTime;
                if (!ConverterLoaded.Step(this, cfg, pair,
                        ConverterStep.EnergyPerUnit(maxPowerPrimary, primaryConversionEnergyMult, primary.transferRate),
                        ConverterStep.EnergyPerUnit(maxPowerPrimary, secondaryConversionEnergMult, secondary.transferRate),
                        seconds, availableResources, resourceChangeRequest, out var plan))
                    return ConverterLoaded.Title; // failed (logged): not Kerbalism's step, FixedUpdate takes over

                _kerbalismAtUpdate = _fixedUpdates;
                if (!plan.IsEmpty)
                {
                    float taken = -(float)(plan.SourceTaken / seconds);
                    float made = (float)(plan.TargetMade / seconds);
                    _kerbalismPrimaryRate = plan.PrimaryToSecondary ? taken : made;
                    _kerbalismSecondaryRate = plan.PrimaryToSecondary ? made : taken;
                }
            }
            catch (Exception e)
            {
                ConverterLoaded.LogFailure("ResourceUpdate", this, e);
            }
            return ConverterLoaded.Title;
        }

        /// <summary>The rate fields of the part window, as FixedUpdate shows them, from Kerbalism's last step.</summary>
        private void ShowKerbalismRates()
        {
            if (!convertPercentageField.guiActive)
                return;
            changedFieldCounter++;
            primaryChange = _kerbalismPrimaryRate;
            secondaryChange = _kerbalismSecondaryRate;
            if (primaryChange != 0)
                changedFieldCounter = 0;
            primaryChangeField.guiActive = changedFieldCounter < 50;
            secondaryChangeField.guiActive = secondaryChange != 0;
        }

        [NonSerialized] private ConverterBackground.Config _backgroundConfig;

        /// <summary>
        /// The numbers the background step uses (built once from the config fields; on a prefab OnStart never runs). On a
        /// flight module (OnSave) TweakScale may have scaled the powers: only names and flags are used there.
        /// </summary>
        internal ConverterBackground.Config BackgroundConfig => _backgroundConfig ?? (_backgroundConfig = ConverterBackground.Build(this));

        /// <summary>The crossfeed list of the last save or load, written again while the part's crossfeed set is not built.</summary>
        [NonSerialized] private string _lastCrossfeed;
        private static bool _onSaveErrorLogged;

        public override void OnLoad(ConfigNode node)
        {
            base.OnLoad(node);
            if (node != null && node.HasValue(ConverterBackground.CrossfeedKey))
                _lastCrossfeed = node.GetValue(ConverterBackground.CrossfeedKey);
        }

        /// <summary>
        /// In flight, a converter that acts writes the parts of its crossfeed set holding its resources, so that in the
        /// background it reads the same tanks (see ConverterBackground).
        /// </summary>
        public override void OnSave(ConfigNode node)
        {
            base.OnSave(node);
            try
            {
                if (!HighLogic.LoadedSceneIsFlight || vessel == null || part == null || hasNullDefinitions || convertPercentage == 0
                    || primaryResources == null || secondaryResources == null)
                    return;
                var cfg = BackgroundConfig;
                if (cfg == null || !cfg.Runs || !cfg.NeedsCrossfeed)
                    return;
                if (requiresPrimaryLocalInFlight && !part.Resources.Contains(cfg.Primary))
                    return;
                ConverterBackground.SaveCrossfeed(this, node, cfg.Primary, cfg.Secondary, ref _lastCrossfeed);
            }
            catch (Exception e)
            {
                // every converter module of every tank saves: one line for the game session is enough
                if (!_onSaveErrorLogged)
                {
                    _onSaveErrorLogged = true;
                    UnityEngine.Debug.LogError("[IFS] resource converter OnSave failed (part " + (part != null ? part.partInfo?.name : "?")
                        + "; further OnSave failures are not logged): " + e);
                }
            }
        }

        /// <summary>Kerbalism, unloaded vessel, every background step (see ConverterBackground).</summary>
        // ReSharper disable once UnusedMember.Global - called by Kerbalism through reflection
        public static string BackgroundUpdate(Vessel v, ProtoPartSnapshot part_snapshot, ProtoPartModuleSnapshot module_snapshot,
            PartModule proto_part_module, Part proto_part, Dictionary<string, double> availableResources,
            List<KeyValuePair<string, double>> resourceChangeRequest, double elapsed_s) =>
            ConverterBackground.Step(proto_part_module as InterstellarResourceConverter, v, part_snapshot, module_snapshot,
                availableResources, resourceChangeRequest, elapsed_s);

        /// <summary>
        /// Call on on offline vessel to process Resource Converter
        /// </summary>
        /// <param name="vessel"></param>
        public static void UpdateResourceConverterOffline(Vessel vessel)
        {
            foreach (var protoPart in vessel.protoVessel.protoPartSnapshots)
            {
                var interstellarResourceConverter = protoPart.modules.FirstOrDefault(m => m.moduleName == "InterstellarResourceConverter");

                if (interstellarResourceConverter == null) continue;

                string primaryConversionEnergyResource = interstellarResourceConverter.moduleValues.GetValue("primaryConversionEnergyResource");
                string secondaryConversionEnergyResource = interstellarResourceConverter.moduleValues.GetValue("secondaryConversionEnergResource");

                int matchCount = 0;

                foreach (var protoResource in protoPart.resources)
                {
                    if (protoResource.resourceName == primaryConversionEnergyResource)
                    {
                        protoResource.amount = protoResource.maxAmount;
                        matchCount++;
                    }
                    else if (protoResource.resourceName == secondaryConversionEnergyResource)
                    {
                        protoResource.amount = protoResource.maxAmount;
                        matchCount++;
                    }

                    if (matchCount == 2)
                        break;
                }
            }
        }
    }
}
