using System;
using System.IO;

namespace EnhancedResearch.Torch
{
    internal sealed class ServerSettingsStore
    {
        public string Path { get; }
        private string original;
        private bool loaded;

        public ServerSettingsStore(string path) { Path = path; }

        public ServerSettings Load()
        {
            loaded = false;
            string text = File.Exists(Path) ? File.ReadAllText(Path) : null;
            var settings = text == null ? new ServerSettings() : StateFiles.Parse<ServerSettings>(text);
            settings.Validate();
            original = text;
            loaded = true;
            return settings;
        }

        public void Save(ServerSettings settings)
        {
            if (!loaded) throw new InvalidOperationException("Load a valid configuration before saving.");
            settings.Validate();
            string current = File.Exists(Path) ? File.ReadAllText(Path) : null;
            if (current != original) throw new InvalidOperationException("The settings file changed outside this panel. Reload it before saving.");
            StateFiles.Write(Path, settings);
            original = File.ReadAllText(Path);
        }
    }
}
