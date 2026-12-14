using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Serialization;

namespace EnhancedResearch.Core
{
    public static class ResearchProtocol
    {
        public const ushort Channel = 48761;
        public const int Version = 3;
        public const int PageSize = 24;
        public const int MaximumPacketBytes = 60000;

        public static byte[] Encode<T>(T value)
        {
            using (var stream = new MemoryStream())
            {
                new XmlSerializer(typeof(T)).Serialize(stream, value);
                if (stream.Length > MaximumPacketBytes) throw new InvalidDataException("Research packet is too large.");
                return stream.ToArray();
            }
        }

        public static T Decode<T>(byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0 || bytes.Length > MaximumPacketBytes)
                throw new InvalidDataException("Invalid research packet length.");
            using (var stream = new MemoryStream(bytes, false))
            using (var reader = XmlReader.Create(stream, new XmlReaderSettings {
                DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaximumPacketBytes }))
                return (T)new XmlSerializer(typeof(T)).Deserialize(reader);
        }
    }

    public sealed class ResearchRequest
    {
        public int Version { get; set; } = ResearchProtocol.Version;
        public string RequestId { get; set; }
        public string Action { get; set; }
        public string CatalogVersion { get; set; }
        public string StateVersion { get; set; }
        public int Page { get; set; }
        public string SkillId { get; set; }
        public long GridId { get; set; }
        public int X { get; set; }
        public int Y { get; set; }
        public int Z { get; set; }
        public string Confirmation { get; set; }
        public List<string> QueueOrder { get; set; }
        public long WelderId { get; set; }
        public int UpgradeMode { get; set; }
    }

    public sealed class ResearchReply
    {
        public int Version { get; set; } = ResearchProtocol.Version;
        public string RequestId { get; set; }
        public string Action { get; set; }
        public string CatalogVersion { get; set; }
        public string StateVersion { get; set; }
        public bool Unchanged { get; set; }
        public string Error { get; set; }
        public string Message { get; set; }
        public long ServerUtcTicks { get; set; }
        public long Credits { get; set; }
        public bool CreativeResearchBypass { get; set; }
        public ActiveResearchInfo ActiveResearch { get; set; }
        public ResearchBuyoutOffer BuyoutOffer { get; set; }
        public int Page { get; set; }
        public int PageCount { get; set; }
        public List<ResearchItem> Items { get; set; } = new List<ResearchItem>();
        public List<string> Completed { get; set; } = new List<string>();
        public List<CertificationAward> Certifications { get; set; } = new List<CertificationAward>();
        public List<ResearchJob> Queue { get; set; } = new List<ResearchJob>();
        public List<ResearchJob> Suspended { get; set; } = new List<ResearchJob>();
        public string Confirmation { get; set; }
        public List<string> UpgradeTargets { get; set; } = new List<string>();
        public long WelderId { get; set; }
        public int UpgradeMode { get; set; }
    }

    public sealed class ActiveResearchInfo
    {
        public string SkillId { get; set; }
        public double Rate { get; set; }
        public long BuyoutCredits { get; set; }
    }

    public sealed class ResearchBuyoutOffer
    {
        public string SkillId { get; set; }
        public long Credits { get; set; }
        public long ExpiresUtcTicks { get; set; }
        public string Token { get; set; }
    }

    public sealed class ResearchItem
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Category { get; set; }
        public int Tier { get; set; }
        public bool Quantum { get; set; }
        public long Credits { get; set; }
        public double Seconds { get; set; }
        public List<string> Prerequisites { get; set; } = new List<string>();
        public List<ResearchBlock> Blocks { get; set; } = new List<ResearchBlock>();
    }

    public sealed class ResearchBlock
    {
        public string Id { get; set; }
        public string Name { get; set; }
    }

    public static class TierNaming
    {
        public static string BaseCounterpart(string definitionId, ISet<string> installed)
        {
            string current = definitionId;
            for (int i = 0; i < 5; i++)
            {
                string previous = Predecessor(current, installed, installed);
                if (previous == null) return current;
                current = previous;
            }
            throw new InvalidOperationException("Tier chain did not resolve to T0: " + definitionId);
        }
        private static readonly Dictionary<string, string> VanillaAliases = new Dictionary<string, string>(StringComparer.Ordinal) {
            { "MyObjectBuilder_AirVent/AirVent", "MyObjectBuilder_AirVent/" },
            { "MyObjectBuilder_AirtightHangarDoor/AirtightHangarDoor", "MyObjectBuilder_AirtightHangarDoor/" },
            { "MyObjectBuilder_Passage/Passage", "MyObjectBuilder_Passage/" },
            { "MyObjectBuilder_Door/Door", "MyObjectBuilder_Door/" },
            { "MyObjectBuilder_GravityGenerator/GravityGenerator", "MyObjectBuilder_GravityGenerator/" },
            { "MyObjectBuilder_GravityGeneratorSphere/GravityGeneratorSphere", "MyObjectBuilder_GravityGeneratorSphere/" },
            { "MyObjectBuilder_Ladder2/Ladder2", "MyObjectBuilder_Ladder2/" },
            { "MyObjectBuilder_LargeGatlingTurret/LargeGatlingTurret", "MyObjectBuilder_LargeGatlingTurret/" },
            { "MyObjectBuilder_LargeMissileTurret/LargeMissileTurret", "MyObjectBuilder_LargeMissileTurret/" },
            { "MyObjectBuilder_SmallGatlingGun/SmallGatlingGun", "MyObjectBuilder_SmallGatlingGun/" },
            { "MyObjectBuilder_SmallMissileLauncher/SmallMissileLauncher", "MyObjectBuilder_SmallMissileLauncher/" },
            { "MyObjectBuilder_OxygenGenerator/OxygenGeneratorLarge", "MyObjectBuilder_OxygenGenerator/" },
            { "MyObjectBuilder_OxygenTank/OxygenTank", "MyObjectBuilder_OxygenTank/" },
            { "MyObjectBuilder_PistonBase/LargePistonBase", "MyObjectBuilder_ExtendedPistonBase/LargePistonBase" },
            { "MyObjectBuilder_PistonBase/SmallPistonBase", "MyObjectBuilder_ExtendedPistonBase/SmallPistonBase" }
        };

        public static string Predecessor(string definitionId, ISet<string> buildable, ISet<string> installed, ISet<string> exempt = null)
        {
            int separator = definitionId.IndexOf('/');
            if (separator <= 0) throw new ArgumentException("Full TypeId/SubtypeId required.");
            string family; int tier; bool quantum;
            Parse(definitionId.Substring(separator + 1), out family, out tier, out quantum);
            if (!quantum && tier == 0) return null;
            string prefix = definitionId.Substring(0, separator + 1);
            int previousTier = quantum ? tier : tier - 1;
            string previous = prefix + family + (previousTier == 0 ? "" : "T" + previousTier);
            if (exempt != null && exempt.Contains(previous)) return null;
            if (buildable.Contains(previous)) return previous;
            string alias;
            if (previousTier == 0 && VanillaAliases.TryGetValue(previous, out alias) && buildable.Contains(alias)) return alias;
            if (previousTier == 0 && VanillaAliases.TryGetValue(previous, out alias) && exempt != null && exempt.Contains(alias)) return null;
            // A removed/creative-only vanilla base cannot be a survival prerequisite. Its public mod
            // descendants begin a standalone paid branch; never substitute an unrelated block.
            if (previousTier == 0 && installed.Contains(previous)) return null;
            throw new InvalidOperationException("Missing exact tier predecessor: " + definitionId + " -> " + previous);
        }

        public static void Parse(string subtype, out string family, out int tier, out bool quantum)
        {
            // Some vanilla definitions use their TypeId alone (an empty SubtypeId).
            subtype = subtype ?? "";
            // Published refinery variants use x8vS, x8vH and x8vHS after the tier token.
            string suffix = new[] { "x8vHS", "x8vH", "x8vS", "x8v" }
                .FirstOrDefault(s => subtype.EndsWith(s, StringComparison.OrdinalIgnoreCase));
            quantum = suffix != null;
            family = quantum ? subtype.Substring(0, subtype.Length - suffix.Length) : subtype;
            tier = 0;
            if (family.Length > 2 && family[family.Length - 2] == 'T' &&
                family[family.Length - 1] >= '0' && family[family.Length - 1] <= '3')
            {
                tier = family[family.Length - 1] - '0';
                family = family.Substring(0, family.Length - 2);
            }
        }
    }
}
