using System;
using System.Linq;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;

namespace EnhancedResearch.Core
{
    public static class FreeBlockCatalog
    {
        public static SkillCatalog Apply(SkillCatalog source, ISet<string> freeBlocks)
        {
            var skills = source.Skills.ToList();
            if (!skills.Any(s => s.Unlocks.Any(freeBlocks.Contains))) return source;
            var retired = new HashSet<string>(StringComparer.Ordinal);
            foreach (var skill in skills)
            {
                if (skill.Unlocks.RemoveAll(freeBlocks.Contains) == 0 || skill.Unlocks.Count > 0) continue;
                skill.LegacyRecord = true;
                skill.Prerequisites.Clear();
                retired.Add(skill.Id);
            }
            foreach (var skill in skills) skill.Prerequisites.RemoveAll(retired.Contains);
            string signature = source.Version + "|free-blocks-v1|" + string.Join("\n", freeBlocks.OrderBy(id => id, StringComparer.Ordinal));
            using (var sha = SHA256.Create())
                return new SkillCatalog(BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(signature))).Replace("-", ""), skills);
        }
    }
}
