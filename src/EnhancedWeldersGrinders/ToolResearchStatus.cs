using System;
using Sandbox.Game.Weapons;

namespace EnhancedWeldersGrinders
{
    internal sealed partial class ToolRuntime
    {
        public void MarkResearchTargetsDenied(MyShipToolBase tool)
        { if (tool != null) states.GetOrCreateValue(tool).ResearchDeniedTargets = true; }

        public void SetResearchBlock(MyShipToolBase tool, string reason)
        {
            if (tool == null) return;
            var state = states.GetOrCreateValue(tool);
            state.ResearchReason = reason ?? "";
            if (state.ResearchReason.Length == 0) { state.ResearchDeniedTargets = false; return; }
            state.ActualWork = false; state.ExternalWork = false; state.LastPulse = DateTime.UtcNow;
            state.Current = ""; state.Waiting = state.ResearchReason;
            if (tool.EntityId != 0) coordinator.ReleaseTool(tool.EntityId);
        }
    }
}
