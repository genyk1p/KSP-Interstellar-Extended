using System.Collections.Generic;
using System.Linq;

namespace FNPlugin.Resources
{
    public class AtmosphericResource
    {
        public AtmosphericResource(PartResourceDefinition definition, double abundance)
        {
            ResourceName = definition.name;
            ResourceAbundance = abundance;
            DisplayName = string.IsNullOrEmpty(definition.displayName) ? definition.name : definition.displayName;
            Synonyms = new[] { ResourceName, DisplayName }.Distinct().ToList();
        }

        public AtmosphericResource(string resourcename, double abundance, string displayname)
        {
            ResourceName = resourcename;
            ResourceAbundance = abundance;
            DisplayName = displayname;
            // the name in English the definition file gives it (guiName): a resource of that name is the same one. It was found by the shown name of the resource before — in an
            // English game only: see OceanicResource
            Synonyms = new[] { resourcename, displayname }.Distinct().ToList();
        }

        public AtmosphericResource(string resourcename, double abundance, string displayname, string[] synonyms)
        {
            ResourceName = resourcename;
            ResourceAbundance = abundance;
            DisplayName = displayname;
            Synonyms = synonyms.ToList();
        }

        public string DisplayName { get; }
        public string ResourceName {get; }
        public double ResourceAbundance { get; }
        public List<string> Synonyms { get; }
    }
}
