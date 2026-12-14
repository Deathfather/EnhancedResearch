using System;
using System.IO;
using System.Xml;
using System.Xml.Serialization;

namespace EnhancedResearch.Torch
{
    internal static class StateFiles
    {
        public static T Read<T>(string path)
        {
            using (var reader = XmlReader.Create(path, Settings()))
                return (T)new XmlSerializer(typeof(T)).Deserialize(reader);
        }
        public static T Parse<T>(string xml)
        {
            using (var text = new StringReader(xml))
            using (var reader = XmlReader.Create(text, Settings()))
                return (T)new XmlSerializer(typeof(T)).Deserialize(reader);
        }
        public static string Format<T>(T value)
        {
            using (var text = new StringWriter(System.Globalization.CultureInfo.InvariantCulture))
            {
                new XmlSerializer(typeof(T)).Serialize(text, value);
                return text.ToString();
            }
        }
        public static void Write<T>(string path, T value)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            // Keep the atomic sibling name bounded even when the destination is near MAX_PATH.
            string temp = Path.Combine(Path.GetDirectoryName(path), ".r-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
                {
                    new XmlSerializer(typeof(T)).Serialize(file, value);
                    file.Flush(true);
                }
                if (File.Exists(path)) File.Replace(temp, path, path + ".bak");
                else File.Move(temp, path);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
        private static XmlReaderSettings Settings()
        {
            return new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null,
                MaxCharactersInDocument = 32 * 1024 * 1024 };
        }
    }
}
