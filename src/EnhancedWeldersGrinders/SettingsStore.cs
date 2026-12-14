using System;
using System.IO;
using System.Xml;
using System.Xml.Serialization;

namespace EnhancedWeldersGrinders
{
    public sealed class SettingsStore
    {
        private readonly string path;
        public SettingsStore(string path) { this.path = path; }

        public Settings Load()
        {
            if (!File.Exists(path)) return new Settings();
            using (var input = XmlReader.Create(path, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null }))
            {
                var value = (Settings)new XmlSerializer(typeof(Settings)).Deserialize(input);
                value.Validate();
                return value;
            }
        }

        public void Save(Settings value)
        {
            value.Validate();
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    new XmlSerializer(typeof(Settings)).Serialize(stream, value);
                    stream.Flush(true);
                }
                if (File.Exists(path)) File.Replace(temp, path, path + ".bak");
                else File.Move(temp, path);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
    }
}
