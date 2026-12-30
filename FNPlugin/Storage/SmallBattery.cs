using System;

namespace FNPlugin.Storage
{
    /// <summary>
    /// Fork (todo/battery-small-radial-tz.md of the main project, БТВ8, 2026-12-30): the honest mass and cargo volume of a battery made smaller than its own size with TweakScale. TweakScale counts the mass by
    /// the cube, but the case of a small battery is heavier than its share: at a quarter of the size the cube is 1.4 to 2.3 times too light. The mass of a battery is its cells and a case of
    /// max(shellK * cells^(2/3) + shellFixedKg, shellMin * cells) kg (rule БТ2); what the cube lacks of it is added here. From 100 % up nothing is added: ships that fly weigh as before.
    /// The charge and the price stay by the cube. The volume of the part as cargo TweakScale leaves as it was: here it goes by the cube too (an inventory reads it from the stored part with KSP Community
    /// Fixes, from the prefab without it).
    /// </summary>
    public class SmallBattery : PartModule, IPartMassModifier
    {
        /// <summary>The cells of the battery at its own size, kg; the subtype of B9PartSwitch writes the number of the chosen ones when it starts. Saved: a part taken out of an
        /// inventory and put back is weighed without starting, its modules are off until it is on a ship.</summary>
        [KSPField(isPersistant = true)] public double cellsKg;
        [KSPField] public double shellK = 0.7;
        [KSPField] public double shellFixedKg = 0.2;
        [KSPField] public double shellMin = 0.25;

        private static bool _warned;
        private PartModule _tweakScale;
        private BaseField _current, _default;
        private double _packed = -1;

        public override void OnStart(StartState state)
        {
            Pack();
        }

        private void Update()
        {
            if (HighLogic.LoadedSceneIsEditor && Size() != _packed) Pack();
        }

        /// <summary>TweakScale says so by name (Part.SendEvent): the part was scaled. It reaches a part that is not on the ship yet, its modules off, too.</summary>
        [KSPEvent(guiActive = false, guiActiveEditor = false, active = true)]
        public void OnPartScaleChanged(BaseEventDetails data)
        {
            Pack();
        }

        /// <summary>The volume of the part as cargo by its size; the prefab's from 100 % up.</summary>
        private void Pack()
        {
            _packed = Size();
            var cargo = part.FindModuleImplementing<ModuleCargoPart>();
            var own = part.partInfo?.partPrefab?.FindModuleImplementing<ModuleCargoPart>();
            if (cargo == null || own == null || own.packedVolume <= 0) return;
            cargo.packedVolume = _packed > 0 && _packed < 1 ? (float)(own.packedVolume * _packed * _packed * _packed) : own.packedVolume;
        }

        public float GetModuleMass(float defaultMass, ModifierStagingSituation sit)
        {
            var size = Size();
            if (cellsKg <= 0 || size <= 0 || size >= 1) return 0;
            var cube = size * size * size;
            return (float)((MassKg(cellsKg * cube) - MassKg(cellsKg) * cube) / 1000);
        }

        public ModifierChangeWhen GetModuleMassChangeWhen()
        {
            return ModifierChangeWhen.CONSTANTLY;
        }

        private double MassKg(double cells)
        {
            return cells + Math.Max(shellK * Math.Pow(cells, 2.0 / 3.0) + shellFixedKg, shellMin * cells);
        }

        /// <summary>The size as TweakScale has it, 1 — the part's own; 1 without TweakScale.</summary>
        private double Size()
        {
            // not found — looked for again: the part may be still being put together
            if (_tweakScale == null)
            {
                foreach (PartModule module in part.Modules)
                {
                    if (module.moduleName != "TweakScale") continue;
                    _tweakScale = module;
                    _current = module.Fields["currentScale"];
                    _default = module.Fields["defaultScale"];
                    if ((_current == null || _default == null) && !_warned)
                    {
                        _warned = true;
                        UnityEngine.Debug.LogWarning("[KSPI]: SmallBattery: TweakScale has no currentScale or defaultScale any more: small batteries weigh by the cube");
                    }
                    break;
                }
            }
            if (_current == null || _default == null) return 1;
            var usual = Convert.ToDouble(_default.GetValue(_tweakScale));
            return usual > 0 ? Convert.ToDouble(_current.GetValue(_tweakScale)) / usual : 1;
        }
    }
}
