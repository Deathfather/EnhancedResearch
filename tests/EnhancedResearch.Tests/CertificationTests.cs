using System;
using System.Collections.Generic;
using System.Linq;
using EnhancedResearch.Core;

internal static class CertificationTests
{
    internal static void Run(Action<bool, string> check)
    {
        var skills = new List<Skill>();
        for (int tier = 0; tier <= 3; tier++)
            foreach (string family in new[] { "A", "B" })
                skills.Add(new Skill { Id = family + tier, Name = family + tier, Tier = tier, CreditCost = 100,
                    Unlocks = new List<string> { "Block/" + family + tier },
                    Prerequisites = tier == 0 ? new List<string>() : new List<string> { family + (tier - 1) } });
        skills.Add(new Skill { Id = "QuantumA3", Name = "Optional Quantum", Tier = 3, Quantum = true,
            NormalCounterpartId = "A3", CreditCost = 800, DurationSecondsOverride = 80,
            Unlocks = new List<string> { "Block/QuantumA3" }, Prerequisites = new List<string> { "A3" } });
        var source = new SkillCatalog("cert-test", skills);
        var timing = new ResearchPolicy { BaseSeconds = 2, BaseTimeStepSeconds = 1, MinimumSeconds = 1,
            SecondsPerBuildSecond = 0, SecondsPerMaterialRoot = 0 };
        var pricing = new ResearchPricing();
        check(ReferenceEquals(source, EngineeringCertifications.Build(source, timing, pricing, new EngineeringPolicy())),
            "existing servers do not silently enable certification gates");
        var policy = new EngineeringPolicy { Enabled = true };
        var catalog = EngineeringCertifications.Build(source, timing, pricing, policy);
        var engine = new ResearchEngine(catalog, timing);
        DateTime now = new DateTime(2026, 10, 19, 12, 0, 0, DateTimeKind.Utc);
        var player = engine.NewPlayer(77, now);
        for (int tier = 1; tier <= 3; tier++)
        {
            var certificate = catalog.Get(EngineeringCertifications.Id(tier));
            check(certificate.Unlocks.Count == 0 && !certificate.Quantum && certificate.Prerequisites.Contains("A" + (tier - 1)) &&
                certificate.Prerequisites.Contains("B" + (tier - 1)) && certificate.Prerequisites.All(id => !id.StartsWith("Quantum")),
                "Engineering certification requires every previous-tier normal technology and no Quantum research: " + tier);
            check(catalog.Get("A" + tier).Prerequisites.Contains(certificate.Id) && catalog.Get("B" + tier).Prerequisites.Contains(certificate.Id),
                "every normal next-tier technology requires its Engineering certification: " + tier);
            check(engine.Estimate(certificate.Id).DurationSeconds == 14400 * Math.Pow(1.5, tier - 1) &&
                certificate.CreditCost == (long)(1000000 * Math.Pow(1.5, tier)),
                "certification times and prices scale by 1.5 per rank: " + tier);
        }
        void Enroll(string id) => engine.Enqueue(player, id, now, new ResearchPayment { SkillId = id, SteamId = player.SteamId,
            Credits = engine.Estimate(id).CreditCost, TransactionId = Guid.NewGuid().ToString("N") });
        Reject(() => Enroll("A1"), check, "a new player cannot skip the certification gate to T1");
        Enroll("A0");
        Reject(() => Enroll(EngineeringCertifications.Id(1)), check, "one missing normal technology prevents certification enrollment");
        Enroll("B0"); Enroll(EngineeringCertifications.Id(1)); Enroll("A1"); Enroll("B1");
        Enroll(EngineeringCertifications.Id(2)); Enroll("A2"); Enroll("B2");
        Enroll(EngineeringCertifications.Id(3)); Enroll("A3"); Enroll("B3");
        check(player.Queue.Skip(1).All(j => j.StartedUtc == default(DateTime)) && player.Certifications.Count == 0,
            "certifications share the single active queue instead of running parallel timers");
        engine.Cancel(player, "B0", now);
        Reject(() => engine.Resume(player, EngineeringCertifications.Id(3), now), check,
            "banked certification payment cannot bypass a canceled previous-tier requirement");
        foreach (string id in new[] { "B0", EngineeringCertifications.Id(1), "A1", "B1", EngineeringCertifications.Id(2),
            "A2", "B2", EngineeringCertifications.Id(3), "A3", "B3" }) engine.Resume(player, id, now);
        double total = player.Queue.Sum(j => j.DurationSeconds);
        var finished = engine.Advance(player, now.AddSeconds(total + 100));
        check(player.Queue.Count == 0 && player.Certifications.Count == 3 && !player.Completed.Contains("QuantumA3"),
            "a sequential offline queue can complete all three Engineering ranks without Quantum research");
        check(player.Certifications[0].CompletedUtc == now.AddSeconds(4 + 14400) &&
            player.Certifications.All(a => a.CompletedUtc.Kind == DateTimeKind.Utc) &&
            player.Certifications.Select(a => a.CompletedUtc).SequenceEqual(player.Certifications.Select(a => a.CompletedUtc).OrderBy(d => d)),
            "permanent certification dates record actual offline finish times rather than login time");
        var reply = ResearchProtocol.Decode<ResearchReply>(ResearchProtocol.Encode(new ResearchReply { Certifications = player.Certifications }));
        check(reply.Certifications.Count == 3 && reply.Certifications[2].CompletedUtc == player.Certifications[2].CompletedUtc,
            "earned certifications and finish dates survive the shared client protocol");
        engine.Validate(player);
        check(skills.All(s => s.Prerequisites.All(id => !EngineeringCertifications.IsCertification(id))) && source.Version == "cert-test",
            "certification construction does not mutate the source technology catalog");

        var dlc = new HashSet<string>(new[] { "Block/B0", "Block/B1", "Block/B2", "Block/B3", "Block/A0-DLC" });
        var withMixedVariants = catalog.Skills.ToList();
        withMixedVariants.Single(s => s.Id == "A0").Unlocks.Add("Block/A0-DLC");
        var corrected = EngineeringCertifications.RemoveDlcOnlyPrerequisites(new SkillCatalog(catalog.Version, withMixedVariants), dlc);
        check(corrected.Get(EngineeringCertifications.Id(1)).Prerequisites.SequenceEqual(new[] { "A0" }) &&
            corrected.Get(EngineeringCertifications.Id(2)).Prerequisites.Contains("A1") &&
            !corrected.Get(EngineeringCertifications.Id(2)).Prerequisites.Contains("B1"),
            "DLC-only technologies are optional for Engineering, while mixed groups with buildable base variants still count");
        check(corrected.Get("B1").Prerequisites.Contains("B0") && corrected.Get("B0").CreditCost == catalog.Get("B0").CreditCost &&
            catalog.Get(EngineeringCertifications.Id(1)).Prerequisites.Contains("B0"),
            "optional DLC purchases keep their own tier progression and price while their source catalog stays intact");
    }

    private static void Reject(Action action, Action<bool, string> check, string message)
    {
        try { action(); check(false, message); }
        catch (InvalidOperationException) { check(true, message); }
    }
}
