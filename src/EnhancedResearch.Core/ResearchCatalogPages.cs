using System;
using System.Collections.Generic;
using System.Linq;

namespace EnhancedResearch.Core
{
    public static class ResearchCatalogPages
    {
        public static List<List<ResearchItem>> Build(IEnumerable<ResearchItem> items)
        {
            var pages = new List<List<ResearchItem>>();
            var page = new List<ResearchItem>();
            foreach (var item in items)
            {
                int count = Math.Max(1, (item.Blocks.Count + 23) / 24);
                for (int part = 0; part < count; part++)
                {
                    var fragment = new ResearchItem { Id = item.Id, Name = item.Name, Category = item.Category,
                        Tier = item.Tier, Quantum = item.Quantum, Credits = item.Credits, Seconds = item.Seconds,
                        Prerequisites = item.Prerequisites,
                        Blocks = item.Blocks.Skip(part * 24).Take(24).Select(b => new ResearchBlock { Id = b.Id }).ToList() };
                    page.Add(fragment);
                    bool fits;
                    try { fits = ResearchProtocol.Encode(new ResearchReply { Items = page }).Length <= 48000; }
                    catch (System.IO.InvalidDataException) { fits = false; }
                    if (fits && page.Count <= ResearchProtocol.PageSize) continue;
                    page.RemoveAt(page.Count - 1);
                    if (page.Count == 0) throw new ArgumentException("A research catalog fragment exceeds the network limit.");
                    pages.Add(page); page = new List<ResearchItem> { fragment };
                    if (ResearchProtocol.Encode(new ResearchReply { Items = page }).Length > 48000)
                        throw new ArgumentException("A research catalog fragment exceeds the network limit.");
                }
            }
            if (page.Count > 0) pages.Add(page);
            return pages;
        }
    }
}
