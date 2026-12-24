using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace FNPlugin.Powermanagement
{
    class SupplyPriorityManager
    {
        private static readonly Dictionary<Vessel, SupplyPriorityManager> SupplyPriorityManagers = new Dictionary<Vessel, SupplyPriorityManager>();

        public Guid Id { get; }
        public Vessel Vessel { get; private set; }
        public PartModule ProcessingPart { get; private set; }

		private readonly List<ResourceSuppliableModule> _suppliableModules = new List<ResourceSuppliableModule>();

        public static void Reset()
        {
            SupplyPriorityManagers.Clear();
        }

        public static SupplyPriorityManager GetSupplyPriorityManagerForVessel(Vessel vessel)
        {
            if (vessel == null)
                return null;

            if (SupplyPriorityManagers.TryGetValue(vessel, out var manager))
                return manager;

            Debug.Log("[KSPI]: Creating new supply priority manager for " + vessel.GetName());
            manager = new SupplyPriorityManager(vessel);

            SupplyPriorityManagers.Add(vessel, manager);
            return manager;
        }

        public void UpdatePartModule(PartModule partModule)
        {
            Vessel = partModule.vessel;
            ProcessingPart = partModule;
        }

        public SupplyPriorityManager(Vessel vessel)
        {
            Id = Guid.NewGuid();
            Vessel = vessel;
        }

        public void Register(ResourceSuppliableModule suppliable)
        {
            if (!_suppliableModules.Contains(suppliable))
            {
                _suppliableModules.Add(suppliable);
            }
        }

        public void Unregister(ResourceSuppliableModule suppliable)
        {
            if (!_suppliableModules.Contains(suppliable))
            {
                _suppliableModules.Remove(suppliable);
            }
        }

        private int _partCount = -1;

        /// <summary>
        /// Fork: a vessel that docked or undocked is another Vessel with a manager of its own, and only the parts the game calls OnFixedUpdate for (staged, or
        /// activated by force) registered there by themselves: an engine switched on from its menu got no power until the next load. And what flew away was
        /// still served by the vessel it left — by both. Looked at when the number of parts changes.
        /// </summary>
        private void FollowParts()
        {
            if (Vessel == null || Vessel.parts.Count == _partCount) return;
            _partCount = Vessel.parts.Count;
            _suppliableModules.RemoveAll(m => m == null || m.vessel != Vessel);
            foreach (var part in Vessel.parts)
                foreach (var module in part.Modules)
                    if (module is ResourceSuppliableModule suppliable && suppliable.TakesPartInSupply)
                        Register(suppliable);
        }

        public long Counter { get; private set; }

        public void UpdateResourceSuppliables(long  updateCounter, double fixedDeltaTime)
        {
            try
            {
                Counter = updateCounter;
                FollowParts();

                var suppliableModulesPrioritized = _suppliableModules.Where(m => m != null).OrderBy(m => m.GetSupplyPriority()).ToList();

                suppliableModulesPrioritized.ForEach(s => s.OnFixedUpdateResourceSuppliable(fixedDeltaTime));

                suppliableModulesPrioritized.ForEach(s => s.OnPostResourceSuppliable(fixedDeltaTime));
            }
            catch (Exception e)
            {
                Debug.LogError("[KSPI]: Exception in SupplyPriorityManager.UpdateResourceSuppliables " + e.Message);
                throw;
            }
        }
    }
}
