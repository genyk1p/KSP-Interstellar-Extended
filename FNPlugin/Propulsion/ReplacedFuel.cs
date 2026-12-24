using System.Globalization;
using UnityEngine;

namespace FNPlugin.Propulsion
{
    /// <summary>
    /// The resource taken out of the game and the one instead of it, for the engines that remember their fuel by a name (todo/hydrazine-tz.md of the main project, Г2):
    /// the same node of the config the tanks of Interstellar Fuel Switch read (GameData/WarpPlugin/Resources/ResourceReplacement.cfg). Without the node both are empty.
    /// </summary>
    public static class ReplacedFuel
    {
        private static bool _read;
        private static string _from = "", _to = "";

        public static string From { get { Read(); return _from; } }
        public static string To { get { Read(); return _to; } }

        /// <summary>«Hydrazine-LOx» — «MonoPropellant-LOx»; a name without the replaced resource, and null, stay.</summary>
        public static string Renamed(string name) => string.IsNullOrEmpty(name) || From.Length == 0 ? name : name.Replace(From, To);

        /// <summary>
        /// An engine that starts before the tanks of its vessel looks for its fuel aboard and would take another one: the tanks of an older save turn over now
        /// (InterstellarFuelSwitch.TurnOverOldResource, IFSOldResourceTank — found by the name, the assembly is not referenced).
        /// </summary>
        public static void TurnOverTanks(Part part)
        {
            if (From.Length == 0 || !HighLogic.LoadedSceneIsFlight || part.vessel == null) return;
            foreach (var p in part.vessel.parts)
                if (p.Resources.Contains(From)) p.SendMessage("TurnOverOldResource", SendMessageOptions.DontRequireReceiver);
        }

        private static bool Share(ConfigNode node, string key) =>
            double.TryParse(node.GetValue(key), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && v > 0 && !double.IsInfinity(v);

        private static void Read()
        {
            if (_read || GameDatabase.Instance == null) return;
            var nodes = GameDatabase.Instance.GetConfigNodes("IFS_RESOURCE_REPLACEMENT");
            if (nodes == null || nodes.Length == 0 && !GameDatabase.Instance.IsReady()) return;
            _read = true;
            if (nodes.Length == 0) return;
            var from = nodes[0].GetValue("from")?.Trim();
            var to = nodes[0].GetValue("to")?.Trim();
            // as the tanks read it (they say so in the log): the engines must not take a fuel the tanks have not turned over
            if (string.IsNullOrEmpty(from) || string.IsNullOrEmpty(to) || from == to || !Share(nodes[0], "capacityShare") || !Share(nodes[0], "amountShare")
                || PartResourceLibrary.Instance.GetDefinition(to) == null) return;
            _from = from;
            _to = to;
        }
    }
}
