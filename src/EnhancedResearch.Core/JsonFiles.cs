using System;
using System.Globalization;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Xml;

namespace EnhancedResearch.Core
{
    public static class JsonFiles
    {
        public const int MaximumBytes = 32 * 1024 * 1024;

        private static DataContractJsonSerializer Serializer<T>()
        {
            return new DataContractJsonSerializer(typeof(T), new DataContractJsonSerializerSettings {
                DateTimeFormat = new DateTimeFormat("o", CultureInfo.InvariantCulture) { DateTimeStyles = DateTimeStyles.RoundtripKind },
                MaxItemsInObjectGraph = 1000000, UseSimpleDictionaryFormat = true });
        }

        public static T Read<T>(string path)
        {
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (stream.Length > MaximumBytes) throw new InvalidDataException("Research JSON exceeds the storage limit.");
                var quotas = new XmlDictionaryReaderQuotas { MaxDepth = 32, MaxStringContentLength = MaximumBytes,
                    MaxArrayLength = 1000000, MaxBytesPerRead = 4096, MaxNameTableCharCount = 16384 };
                try
                {
                    using (var reader = JsonReaderWriterFactory.CreateJsonReader(stream, Encoding.UTF8, quotas, null))
                    {
                        var value = (T)Serializer<T>().ReadObject(reader);
                        if (reader.Read()) throw new InvalidDataException("Trailing content in research JSON.");
                        return value;
                    }
                }
                catch (SerializationException error) { throw new InvalidDataException("Invalid research JSON; recovery required.", error); }
                catch (XmlException error) { throw new InvalidDataException("Invalid research JSON; recovery required.", error); }
            }
        }

        public static void Write<T>(string path, T value)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
                {
                    using (var writer = JsonReaderWriterFactory.CreateJsonWriter(stream, Encoding.UTF8, false, true, "  "))
                        Serializer<T>().WriteObject(writer, value);
                    if (stream.Length > MaximumBytes) throw new InvalidDataException("Research JSON exceeds the storage limit; previous save retained.");
                    stream.Flush(true);
                }
                if (File.Exists(path)) File.Replace(temp, path, path + ".bak");
                else File.Move(temp, path);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }

        public static byte[] Encode<T>(T value)
        {
            using (var stream = new MemoryStream())
            {
                using (var writer = JsonReaderWriterFactory.CreateJsonWriter(stream, Encoding.UTF8, false, true, "  "))
                    Serializer<T>().WriteObject(writer, value);
                if (stream.Length > MaximumBytes) throw new InvalidDataException("Research JSON exceeds the storage limit.");
                return stream.ToArray();
            }
        }
    }
}
