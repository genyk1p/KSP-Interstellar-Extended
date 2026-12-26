using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using FNPlugin.Constants;
using FNPlugin.Powermanagement;
using FNPlugin.Propulsion;
using FNPlugin.Refinery.Activity;
using FNPlugin.Refinery.Core;
using FNPlugin.Resources;
using UnityEngine;

namespace FNPlugin.Refinery
{
    /// <summary>
    /// The big dish (kspieParticleScoop) collects gas above the air only while engines of low thrust keep the orbit (todo/scoop-tz.md К3 of the main project;
    /// rules economy/rules_scoop.txt СГ3–СГ7). «Collect gas» makes a trial on the live ship (ScoopTrial): the engines are brought to the thrust the gas
    /// pushes back with, and what they take is recorded here. From then on nothing burns and the orbit stands still: every step takes the recorded
    /// propellant, power and engine hours, gives the recorded gas and heat — the same count for a ship in the player's hands, on warp and unloaded
    /// (Background/ScoopConsumer runs the snapshot of this module). The states and the reasons to stop — Core/ScoopRules.
    /// Gas and propellant go through Kerbalism (<see cref="ResourceUpdate"/>, found by name), the power through the dish's InterstellarPowerSupply.
    /// Saved whole in the KSPFields below; nothing is caught up on load.
    /// Homestead reads scoopState, scoopKeeping, scoopStopReason, scoopRefused, scoopExtra, scoopGasTPerDay, scoopPropellant and calls <see cref="ScoopMeasure"/> — by these names.
    /// </summary>
    [KSPModule("#LOC_KSPIE_Scoop_Module")]
    public class ScoopOrbitKeeping : ResourceSuppliableModule
    {
        public const string Group = "ScoopOrbitKeeping";
        public const string GroupTitle = "#LOC_KSPIE_Scoop_Group";
        /// <summary>The process name of its gas in the counter of the field trials (TrialOutput): not the refinery's AtmosphereProcessor.</summary>
        public const string TrialProcess = "OrbitScoop";
        /// <summary>The background step's marker of this module's node (BackgroundConsumers.ConsumerMarker).</summary>
        public const string ConsumerKind = "Scoop";

        /// <summary>A name of ScoopState.</summary>
        [KSPField(isPersistant = true)] public string scoopState = nameof(ScoopState.Off);
        /// <summary>Working, or waiting for room: the mode is on and answers for the orbit.</summary>
        [KSPField(isPersistant = true)] public bool scoopKeeping;
        /// <summary>Why it stopped, for the player; empty — it did not, or the player switched it off.</summary>
        [KSPField(isPersistant = true)] public string scoopStopReason = "";
        /// <summary>scoopStopReason is of a trial that did not succeed: a whole sentence, the scoop never ran.</summary>
        [KSPField(isPersistant = true)] public bool scoopRefused;
        /// <summary>What is aboard over the record while it waits for that (WaitDocked): the title of the first such part. Not saved.</summary>
        [KSPField] public string scoopExtra = "";
        /// <summary>Gas collected a day of Kerbin, t, before the engine eats of it.</summary>
        [KSPField(isPersistant = true)] public double scoopGasTPerDay;

        // the record of the trial, all by the average over a turn of the orbit
        /// <summary>Collected and eaten by the engines, t/s («Resource=t;…», ScoopRules.Write).</summary>
        [KSPField(isPersistant = true)] public string scoopGas = "", scoopPropellant = "";
        [KSPField(isPersistant = true)] public double scoopEngineMW, scoopLiquefyMW;
        /// <summary>The share of the engines' power that is waste heat.</summary>
        [KSPField(isPersistant = true)] public double scoopHeatShare;
        /// <summary>The force of the gas at the periapsis and the apoapsis, kN, their altitudes, km, and the body it was at.</summary>
        [KSPField(isPersistant = true)] public double scoopPeriapsisKN, scoopApoapsisKN, scoopPeriapsisKm, scoopApoapsisKm;
        [KSPField(isPersistant = true)] public string scoopBody = "";
        /// <summary>«flightID:cfg name,…»: every part of the ship; the dishes and the engines of the mode.</summary>
        [KSPField(isPersistant = true)] public string scoopParts = "", scoopDishes = "", scoopEngines = "";
        /// <summary>«The engine breaks soon» is said already.</summary>
        [KSPField(isPersistant = true)] public bool scoopWarned;
        /// <summary>A letter the game would not take yet (written by the background step).</summary>
        [KSPField(isPersistant = true)] public string scoopLetter = "";
        /// <summary>While a trial goes on: «flightID:independent:percent;…;power:priority» — the throttles of its engines and the dish's place in the queue for power as the player had them (a save in the middle).</summary>
        [KSPField(isPersistant = true)] public string scoopTrialEngines = "";

        [KSPField(groupName = Group, groupDisplayName = GroupTitle, guiActive = false, guiName = "#LOC_KSPIE_Scoop_FieldState")] public string stateText = "";
        [KSPField(groupName = Group, groupDisplayName = GroupTitle, guiActive = false, guiName = "#LOC_KSPIE_Scoop_FieldForce")] public string forceText = "";
        [KSPField(groupName = Group, groupDisplayName = GroupTitle, guiActive = false, guiName = "#LOC_KSPIE_Scoop_FieldGas")] public string gasText = "";
        [KSPField(groupName = Group, groupDisplayName = GroupTitle, guiActive = false, guiName = "#LOC_KSPIE_Scoop_FieldObstacle")] public string obstacleText = "";

        private const int PartsCheckFrames = 50;

        private AtmosphereProcessor _process;
        private InterstellarRefineryController _refinery;
        private InterstellarPowerSupply _power;
        private ScoopTrial _trial;
        private TrialOutput _output;

        private Dictionary<string, double> _net = new Dictionary<string, double>();
        private readonly List<ScoopTank> _tanks = new List<ScoopTank>();
        private readonly Dictionary<string, KeyValuePair<double, double>> _levels = new Dictionary<string, KeyValuePair<double, double>>();
        private ScoopAverage _average;    // not saved: gathered anew after a load
        private double _share;            // of the last physics step the mode worked: its working part × the power it got
        private int _grace;               // physics steps left that are not judged
        private int _warpIndex;
        private int _frames;
        private int _partCount = -1;
        private int _partsChangedAt = -1000;  // _frames: a vessel just parted has no orbit of its own for some steps
        private bool _partsChanged, _started, _recordRead, _tanksFailed;
        private int _kerbalismAt = -1000; // _frames at Kerbalism's last ResourceUpdate
        private float _shownAt = -10;
        private List<Part> _engineParts = new List<Part>(), _dishParts = new List<Part>();
        // Homestead's measure (ScoopMeasure): not saved
        private bool _vent, _judge = true;

        private ConfigNode _loadedBackgroundValues;
        private bool _backgroundErrorLogged;

        /// <summary>What the mode stored, until Homestead takes it (TrialOutput).</summary>
        public TrialOutput Trial => _output ?? (_output = new TrialOutput(this));

        public ScoopState State => Enum.TryParse(scoopState, out ScoopState state) ? state : ScoopState.Off;

        /// <summary>A trial is going on now.</summary>
        public bool Trying => _trial != null;

        // ---------------------------------------------------------------- the game's calls

        public override void OnLoad(ConfigNode node)
        {
            base.OnLoad(node);
            _loadedBackgroundValues = Background.BackgroundSnapshot.CopyBackgroundValues(node);
            Trial.Load(node);
        }

        public override void OnSave(ConfigNode node)
        {
            base.OnSave(node);
            if (HighLogic.LoadedSceneIsFlight)
                Background.BackgroundSnapshot.Save(this, node, _started, _loadedBackgroundValues, SaveBackgroundValues, ref _backgroundErrorLogged);
            Trial.Save(node);
        }

        /// <summary>The background step reads the fields above; these say whose node it is and in what order it is served.</summary>
        private void SaveBackgroundValues(ConfigNode node)
        {
            node.SetValue(Background.BackgroundConsumers.ConsumerMarker, ConsumerKind, true);
            node.SetValue(Background.BackgroundSnapshot.Active, scoopKeeping.ToString(), true);
            node.SetValue(Background.BackgroundConsumers.Priority, (_power != null ? _power.PowerPriority : 4).ToString(CultureInfo.InvariantCulture), true);
        }

        public override void OnStart(StartState state)
        {
            resourcesToSupply = new[] { ResourceSettings.Config.WasteHeatInMegawatt };
            base.OnStart(state);
            _process = part.FindModuleImplementing<AtmosphereProcessor>();
            _refinery = part.FindModuleImplementing<InterstellarRefineryController>();
            _power = part.FindModuleImplementing<InterstellarPowerSupply>();
            _warpIndex = TimeWarp.CurrentRateIndex;
            _grace = ScoopConfig.Numbers != null ? (int)ScoopConfig.Numbers.GraceFrames : 0;
            if (state == StartState.Editor)
            {
                Forget();
                ShowRows(false);
            }
            GameEvents.onVesselWasModified.Add(OnVesselModified);
        }

        public void OnDestroy()
        {
            GameEvents.onVesselWasModified.Remove(OnVesselModified);
            // the dish blown up in the middle of a trial: its engines would thrust on by themselves, with nothing to brake them
            _trial?.Release(false);
            _trial = null;
        }

        private void OnVesselModified(Vessel changed)
        {
            if (changed == vessel) _partsChanged = true;
        }

        public void Update()
        {
            if (!_started || !HighLogic.LoadedSceneIsFlight || vessel == null || Time.realtimeSinceStartup - _shownAt < 0.5f) return;
            _shownAt = Time.realtimeSinceStartup;
            Show();
        }

        public void FixedUpdate()
        {
            if (!HighLogic.LoadedSceneIsFlight || vessel == null || !vessel.loaded) return;
            if (ScoopConfig.Numbers == null)   // SCOOP_KEEPING not read: the reason is in KSP.log
            {
                if (State != ScoopState.Off) Stop(ScoopTexts.L("Stop_Error"));
                return;
            }
            // the parts of a ship being loaded start one after another, with physics steps between: the engines may not be there yet
            if (!_started && !(FlightGlobals.ready && vessel.parts.All(p => p.started))) return;
            _frames++;
            _share = 0;
            try
            {
                if (!_started)
                {
                    _started = true;
                    if (scoopTrialEngines.Length > 0) BreakOffSavedTrial();
                    SendLetter();
                }
                if (_trial != null)
                {
                    StepTrial();
                    return;
                }
                if (State == ScoopState.Off) return;
                if (_tanksFailed)
                {
                    _tanksFailed = false;
                    Stop(ScoopTexts.L("Stop_Error"));
                    return;
                }
                if (TimeWarp.CurrentRateIndex != _warpIndex)
                {
                    _warpIndex = TimeWarp.CurrentRateIndex;
                    _grace = (int)ScoopConfig.Numbers.GraceFrames;
                    _average = new ScoopAverage();
                }
                Step(ScoopConfig.Numbers);
            }
            catch (Exception e)
            {
                Debug.LogError("[KSPI]: scoop of " + vessel.vesselName + " failed: " + e);
                if (_trial != null) EndTrial(ScoopTexts.L("Stop_Error"));
                else Stop(ScoopTexts.L("Stop_Error"));
            }
        }

        // ---------------------------------------------------------------- a step of the mode

        private void Step(ScoopNumbers n)
        {
            if (!_recordRead) ReadRecord();
            if (!ScoopParameters.Honest) { Stop(ScoopTexts.L("Stop_Setting")); return; }
            if (_partsChanged || vessel.parts.Count != _partCount || _frames % PartsCheckFrames == 0)
            {
                if (_partsChanged || vessel.parts.Count != _partCount) _partsChangedAt = _frames;
                CheckParts();
                if (State == ScoopState.Off) return;
            }
            if (State == ScoopState.WaitDocked) return;
            if (_frames % PartsCheckFrames == 1 && Settled && !OrbitStands(n)) return;

            var seconds = (double)TimeWarp.fixedDeltaTime;
            if (State == ScoopState.WaitFull && !_vent && _frames % 10 != 0) return;
            ReadTanks();
            var step = ScoopRules.Before(State, _tanks, seconds, _vent, n);
            if (step.Stop != null) { Stop(ScoopTexts.L("Stop_" + step.Stop, TankGases(vessel.mainBody), PropellantOf())); return; }
            if (step.State != State) SetState(step.State);
            if (step.State != ScoopState.Working) return;

            var asked = (scoopEngineMW + scoopLiquefyMW) * step.Work;
            var got = CheatOptions.InfiniteElectricity ? asked : _power.ConsumeMegajoulesPerSecond(asked);
            var power = asked > 0 ? Math.Min(1, got / asked) : 1;
            _share = step.Work * power;
            if (!CheatOptions.IgnoreMaxTemperature)
                SupplyFnResourcePerSecondWithMax(scoopEngineMW * scoopHeatShare * _share, scoopEngineMW * scoopHeatShare, ResourceSettings.Config.WasteHeatInMegawatt);

            foreach (var engine in _engineParts)
                RailsWear.AddKeeping(engine, seconds * _share);

            if (_grace > 0) _grace--;
            else if (_judge && !_average.Add(seconds * step.Work, power, n))
            {
                Stop(ScoopTexts.L("Stop_" + ScoopRules.StopNoPower, ScoopTexts.Short(scoopEngineMW + scoopLiquefyMW)));
                return;
            }
            // without Kerbalism, or in the steps it does not call for this vessel, the tanks are moved here
            if (_frames - _kerbalismAt > 2) MoveByGame(seconds);
        }

        /// <summary>
        /// Kerbalism, every physics step of a loaded vessel (looked up by name; no Kerbalism type in the signature): the rates it applies itself — made
        /// past it, they would stop the warp above ×1000 («incoherent behavior», FORK.md). Not more gas than the tanks have room for: Homestead's trials would
        /// take off what does not fit a second time. Nothing may escape: an exception would end Kerbalism's step for every vessel.
        /// </summary>
        // ReSharper disable once UnusedMember.Global - called by Kerbalism through reflection
        public string ResourceUpdate(Dictionary<string, double> availableResources, List<KeyValuePair<string, double>> resourceChangeRequest)
        {
            try
            {
                _kerbalismAt = _frames;
                double seconds = TimeWarp.fixedDeltaTime;
                if (_share > 0 && seconds > 0 && State == ScoopState.Working)
                    foreach (var tank in _tanks)
                    {
                        var density = PartResourceLibrary.Instance.GetDefinition(tank.Resource)?.density ?? 0;
                        if (!(density > 0)) continue;
                        var units = (ScoopRules.AmountAfter(tank, seconds, _share) - tank.AmountT) / density;
                        if (units == 0) continue;
                        resourceChangeRequest.Add(new KeyValuePair<string, double>(tank.Resource, units / seconds));
                        if (units > 0) Trial.Add(TrialProcess, tank.Resource, units);
                    }
            }
            catch (Exception e)
            {
                Debug.LogError("[KSPI]: scoop of " + vessel?.vesselName + ": the tanks not filled in this step: " + e);
                _tanksFailed = true;   // «on» with nothing moved is worse than stopped: the next step stops it
            }
            return ScoopTexts.L("Broker");
        }

        private void MoveByGame(double seconds)
        {
            foreach (var tank in _tanks)
            {
                var density = PartResourceLibrary.Instance.GetDefinition(tank.Resource)?.density ?? 0;
                if (!(density > 0)) continue;
                var units = (ScoopRules.AmountAfter(tank, seconds, _share) - tank.AmountT) / density;
                var moved = part.RequestResource(tank.Resource, -units, ResourceFlowMode.ALL_VESSEL);
                if (moved < 0) Trial.Add(TrialProcess, tank.Resource, -moved);
            }
        }

        private void ReadRecord()
        {
            _net = ScoopRules.Net(ScoopRules.Read(scoopGas), ScoopRules.Read(scoopPropellant));
            _recordRead = true;
        }

        /// <summary>The tanks of the recorded gases as Kerbalism counts them: over the whole vessel, the tap open.</summary>
        private void ReadTanks()
        {
            _levels.Clear();
            foreach (var p in vessel.parts)
                for (var i = 0; i < p.Resources.Count; i++)
                {
                    var r = p.Resources[i];
                    if (!r.flowState || !_net.ContainsKey(r.resourceName)) continue;
                    _levels.TryGetValue(r.resourceName, out var sum);
                    _levels[r.resourceName] = new KeyValuePair<double, double>(sum.Key + r.amount, sum.Value + r.maxAmount);
                }
            _tanks.Clear();
            foreach (var flow in _net)
            {
                if (flow.Value == 0) continue;
                _levels.TryGetValue(flow.Key, out var level);
                var density = PartResourceLibrary.Instance.GetDefinition(flow.Key)?.density ?? 0;
                _tanks.Add(new ScoopTank { Resource = flow.Key, NetT = flow.Value, AmountT = level.Key * density, CapacityT = level.Value * density });
            }
        }

        /// <summary>The orbit may be asked: half a second has passed since parts came or went.</summary>
        private bool Settled => _frames - _partsChangedAt > PartsCheckFrames / 2;

        /// <summary>СГ7: more parts than recorded — a ship is docked, wait; fewer — stopped; none of them — a new ship of the same drawing, off without a word.</summary>
        private void CheckParts()
        {
            _partsChanged = false;
            _partCount = vessel.parts.Count;
            var recorded = Ids(scoopParts);
            var here = new HashSet<uint>(vessel.parts.Select(p => p.flightID));
            if (vessel.situation == Vessel.Situations.PRELAUNCH || !recorded.Keys.Any(here.Contains))
            {
                if (State != ScoopState.Off) Debug.Log("[KSPI]: scoop of " + vessel.vesselName + ": none of the recorded parts is here (a ship built anew by its drawing) — off");
                Forget();
                return;
            }
            foreach (var id in recorded)
                if (!here.Contains(id.Key))
                {
                    Stop(ScoopTexts.L("Stop_PartGone", ScoopTexts.PartTitle(id.Value)));
                    return;
                }
            _engineParts = PartsOf(scoopEngines);
            _dishParts = PartsOf(scoopDishes);
            foreach (var engine in _engineParts)
            {
                if (RailsWear.LifeOf(engine)?.Broken == true || engine.Modules.OfType<ModuleEngines>().Any(e => !e.isEnabled))
                {
                    Stop(ScoopTexts.L("Stop_EngineBroken", ScoopTexts.Inner(engine.partInfo.title)));
                    return;
                }
                if (engine.Modules.OfType<ModuleEngines>().Any(e => e.EngineIgnited))
                {
                    Stop(ScoopTexts.L("Stop_EngineOn", ScoopTexts.Inner(engine.partInfo.title)));
                    return;
                }
            }
            WarnOfLife();
            if (_dishParts.Any(d => !d.FindModuleImplementing<AtmosphereProcessor>().Unfolded))
            {
                Stop(ScoopTexts.L("Stop_Folded"));
                return;
            }
            var extra = vessel.parts.FirstOrDefault(p => !recorded.ContainsKey(p.flightID));
            scoopExtra = extra != null ? ScoopTexts.Inner(extra.partInfo.title) : "";
            if (extra != null) SetState(ScoopState.WaitDocked);
            else if (State == ScoopState.WaitDocked && Settled && OrbitStands(ScoopConfig.Numbers)) SetState(ScoopState.Working);
        }

        /// <summary>The force at the ends of the orbit is the recorded one, at the same body, and its air is the recorded one; else it stops with the
        /// reason. Not asked while a ship is docked.</summary>
        private bool OrbitStands(ScoopNumbers n)
        {
            if (vessel.mainBody.name != scoopBody || vessel.situation == Vessel.Situations.ESCAPING)
            {
                Stop(ScoopTexts.L("Stop_OtherBody"));
                return false;
            }
            // the gas was split by the tables of the day it was switched on: an update of the mod may have put them right since
            if (!ScoopRules.SameAir(ScoopRules.Read(scoopGas), _process.Composition(vessel.mainBody)))
            {
                Stop(ScoopTexts.L("Stop_Air"));
                return false;
            }
            var pass = ScoopPass.Over(AtmosphereProcessor.OrbitAirOf(vessel), h => Density(vessel.mainBody, h), AreaOf(_dishParts), 0);
            if (Math.Abs(pass.PeriapsisKN - scoopPeriapsisKN) <= n.ForceDrift * scoopPeriapsisKN
                && Math.Abs(pass.ApoapsisKN - scoopApoapsisKN) <= n.ForceDrift * scoopApoapsisKN) return true;
            Stop(ScoopTexts.L("Stop_Orbit", Heights(scoopPeriapsisKm, scoopApoapsisKm), Heights(vessel.orbit.PeA / 1000, vessel.orbit.ApA / 1000)));
            return false;
        }

        /// <summary>Told once, by the engine that has the least left: the mark is one for all of them.</summary>
        private void WarnOfLife()
        {
            var n = ScoopConfig.Numbers;
            Part engine = null;
            var left = double.MaxValue;
            foreach (var e in _engineParts)
            {
                var life = RailsWear.LifeOf(e);
                if (life == null || !(life.Value.FailsAt > 0) || !(life.Value.FailsAt - life.Value.Worked < left)) continue;
                left = life.Value.FailsAt - life.Value.Worked;
                engine = e;
            }
            if (engine == null) return;
            if (left > n.WarnDays * n.DayS) { scoopWarned = false; return; }
            if (scoopWarned) return;
            scoopWarned = true;
            Say(ScoopTexts.L("EngineSoon", ScoopTexts.Inner(engine.partInfo.title), ScoopTexts.N(Math.Max(1, Math.Round(left / n.DayS)))));
        }

        // ---------------------------------------------------------------- states

        private void SetState(ScoopState state)
        {
            if (state == State) return;
            Debug.Log("[KSPI]: scoop of " + vessel.vesselName + ": " + scoopState + " -> " + state);
            scoopState = state.ToString();
            scoopKeeping = state == ScoopState.Working || state == ScoopState.WaitFull;
        }

        /// <summary>СГ7 «stopped»: off with the reason, a letter and a line on the screen; it is switched on anew by a trial.</summary>
        public void Stop(string reason)
        {
            SetState(ScoopState.Off);
            scoopStopReason = reason;
            scoopRefused = false;
            _average = new ScoopAverage();
            Say(ScoopTexts.L("Stopped", reason));
        }

        private void Say(string text)
        {
            Debug.Log("[KSPI]: scoop of " + vessel.vesselName + ": " + text);
            ScreenMessages.PostScreenMessage(vessel.vesselName + ": " + text, 15, ScreenMessageStyle.UPPER_CENTER);
            if (!ScoopTexts.Letter(vessel.vesselName, text)) scoopLetter = text;
        }

        /// <summary>A letter the background step could not send.</summary>
        private void SendLetter()
        {
            if (!string.IsNullOrEmpty(scoopLetter) && ScoopTexts.Letter(vessel.vesselName, scoopLetter)) scoopLetter = "";
        }

        /// <summary>Off without a word and without a record: the editor, a ship built anew from the drawing of a working one.</summary>
        private void Forget()
        {
            scoopState = nameof(ScoopState.Off);
            scoopKeeping = scoopWarned = scoopRefused = false;
            scoopStopReason = scoopGas = scoopPropellant = scoopBody = scoopParts = scoopDishes = scoopEngines = scoopTrialEngines = scoopLetter = "";
            scoopGasTPerDay = scoopEngineMW = scoopLiquefyMW = scoopHeatShare = scoopPeriapsisKN = scoopApoapsisKN = scoopPeriapsisKm = scoopApoapsisKm = 0;
            _recordRead = false;
        }

        /// <summary>The player folds the dish (AtmosphereProcessor.RetractScoop).</summary>
        internal void DishFolds()
        {
            if (_trial != null) EndTrial(ScoopTexts.L("Trial_Broken"));
            else if (State != ScoopState.Off) Stop(ScoopTexts.L("Stop_Folded"));
        }

        /// <summary>
        /// Homestead measures the ship for a base (rules СГ14). <paramref name="vent"/> — full tanks do not make it wait, what does not fit goes overboard;
        /// <paramref name="judge"/> — a shortage of power stops it. Every call starts the average anew. Not saved: a measure broken off by a load
        /// leaves the usual rules.
        /// </summary>
        // ReSharper disable once UnusedMember.Global - called by Homestead through reflection
        public void ScoopMeasure(bool vent, bool judge)
        {
            _vent = vent;
            _judge = judge;
            _average = new ScoopAverage();
        }

        // ---------------------------------------------------------------- the trial

        [KSPEvent(groupName = Group, groupDisplayName = GroupTitle, guiActive = false, guiName = "#LOC_KSPIE_Scoop_Collect", requireFullControl = true)]
        public void CollectGas()
        {
            if (_trial != null) return;
            if (Hindered()) return;
            // СГ21: what is docked now becomes a part of the record — said before the trial
            if (vessel.parts.SelectMany(p => p.Modules.OfType<ModuleDockingNode>()).Any(d => d.vesselInfo != null && !string.IsNullOrEmpty(d.state) && d.state.StartsWith("Docked")))
                PopupDialog.SpawnPopupDialog(new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
                    new MultiOptionDialog("KspieScoop", ScoopTexts.L("DockedWarning"), ScoopTexts.L("Collect"), HighLogic.UISkin,
                        new DialogGUIButton(ScoopTexts.L("DockedYes"), StartTrial), new DialogGUIButton(ScoopTexts.L("Cancel"), () => { })), false, HighLogic.UISkin);
            else
                StartTrial();
        }

        /// <summary>Something hinders the trial — said in a window.</summary>
        private bool Hindered()
        {
            var obstacles = ScoopTrial.Obstacles(this);
            if (obstacles.Count == 0) return false;
            Dialog(ScoopTexts.L("CannotTitle"), string.Join("\n", obstacles.Select(o => "• " + o.Long).ToArray()));
            return true;
        }

        private void StartTrial()
        {
            if (_trial != null || vessel == null) return;
            if (Hindered()) return;   // the window about the docked ship may have stood for long
            if (State != ScoopState.Off) SetState(ScoopState.Off);
            scoopStopReason = "";
            _refinery?.DeactivateRefinery();   // the dish has one process: its power and its catch-up end here
            _trial = new ScoopTrial(this, _power);
            var refused = _trial.Start();
            if (refused != null) EndTrial(refused);
        }

        private void StepTrial()
        {
            var end = _trial.Step(TimeWarp.fixedDeltaTime, out var refused);
            if (!end) return;
            if (refused != null) { EndTrial(refused); return; }
            var trial = _trial;
            EndTrial(null);
            Record(trial);
        }

        /// <summary>Any end of a trial: the throttles as they were, the engines shut down if it succeeded; <paramref name="refused"/> — why it did not.</summary>
        private void EndTrial(string refused)
        {
            var trial = _trial;
            _trial = null;
            trial?.Release(refused == null);
            scoopTrialEngines = "";
            if (refused == null) return;
            scoopStopReason = refused;
            scoopRefused = true;
            Debug.Log("[KSPI]: scoop of " + vessel.vesselName + ": the trial refused: " + refused);
            Dialog(ScoopTexts.L("CannotTitle"), refused);
        }

        /// <summary>СГ6 п. 5: what the trial measured; the mode is on.</summary>
        private void Record(ScoopTrial trial)
        {
            scoopGas = ScoopRules.Write(trial.Gas);
            scoopPropellant = ScoopRules.Write(trial.Propellant);
            scoopEngineMW = trial.EngineMW;
            scoopLiquefyMW = trial.LiquefyMW;
            scoopHeatShare = trial.HeatShare;
            scoopPeriapsisKN = trial.Pass.PeriapsisKN;
            scoopApoapsisKN = trial.Pass.ApoapsisKN;
            scoopPeriapsisKm = vessel.orbit.PeA / 1000;
            scoopApoapsisKm = vessel.orbit.ApA / 1000;
            scoopBody = vessel.mainBody.name;
            scoopParts = Ids(vessel.parts);
            scoopDishes = Ids(trial.Dishes);
            scoopEngines = Ids(trial.Engines);
            scoopGasTPerDay = trial.Gas.Values.Sum() * ScoopConfig.Numbers.DayS;
            scoopWarned = false;
            _average = new ScoopAverage();
            _grace = (int)ScoopConfig.Numbers.GraceFrames;
            _partCount = vessel.parts.Count;
            _partsChanged = false;
            _engineParts = trial.Engines;
            _dishParts = trial.Dishes;
            ReadRecord();
            SetState(ScoopState.Working);
            Debug.Log("[KSPI]: scoop of " + vessel.vesselName + ": the orbit holds: " + trial.Log);
            ScreenMessages.PostScreenMessage(vessel.vesselName + ": " + ScoopTexts.L("Holds"), 10, ScreenMessageStyle.UPPER_CENTER);
            if (trial.NoReserve) ScreenMessages.PostScreenMessage(ScoopTexts.L("NoReserve"), 15, ScreenMessageStyle.UPPER_CENTER);
        }

        /// <summary>A save made in the middle of a trial (F5, leaving the scene): its engines would thrust by themselves with nothing to brake them.</summary>
        private void BreakOffSavedTrial()
        {
            foreach (var entry in scoopTrialEngines.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var f = entry.Split(':');
                if (f.Length == 2 && f[0] == ScoopTrial.PriorityMark && int.TryParse(f[1], out var priority) && _power != null) _power.powerPriority = priority;
                var engine = f.Length == 3 && uint.TryParse(f[0], out var id) ? vessel.parts.FirstOrDefault(p => p.flightID == id) : null;
                if (engine == null) continue;
                foreach (var e in engine.Modules.OfType<ModuleEngines>())
                {
                    bool.TryParse(f[1], out e.independentThrottle);
                    float.TryParse(f[2], NumberStyles.Float, CultureInfo.InvariantCulture, out e.independentThrottlePercentage);
                    e.Shutdown();
                }
                engine.FindModuleImplementing<ElectricEngineControllerFX>()?.ForgetRailsThrottle();
            }
            scoopTrialEngines = "";
            SetState(ScoopState.Off);
            scoopStopReason = ScoopTexts.L("Trial_Broken");
            scoopRefused = true;
            Debug.Log("[KSPI]: scoop of " + vessel.vesselName + ": saved in the middle of a trial — broken off, its engines shut down");
            ScreenMessages.PostScreenMessage(vessel.vesselName + ": " + scoopStopReason, 10, ScreenMessageStyle.UPPER_CENTER);
        }

        [KSPEvent(groupName = Group, groupDisplayName = GroupTitle, guiActive = false, guiName = "#LOC_KSPIE_Scoop_StopEvent")]
        public void StopCollecting()
        {
            if (_trial != null) { EndTrial(ScoopTexts.L("Trial_Broken")); return; }
            SetState(ScoopState.Off);
            scoopStopReason = "";
        }

        [KSPEvent(groupName = Group, groupDisplayName = GroupTitle, guiActive = false, guiName = "#LOC_KSPIE_Scoop_Details")]
        public void Details() => Dialog(ScoopTexts.L("Module"), Description());

        // ---------------------------------------------------------------- the part's menu

        private void ShowRows(bool on)
        {
            foreach (var name in new[] { nameof(stateText), nameof(forceText), nameof(gasText), nameof(obstacleText) }) Fields[name].guiActive = on;
            foreach (var name in new[] { nameof(CollectGas), nameof(StopCollecting), nameof(Details) }) Events[name].guiActive = on;
        }

        private void Show()
        {
            var on = ScoopConfig.Numbers != null && ScoopParameters.Honest && vessel == FlightGlobals.ActiveVessel;
            var other = on && State == ScoopState.Off ? Keeper(vessel, this) : null;
            var above = AtmosphereProcessor.PlaceOf(vessel) == AirPlace.Above;
            ShowRows(on && (State != ScoopState.Off || _trial != null || above || scoopStopReason.Length > 0));
            if (ScoopConfig.Numbers == null && above)
            {
                Fields[nameof(stateText)].guiActive = true;
                stateText = ScoopTexts.L("Stop_Error");
            }
            if (!on) return;
            var off = State == ScoopState.Off && _trial == null;
            Events[nameof(CollectGas)].guiActive &= (off || State == ScoopState.WaitDocked) && other == null && above;
            Events[nameof(CollectGas)].guiName = ScoopTexts.L(State == ScoopState.WaitDocked ? "CollectSo" : "Collect");
            Events[nameof(StopCollecting)].guiActive &= !off;
            stateText = _trial != null ? ScoopTexts.L("State_Trial", ScoopTexts.N(_trial.SecondsLeft))
                : other != null ? ScoopTexts.L("State_OtherDish")
                : State == ScoopState.Off && scoopStopReason.Length > 0 ? ScoopTexts.L(scoopRefused ? "State_Refused" : "State_Stopped")
                : ScoopTexts.L("State_" + State);
            Fields[nameof(obstacleText)].guiActive &= off && other == null && above;
            if (Fields[nameof(obstacleText)].guiActive)
            {
                var obstacles = ScoopTrial.Obstacles(this);
                obstacleText = obstacles.Count == 0 ? ScoopTexts.L("NoObstacles") : string.Join(", ", obstacles.Select(o => o.Short).ToArray());
            }
            if (!off && _trial == null)
            {
                forceText = ScoopTexts.L("ForceRow", ScoopTexts.N(MeanAltitudeKm(vessel)), ScoopTexts.Short(scoopPeriapsisKN));
                gasText = ScoopTexts.L("GasRow", ScoopTexts.Short(scoopGasTPerDay));
            }
            else if (above)
            {
                var dishes = ScoopTrial.DishesOf(vessel);
                var pass = ScoopPass.Over(AtmosphereProcessor.OrbitAirOf(vessel), h => Density(vessel.mainBody, h), dishes.Count > 0 ? AreaOf(dishes) : _process.surfaceArea);
                forceText = ScoopTexts.L("ForceRow", ScoopTexts.N(MeanAltitudeKm(vessel)), ScoopTexts.Short(pass.PeriapsisKN));
                gasText = ScoopTexts.L("GasRow", ScoopTexts.Short(Math.Min(pass.GasT, ScoopTrial.LiquefierT(this, dishes)) * ScoopConfig.Numbers.DayS));
            }
            else
            {
                Fields[nameof(forceText)].guiActive = Fields[nameof(gasText)].guiActive = false;
            }
        }

        /// <summary>The full words of the menu: how it works, why it waits or stopped, what hinders.</summary>
        private string Description()
        {
            var n = ScoopConfig.Numbers;
            if (_trial != null) return ScoopTexts.L("State_Trial", ScoopTexts.N(_trial.SecondsLeft));
            if (State == ScoopState.Off)
            {
                var lines = new List<string>();
                if (scoopStopReason.Length > 0) lines.Add((scoopRefused ? scoopStopReason : ScoopTexts.L("Stopped", scoopStopReason)) + "\n");
                var obstacles = ScoopTrial.Obstacles(this);
                lines.Add(obstacles.Count == 0 ? ScoopTexts.L("NoObstaclesLong") : ScoopTexts.L("Hinders"));
                lines.AddRange(obstacles.Select(o => "• " + o.Long));
                return string.Join("\n", lines.ToArray());
            }
            if (!_recordRead) ReadRecord();
            var text = State == ScoopState.WaitFull ? ScoopTexts.L("WaitFullLong")
                : State == ScoopState.WaitDocked ? ScoopTexts.L("WaitDockedLong", scoopExtra) : ScoopTexts.L("Holds");
            ReadTanks();
            var flows = _tanks.Where(f => Math.Abs(f.NetT) * n.DayS >= 1e-6).OrderByDescending(f => f.NetT).ToList();
            foreach (var kept in new[] { true, false })
            {
                var part = flows.Where(f => f.CapacityT > 0 == kept).ToList();
                if (part.Count == 0) continue;
                text += "\n\n<b>" + ScoopTexts.L(kept ? "PerDay" : "Overboard") + "</b>";
                foreach (var flow in part)
                    text += "\n• " + (!kept ? "" : flow.NetT > 0 ? "+" : "-") + ScoopTexts.Mass(Math.Abs(flow.NetT) * n.DayS, flow.Resource);
            }
            text += "\n\n" + ScoopTexts.L("Electricity", ScoopTexts.Short(scoopEngineMW + scoopLiquefyMW), ScoopTexts.Short(scoopEngineMW), ScoopTexts.Short(scoopLiquefyMW));
            foreach (var engine in PartsOf(scoopEngines))
            {
                var life = RailsWear.LifeOf(engine);
                if (life != null) text += "\n" + ScoopTexts.L("EngineLife", ScoopTexts.Inner(engine.partInfo.title), ScoopTexts.N(Math.Max(0, (life.Value.Rated - life.Value.Worked) / n.DayS)));
            }
            return text;
        }

        internal static void Dialog(string title, string text) =>
            PopupDialog.SpawnPopupDialog(new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
                new MultiOptionDialog("KspieScoop", text, title, HighLogic.UISkin, new DialogGUIButton(ScoopTexts.L("Close"), () => { })), false, HighLogic.UISkin);

        public override string GetInfo() => ScoopTexts.L("Info");
        public override string GetModuleDisplayName() => ScoopTexts.L("Module");

        // ---------------------------------------------------------------- helpers

        internal static double Density(CelestialBody body, double altitude) =>
            AtmosphericFloatCurves.GetAtmosphericGasDensityKgPerCubicMeter(body, altitude);

        internal static double AreaOf(IEnumerable<Part> dishes) => dishes.Sum(d => d.FindModuleImplementing<AtmosphereProcessor>()?.surfaceArea ?? 0);

        internal static double MeanAltitudeKm(Vessel vessel) => (vessel.orbit.semiMajorAxis - vessel.mainBody.Radius) / 1000;

        /// <summary>«107,0», or «103,2 × 110,8» when the ends are apart.</summary>
        private static string Heights(double periapsis, double apoapsis) =>
            apoapsis - periapsis < 0.2 ? ScoopTexts.N((periapsis + apoapsis) / 2, 1) : ScoopTexts.N(periapsis, 1) + " × " + ScoopTexts.N(apoapsis, 1);

        /// <summary>The module of another dish that has the mode on.</summary>
        internal static ScoopOrbitKeeping Keeper(Vessel vessel, ScoopOrbitKeeping but = null) =>
            vessel.FindPartModulesImplementing<ScoopOrbitKeeping>().FirstOrDefault(m => m != but && (m.State != ScoopState.Off || m.Trying));

        private static string Ids(IEnumerable<Part> parts) => string.Join(",", parts.Select(p => p.flightID + ":" + p.partInfo.name).ToArray());

        internal static Dictionary<uint, string> Ids(string text)
        {
            var ids = new Dictionary<uint, string>();
            foreach (var entry in (text ?? "").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var at = entry.IndexOf(':');
                if (at > 0 && uint.TryParse(entry.Substring(0, at), out var id)) ids[id] = entry.Substring(at + 1);
            }
            return ids;
        }

        private List<Part> PartsOf(string text)
        {
            var ids = Ids(text);
            return vessel.parts.Where(p => ids.ContainsKey(p.flightID)).ToList();
        }

        private string PropellantOf() => string.Join(", ", ScoopRules.Read(scoopPropellant).Keys.Select(r => ScoopTexts.Gas(r)).ToArray());

        /// <summary>The main gases of the body, for «a tank for … is needed»: at least a tenth of its air.</summary>
        internal string TankGases(CelestialBody body)
        {
            var main = _process.Composition(body).Where(g => g.Value >= 0.1).OrderByDescending(g => g.Value).Select(g => ScoopTexts.Gas(g.Key, true)).ToArray();
            return main.Length == 0 ? "" : string.Join(" " + ScoopTexts.L("Or") + " ", main);
        }

        internal AtmosphereProcessor Process => _process;
        internal InterstellarRefineryController Refinery => _refinery;
    }
}
