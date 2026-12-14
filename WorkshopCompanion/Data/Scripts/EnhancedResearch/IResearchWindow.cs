namespace EnhancedResearch.Workshop
{
    internal interface IResearchWindow
    {
        bool Visible { get; }
        void Toggle(bool? open = null);
        void Suspend();
        void Tick(bool toolbarOpen = false);
        void FocusBlock(string id);
    }
}
