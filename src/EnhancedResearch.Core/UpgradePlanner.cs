using System;
using System.Collections.Generic;
using System.Linq;

namespace EnhancedResearch.Core
{
    public sealed class ComponentCost
    {
        public string Id { get; set; }
        public long Amount { get; set; }
        public decimal Volume { get; set; }
    }
    public sealed class RefundCargo
    {
        public long Id { get; set; }
        public decimal FreeVolume { get; set; }
        public HashSet<string> Accepted { get; set; } = new HashSet<string>(StringComparer.Ordinal);
    }
    public sealed class RefundAllocation
    {
        public long CargoId { get; set; }
        public string ComponentId { get; set; }
        public long Amount { get; set; }
    }
    public sealed class UpgradeCargo
    {
        public long Id { get; set; }
        public decimal FreeVolume { get; set; }
        public Dictionary<string, long> Available { get; set; } = new Dictionary<string, long>(StringComparer.Ordinal);
        public HashSet<string> AcceptedRefunds { get; set; } = new HashSet<string>(StringComparer.Ordinal);
    }
    public sealed class UpgradeMaterials
    {
        public List<RefundAllocation> Withdrawals { get; set; }
        public List<RefundAllocation> Refunds { get; set; }
    }
    public static class UpgradePlanner
    {
        // Allocate the full purchase before its refund. Old components cannot fund their own replacement.
        public static UpgradeMaterials Plan(IEnumerable<ComponentCost> costs, IEnumerable<ComponentCost> refunds,
            IEnumerable<UpgradeCargo> containers)
        {
            var cargo = containers.OrderBy(c => c.Id).ToList();
            if (cargo.Any(c => c.Id == 0 || c.FreeVolume < 0 || c.Available == null || c.AcceptedRefunds == null ||
                c.Available.Any(p => string.IsNullOrWhiteSpace(p.Key) || p.Value < 0)) ||
                cargo.Select(c => c.Id).Distinct().Count() != cargo.Count)
                throw new ArgumentException("Invalid upgrade cargo.");
            var free = cargo.ToDictionary(c => c.Id, c => c.FreeVolume);
            var withdrawals = new List<RefundAllocation>();
            foreach (var cost in Aggregate(costs))
            {
                long remaining = cost.Amount;
                foreach (var source in cargo)
                {
                    long available;
                    source.Available.TryGetValue(cost.Id, out available);
                    long take = Math.Min(remaining, available);
                    if (take == 0) continue;
                    withdrawals.Add(new RefundAllocation { CargoId = source.Id, ComponentId = cost.Id, Amount = take });
                    free[source.Id] = checked(free[source.Id] + take * cost.Volume);
                    remaining -= take;
                    if (remaining == 0) break;
                }
                if (remaining != 0) throw new InvalidOperationException("Connected cargo is missing " + remaining + " of " + cost.Id + ".");
            }
            return new UpgradeMaterials { Withdrawals = withdrawals, Refunds = Allocate(refunds,
                cargo.Select(c => new RefundCargo { Id = c.Id, FreeVolume = free[c.Id], Accepted = c.AcceptedRefunds })) };
        }

        public static List<ComponentCost> Aggregate(IEnumerable<ComponentCost> costs)
        {
            var result = new Dictionary<string, ComponentCost>(StringComparer.Ordinal);
            foreach (var cost in costs)
            {
                if (cost == null || string.IsNullOrWhiteSpace(cost.Id) || cost.Amount <= 0 || cost.Volume <= 0)
                    throw new ArgumentException("Invalid component requirement.");
                ComponentCost existing;
                if (result.TryGetValue(cost.Id, out existing))
                {
                    if (existing.Volume != cost.Volume) throw new ArgumentException("Inconsistent component volume.");
                    existing.Amount = checked(existing.Amount + cost.Amount);
                }
                else result.Add(cost.Id, new ComponentCost { Id = cost.Id, Amount = cost.Amount, Volume = cost.Volume });
            }
            return result.Values.OrderBy(c => c.Id, StringComparer.Ordinal).ToList();
        }

        public static List<RefundAllocation> Allocate(IEnumerable<ComponentCost> refunds, IEnumerable<RefundCargo> containers)
        {
            var cargo = containers.OrderBy(c => c.Id).ToList();
            if (cargo.Any(c => c.FreeVolume < 0 || c.Accepted == null) || cargo.Select(c => c.Id).Distinct().Count() != cargo.Count)
                throw new ArgumentException("Invalid refund containers.");
            var free = cargo.ToDictionary(c => c.Id, c => c.FreeVolume);
            var allocations = new List<RefundAllocation>();
            foreach (var component in Aggregate(refunds))
            {
                long remaining = component.Amount;
                foreach (var target in cargo.Where(c => c.Accepted.Contains(component.Id)))
                {
                    long count = (long)Math.Min(remaining, Math.Floor(free[target.Id] / component.Volume));
                    if (count == 0) continue;
                    allocations.Add(new RefundAllocation { CargoId = target.Id, ComponentId = component.Id, Amount = count });
                    free[target.Id] -= count * component.Volume;
                    remaining -= count;
                    if (remaining == 0) break;
                }
                if (remaining != 0) throw new InvalidOperationException("Connected cargo cannot hold the full component refund.");
            }
            return allocations;
        }
    }
}
