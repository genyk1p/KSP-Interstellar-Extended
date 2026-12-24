using System;
using System.Linq;
using InterstellarFuelSwitch.Background;
using UnityEngine;

namespace InterstellarFuelSwitch
{
    /// <summary>
    /// The rule of the config, node IFS_RESOURCE_REPLACEMENT { from, to, capacityShare, amountShare } (GameData/WarpPlugin/Resources/ResourceReplacement.cfg): the variants of the
    /// tanks and what lies in them (InterstellarFuelSwitch), the names of the model switch (InterstellarMeshSwitch), the converters' notes. Without the node nothing changes.
    /// </summary>
    public static class ReplacedResource
    {
        public const string NodeName = "IFS_RESOURCE_REPLACEMENT";

        private static bool _read;
        private static ResourceReplacement _rule;

        /// <summary>Null — no replacement. Read once the game's configs are there.</summary>
        public static ResourceReplacement Rule
        {
            get
            {
                if (_read || GameDatabase.Instance == null) return _rule;
                var nodes = GameDatabase.Instance.GetConfigNodes(NodeName);
                if (nodes == null || nodes.Length == 0 && !GameDatabase.Instance.IsReady()) return null;
                _read = true;
                if (nodes.Length == 0) return null;
                var rule = new ResourceReplacement { From = nodes[0].GetValue("from")?.Trim(), To = nodes[0].GetValue("to")?.Trim() };
                nodes[0].TryGetValue("capacityShare", ref rule.CapacityShare);
                nodes[0].TryGetValue("amountShare", ref rule.AmountShare);
                if (!rule.IsValid || PartResourceLibrary.Instance.GetDefinition(rule.To) == null)
                {
                    Debug.LogError("[IFS]: " + NodeName + " does not read (from, to — a resource of the game, capacityShare, amountShare): nothing is replaced: " + nodes[0]);
                    return null;
                }
                if (nodes.Length > 1) Debug.LogWarning("[IFS]: " + NodeName + ": " + nodes.Length + " nodes, the first one is taken");
                return _rule = rule;
            }
        }

        /// <summary>
        /// The old resource of a part becomes the new one: the same mass, what does not fit is lost; an amount of the new one that is there is added. False — the part has none of it.
        /// </summary>
        public static bool TurnOver(Part part)
        {
            var rule = Rule;
            var old = rule == null ? null : part.Resources.Get(rule.From);
            if (old == null) return false;

            double max = rule.Capacity(old.maxAmount), amount = rule.Amount(old.amount, old.maxAmount);
            var there = part.Resources.Get(rule.To);
            // the new one of the part's own config (the SM-500) stands full beside the old one of the save, which knows nothing of it: it is not there
            var ofConfig = there != null && part.partInfo?.partPrefab?.Resources.Get(rule.To) != null
                           && part.protoPartSnapshot?.resources.Any(r => r.resourceName == rule.To) != true;
            if (there != null && !ofConfig)
            {
                max = Math.Max(max, there.maxAmount);
                amount = Math.Min(max, amount + there.amount);
            }
            Debug.Log("[IFS]: " + part.partInfo?.name + ": " + rule.From + " " + old.amount.ToString("0.###") + " / " + old.maxAmount.ToString("0.###") + " -> " + rule.To + " "
                      + amount.ToString("0.###") + " / " + max.ToString("0.###"));
            var node = new ConfigNode("RESOURCE");
            node.AddValue("name", rule.To);
            node.AddValue("amount", amount);
            node.AddValue("maxAmount", max);
            node.AddValue("flowState", old.flowState);
            part.RemoveResource(old);
            if (there != null) part.RemoveResource(there);
            part.AddResource(node);
            GameEvents.onPartResourceListChange.Fire(part);
            return true;
        }
    }

    /// <summary>
    /// The same for a tank whose fuel B9PartSwitch chooses, with no InterstellarFuelSwitch on it (Patches/B9PartSwitch/CryoTanksFuelTankSwitcher.cfg). B9 sets up the resources in its Start, which
    /// comes after the OnStart of all modules of the part: where its setup holds the new resource (Size1p5_Tank_05), it finds that there and leaves its amount. Where the saved setup is gone
    /// (MEMLander) or closed by a technology, B9 takes another one and fills it to the top: that fuel was never aboard, so it goes out again.
    /// </summary>
    public class IFSOldResourceTank : PartModule
    {
        private string[] _aboard;

        public override void OnStart(StartState state) => TurnOverOldResource();

        public void TurnOverOldResource()
        {
            if (ReplacedResource.TurnOver(part)) _aboard = part.Resources.Select(r => r.resourceName).ToArray();
        }

        public override void OnStartFinished(StartState state)
        {
            if (_aboard == null || !HighLogic.LoadedSceneIsFlight) return;
            // not the counters of Kerbalism's processes («_MonopropFuelCell»), which weigh nothing: a process with none of its own stands still
            foreach (var resource in part.Resources.Where(r => !_aboard.Contains(r.resourceName) && r.amount > 0 && r.info.density > 0 && !r.resourceName.StartsWith("_")))
            {
                Debug.Log("[IFS]: " + part.partInfo?.name + ": B9PartSwitch filled " + resource.resourceName + " " + resource.amount.ToString("0.###") + ", which was not aboard: emptied");
                resource.amount = 0;
            }
            _aboard = null;
        }
    }
}
