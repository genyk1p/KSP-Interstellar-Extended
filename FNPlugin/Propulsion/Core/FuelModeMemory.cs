using System.Collections.Generic;

namespace FNPlugin.Propulsion.Core
{
    /// <summary>
    /// Which fuel of the list an engine saved burns (todo/hydrazine-tz.md of the main project, Г2 п. 2). The thermal nozzle remembered a number in the list of the configs, so
    /// a fuel taken out of the list shifted all after it; now the name is kept beside. References no KSP assembly (tested in Background.Tests).
    /// </summary>
    public static class FuelModeMemory
    {
        /// <param name="names">The fuels of the engine now, in the order of the list.</param>
        /// <param name="name">The saved name; empty — a save older than the name.</param>
        /// <param name="number">The saved number.</param>
        /// <param name="from">A fuel taken out of the game, for which there is <paramref name="to"/>: it stood in the list right before it. Empty — none.</param>
        public static int Find(IList<string> names, string name, int number, string from, string to)
        {
            var gone = !string.IsNullOrEmpty(from) && !string.IsNullOrEmpty(to) && !names.Contains(from);
            if (!string.IsNullOrEmpty(name))
            {
                var found = names.IndexOf(name);
                if (found < 0 && gone) found = names.IndexOf(name.Replace(from, to));
                if (found >= 0) return found;
            }
            else if (gone)
            {
                var place = names.IndexOf(to);
                if (place >= 0 && number > place) number--;
            }
            return number >= 0 && number < names.Count ? number : 0;
        }
    }
}
