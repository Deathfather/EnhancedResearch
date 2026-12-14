extern alias backend;
using System;
using System.IO;
using System.Reflection;
using System.Xml.Serialization;
using Sandbox.ModAPI;
using VRage.Game.ModAPI;
using Client = EnhancedResearch.Core;
using Server = backend::EnhancedResearch.Core;
using Terminal = EnhancedResearch.ShipTools;
using Tools = EnhancedWeldersGrinders;

internal static class ContractChecks
{
    internal static void Run(Action<bool, string> check)
    {
        check(Client.ResearchProtocol.Channel == Server.ResearchProtocol.Channel &&
            Client.CompanionProtocol.Channel == Server.CompanionProtocol.Channel &&
            Terminal.ToolProtocol.Channel == Tools.ToolProtocol.Channel, "client and server channels match");
        var saved = MyAPIGateway.Utilities;
        try
        {
            // Model the game's XML string boundary; the Workshop and server codecs run unmodified.
            MyAPIGateway.Utilities = SessionChecks.Proxy<IMyUtilities>(call =>
            {
                var serializer = new XmlSerializer(((MethodInfo)call.MethodBase).GetGenericArguments()[0]);
                if (call.MethodName == "SerializeFromXML")
                    using (var reader = new StringReader((string)call.Args[0])) return serializer.Deserialize(reader);
                if (call.MethodName != "SerializeToXML") throw new InvalidOperationException(call.MethodName);
                using (var writer = new StringWriter())
                {
                    serializer.Serialize(writer, call.Args[0]);
                    return writer.ToString();
                }
            });
            var session = new Server.CompanionSession(new Server.CompanionPolicy(), 0);
            var challenge = Client.ResearchProtocol.Decode<Client.CompanionMessage>(
                Server.ResearchProtocol.Encode(new Server.CompanionMessage { Challenge = session.Challenge }));
            var reply = Client.ResearchProtocol.Encode(new Client.CompanionMessage { Challenge = challenge.Challenge });
            check(reply.Length <= Server.CompanionProtocol.MaximumBytes &&
                session.Accept(Server.ResearchProtocol.Decode<Server.CompanionMessage>(reply), 1),
                "Workshop response passes server admission");
            var order = Server.ResearchProtocol.Decode<Server.ResearchRequest>(Client.ResearchProtocol.Encode(
                new Client.ResearchRequest { Action = "reorder", QueueOrder = new System.Collections.Generic.List<string> { "B", "A" } }));
            check(order.Version == Server.ResearchProtocol.Version && order.QueueOrder[0] == "B" &&
                order.QueueOrder[1] == "A", "Workshop queue order reaches the server");
            var state = new Server.ResearchReply {
                Credits = 3000, ActiveResearch = new Server.ActiveResearchInfo { SkillId = "B", Rate = 5 },
                BuyoutOffer = new Server.ResearchBuyoutOffer { SkillId = "B", Credits = 1250, Token = "quote" }
            };
            state.Queue.Add(new Server.ResearchJob { SkillId = "B", DurationSeconds = 900, ProgressSeconds = 600 });
            var status = Client.ResearchProtocol.Decode<Client.ResearchReply>(Server.ResearchProtocol.Encode(state));
            check(status.Credits == 3000 && status.ActiveResearch.Rate == 5 && status.Queue[0].ProgressSeconds == 600 &&
                status.BuyoutOffer.SkillId == "B" && status.BuyoutOffer.Credits == 1250 && status.BuyoutOffer.Token == "quote",
                "server credits, progress, rate and buyout quote reach the Workshop client");
        }
        finally { MyAPIGateway.Utilities = saved; }

        var request = new Terminal.ToolRequest { RequestId = 5, ToolId = 7, Action = "ignore", TargetKey = "target", Revision = 11 };
        var edit = Tools.ToolProtocol.DecodeRequest(Terminal.ToolProtocol.Encode(request));
        check(edit.Action == "ignore" && edit.ToolId == 7 && edit.TargetKey == "target" && edit.Revision == 11,
            "Workshop target edit reaches the embedded tool service");
        var result = new Tools.ToolSnapshot { RequestId = edit.RequestId, ToolId = edit.ToolId, Revision = 12, Managed = true };
        var snapshot = Terminal.ToolProtocol.DecodeSnapshot(Tools.ToolProtocol.Encode(result, edit.WireVersion));
        check(snapshot.RequestId == 5 && snapshot.ToolId == 7 && snapshot.Revision == 12 && snapshot.Managed,
            "server snapshot matches the Workshop terminal request");
    }
}
