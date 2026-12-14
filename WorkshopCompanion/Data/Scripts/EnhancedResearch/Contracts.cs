using System;
using System.Collections.Generic;
using System.Text;
using Sandbox.ModAPI;

namespace EnhancedResearch.Core
{
    public static class ResearchProtocol
    {
        public const ushort Channel = 48761;
        public const int Version = 3;
        public const int MaximumPacketBytes = 60000;
        public static byte[] Encode<T>(T value)
        {
            // The game's string serializer declares UTF-16. Keep the wire encoding consistent.
            var body = Encoding.Unicode.GetBytes(MyAPIGateway.Utilities.SerializeToXML(value));
            var data = new byte[body.Length + 2];
            data[0] = 255; data[1] = 254;
            Buffer.BlockCopy(body, 0, data, 2, body.Length);
            if (data.Length > MaximumPacketBytes) throw new Exception("Research message too large.");
            return data;
        }
        public static T Decode<T>(byte[] data)
        {
            if (data == null || data.Length == 0 || data.Length > MaximumPacketBytes) throw new Exception("Invalid research message.");
            string xml = data.Length >= 2 && data[0] == 255 && data[1] == 254 ?
                Encoding.Unicode.GetString(data, 2, data.Length - 2) : Encoding.UTF8.GetString(data).TrimStart('\uFEFF');
            return MyAPIGateway.Utilities.SerializeFromXML<T>(xml);
        }
    }
    public static class CompanionProtocol
    {
        public const ushort Channel = 48762;
        public const int MaximumBytes = 2048;
        public const string WorkshopUiId = "EnhancedResearch.WorkshopUI.v1";
        public const long LocalUiChannel = 48762001;
    }
    public sealed class CompanionMessage
    {
        public int Version { get; set; } = 1;
        public int ResearchVersion { get; set; } = ResearchProtocol.Version;
        public string PluginId { get; set; } = CompanionProtocol.WorkshopUiId;
        public string Challenge { get; set; }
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
        public int Version { get; set; }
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
    public sealed class ResearchJob
    {
        public string SkillId { get; set; }
        public DateTime StartedUtc { get; set; }
        public double DurationSeconds { get; set; }
        public double ProgressSeconds { get; set; }
    }
    public sealed class CertificationAward
    {
        public string SkillId { get; set; }
        public DateTime CompletedUtc { get; set; }
    }
}
