using System;
using System.Threading;
using Torch.Commands;
using Torch.Commands.Permissions;
using VRage.Game.ModAPI;

namespace EnhancedResearch.Torch
{
    [Category("research")]
    public sealed class ResearchCommands : CommandModule
    {
        private static int waiting;

        [Command("finish", "Quote the Space Credits price to finish your active technology.")]
        [Permission(MyPromoteLevel.None)]
        public void Finish() => Submit(null);

        [Command("confirm", "Confirm a Space Credits quote for your active technology.")]
        [Permission(MyPromoteLevel.None)]
        public void Confirm(string token) => Submit(token);

        private void Submit(string token)
        {
            var context = Context;
            if (Interlocked.Increment(ref waiting) > 32)
            {
                Interlocked.Decrement(ref waiting);
                context.Respond("Research is busy. Try again shortly.");
                return;
            }
            try
            {
                context.Torch.Invoke(() =>
                {
                    try
                    {
                        var plugin = ResearchPlugin.Instance;
                        var player = context.Player;
                        if (plugin == null || player == null) { context.Respond("Join the world as a player to use Research."); return; }
                        context.Respond(plugin.Buyout(player.SteamUserId, player.IdentityId, token));
                    }
                    catch (ArgumentException error) { context.Respond(error.Message); }
                    catch (InvalidOperationException error) { context.Respond(error.Message); }
                    catch (Exception error) { ResearchPlugin.ReportBuyoutFailure(error); context.Respond("Research could not finish the purchase. Check your queue before retrying."); }
                    finally { Interlocked.Decrement(ref waiting); }
                });
            }
            catch
            {
                Interlocked.Decrement(ref waiting);
                context.Respond("Research is not available right now.");
            }
        }
    }
}
