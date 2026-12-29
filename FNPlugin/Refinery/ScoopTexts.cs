using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using KSP.Localization;
using KSP.UI.Screens;
using UnityEngine;

namespace FNPlugin.Refinery
{
    /// <summary>The words of the gas scoop for the player (Localization/Scoop): numbers as the player's language writes them, gases by name.</summary>
    internal static class ScoopTexts
    {
        public const string Prefix = "#LOC_KSPIE_Scoop_";

        public static string L(string key, params object[] args) =>
            args == null || args.Length == 0 ? Localizer.Format(Prefix + key) : Localizer.Format(Prefix + key, args);

        public static bool Russian => Localizer.CurrentLanguage != null && Localizer.CurrentLanguage.StartsWith("ru");

        public static string N(double value, int decimals = 0)
        {
            var text = value.ToString("N" + decimals, CultureInfo.InvariantCulture).Replace(",", "\u00A0");
            return Russian ? text.Replace('.', ',') : text;
        }

        /// <summary>Three figures at most: 57, 4.7, 0.62, 0.0031.</summary>
        public static string Short(double value)
        {
            var size = Math.Abs(value);
            return N(value, size >= 10 || size == 0 ? 0 : size >= 1 ? 1 : size >= 0.1 ? 2 : size >= 0.01 ? 3 : 4);
        }

        /// <summary>A gas by its everyday name; <paramref name="of"/> — «a tank for …», «17 t of …» (Russian needs another case).</summary>
        public static string Gas(string resource, bool of = false)
        {
            if (of && Localizer.TryGetStringByTag(Prefix + "GasOf_" + resource, out var genitive)) return genitive;
            if (Localizer.TryGetStringByTag(Prefix + "Gas_" + resource, out var name)) return name;
            return PartResourceLibrary.Instance.GetDefinition(resource)?.displayName?.LocalizeRemoveGender() ?? resource;
        }

        /// <summary>«17 t of nitrogen», kilograms and grams for the traces.</summary>
        public static string Mass(double tonnes, string resource) =>
            tonnes >= 0.1 ? L("Tonnes", Short(tonnes), Gas(resource, true))
            : tonnes >= 1e-4 ? L("Kilograms", Short(tonnes * 1e3), Gas(resource, true))
            : L("Grams", Short(tonnes * 1e6), Gas(resource, true));

        /// <summary>The title of a part by its cfg name, for one that is not on board any more.</summary>
        public static string PartTitle(string name) => Inner(PartLoader.getPartInfoByName(name)?.title ?? name);

        /// <summary>A title that goes inside «»: its own quotes are the inner ones.</summary>
        public static string Inner(string title) => title.Replace('«', '„').Replace('»', '“');

        public static string Quoted(IEnumerable<string> names) => string.Join(", ", names.Distinct().Select(n => "«" + Inner(n) + "»").ToArray());

        /// <summary>A letter into the game's messages. False — the game takes none now (the main menu): to be sent again.</summary>
        public static bool Letter(string vesselName, string text)
        {
            try
            {
                if (MessageSystem.Instance == null) return false;
                MessageSystem.Instance.AddMessage(new MessageSystem.Message(L("LetterTitle"), "<b>" + vesselName + "</b>\n" + text,
                    MessageSystemButton.MessageButtonColor.ORANGE, MessageSystemButton.ButtonIcons.MESSAGE));
                return true;
            }
            catch (Exception e)
            {
                Debug.LogError("[KSPI]: scoop: the letter about " + vesselName + " not put in the game's messages: " + e);
                return true;   // not again and again
            }
        }
    }
}
