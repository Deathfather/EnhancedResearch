using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox.Definitions;
using Sandbox.Game.World.Generator;
using VRage.Game;
using VRage.ObjectBuilders;

namespace EnhancedResearch.Torch
{
    internal sealed class ConstructionEffort
    {
        private readonly MyMinimalPriceCalculator prices = new MyMinimalPriceCalculator();
        private readonly Dictionary<MyDefinitionId, double> componentValues = new Dictionary<MyDefinitionId, double>();
        public readonly List<string> FallbackComponents = new List<string>();
        public readonly List<string> DefinitionWarnings = new List<string>();
        private readonly HashSet<string> warned = new HashSet<string>();

        public ConstructionEffort(IEnumerable<MyCubeBlockDefinition> definitions, ServerSettings settings)
        {
            var components = definitions.Where(d => d.Components != null).SelectMany(d => d.Components)
                .Where(c => c.Definition != null).Select(c => c.Definition).GroupBy(c => c.Id).Select(g => g.First()).ToList();
            var enhanced = new EnhancedContent(settings);
            var allComponents = MyDefinitionManager.Static.GetDefinitionsOfType<MyComponentDefinition>().ToDictionary(c => c.Id);
            prices.CalculateMinimalPrices(allComponents.Keys.Select(id => (SerializableDefinitionId)id).ToArray());
            foreach (var component in components)
            {
                int price;
                if (prices.TryGetItemMinimalPrice(component.Id, out price) && price > 0)
                    componentValues.Add(component.Id, price);
                else
                {
                    string subtype = component.Id.SubtypeName;
                    int tier = !enhanced.Contains(component.Context) ? 0 : subtype.StartsWith("DeUr", StringComparison.Ordinal) ? 1 :
                        subtype.StartsWith("DeCl", StringComparison.Ordinal) ? 2 :
                        subtype.StartsWith("DeDe", StringComparison.Ordinal) ? 3 : 0;
                    string baseSubtype = tier == 0 ? subtype : subtype.Substring(4);
                    if (baseSubtype == "Plate") baseSubtype = "SteelPlate";
                    var baseId = new MyDefinitionId(component.Id.TypeId, baseSubtype);
                    if (tier != 0 && allComponents.ContainsKey(baseId) && prices.TryGetItemMinimalPrice(baseId, out price) && price > 0)
                    {
                        // Published tier components lack valid economy prices. Use their exact vanilla
                        // component, with the existing 1.5-per-tier scale, rather than price them below steel.
                        double estimate = price * Math.Pow(settings.ComponentFallbackTierMultiplier, tier);
                        componentValues.Add(component.Id, estimate);
                        FallbackComponents.Add(component.Id + " -> " + baseId + " x " + Math.Pow(settings.ComponentFallbackTierMultiplier, tier));
                    }
                    else
                    {
                        double mass = component.Mass;
                        if (double.IsNaN(mass) || double.IsInfinity(mass) || mass < 0) mass = 0;
                        componentValues.Add(component.Id, Math.Max(1, mass * settings.UnpricedComponentCreditsPerKg));
                        FallbackComponents.Add(component.Id + " -> mass fallback (no priced component counterpart)");
                    }
                }
            }
        }

        public double BuildSeconds(MyCubeBlockDefinition definition)
        {
            double seconds = definition.MaxIntegrity / (double)definition.IntegrityPointsPerSec;
            if (double.IsNaN(seconds) || double.IsInfinity(seconds) || seconds < 0)
            {
                Warn(definition, "Invalid welding duration; using material value and configured base time.");
                return 0;
            }
            return Math.Round(seconds, 3);
        }

        public double ComponentValue(MyCubeBlockDefinition definition)
        {
            if (definition.Components == null || definition.Components.Length == 0)
            {
                Warn(definition, "No component recipe; using welding duration and configured base price/time.");
                return 0;
            }
            return definition.Components.Sum(c => {
                double value;
                if (c.Definition != null && c.Count > 0 && componentValues.TryGetValue(c.Definition.Id, out value)) return c.Count * value;
                Warn(definition, "Invalid component entry ignored; configured minimum price/time still apply.");
                return 0;
            });
        }

        private void Warn(MyCubeBlockDefinition definition, string message)
        {
            string warning = definition.Id + ": " + message;
            if (warned.Add(warning)) DefinitionWarnings.Add(warning);
        }
    }
}
