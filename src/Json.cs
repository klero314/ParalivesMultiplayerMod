using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Serialization;

namespace ParalivesOnline
{
    // Splits the output of JsonUtility into its top-level fields, so only the ones that changed are sent.
    // JsonUtility.FromJsonOverwrite leaves fields missing from the text untouched.
    public static class Fields
    {
        // Values equal to the known ones reuse those strings: this runs all the time and garbage makes the picture stop.
        public static Dictionary<string, string> Split(string json, Dictionary<string, string> known = null)
        {
            var fields = new Dictionary<string, string>();
            int i = 1;
            while (i < json.Length && json[i] != '}')
            {
                if (json[i] == ',') i++;
                int endOfKey = json.IndexOf('"', i + 1);
                string key = json.Substring(i + 1, endOfKey - i - 1);
                int start = endOfKey + 2, at = start, depth = 0;
                bool inString = false;
                for (; at < json.Length; at++)
                {
                    char c = json[at];
                    if (inString) { if (c == '\\') at++; else if (c == '"') inString = false; }
                    else if (c == '"') inString = true;
                    else if (c == '{' || c == '[') depth++;
                    else if (c == '}' || c == ']') { if (depth-- == 0) break; }
                    else if (c == ',' && depth == 0) break;
                }
                fields[key] = known != null && known.TryGetValue(key, out string old) && old.Length == at - start && string.CompareOrdinal(json, start, old, 0, old.Length) == 0 ? old : json.Substring(start, at - start);
                i = at;
            }
            return fields;
        }

        public static string Join(IEnumerable<KeyValuePair<string, string>> fields)
        {
            var sb = new StringBuilder("{");
            foreach (var f in fields)
            {
                if (sb.Length > 1) sb.Append(',');
                sb.Append('"').Append(f.Key).Append("\":").Append(f.Value);
            }
            return sb.Append('}').ToString();
        }
    }

    // For the game types JsonUtility cannot handle (dictionaries, tuples, classes without [Serializable]).
    // Only fields are written, and never references to scene objects or assets.
    public static class Wire
    {
        private class FieldsOnly : DefaultContractResolver
        {
            protected override IList<JsonProperty> CreateProperties(Type type, MemberSerialization _) =>
                Hierarchy(type).SelectMany(t => t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                    .Where(f => !typeof(UnityEngine.Object).IsAssignableFrom(f.FieldType) && !typeof(AssetData).IsAssignableFrom(f.FieldType)
                                && !typeof(Delegate).IsAssignableFrom(f.FieldType))
                    .Select(f => { var p = base.CreateProperty(f, MemberSerialization.Fields); p.Readable = p.Writable = true; p.Ignored = false; return p; })
                    .GroupBy(p => p.PropertyName).Select(g => g.First()).ToList();

            private static IEnumerable<Type> Hierarchy(Type t)
            {
                for (; t != null && t != typeof(object) && t != typeof(ValueType); t = t.BaseType) yield return t;
            }
        }

        // TypeNameHandling stays off: what arrives can only become the type we ask for.
        private static readonly JsonSerializerSettings Options = new JsonSerializerSettings
        {
            ContractResolver = new FieldsOnly(), NullValueHandling = NullValueHandling.Ignore,
            DefaultValueHandling = DefaultValueHandling.Include, ObjectCreationHandling = ObjectCreationHandling.Replace,
            ReferenceLoopHandling = ReferenceLoopHandling.Ignore, MaxDepth = 64,
        };

        public static string To<T>(T value) => JsonConvert.SerializeObject(value, typeof(T), Options);
        public static T From<T>(string json) => JsonConvert.DeserializeObject<T>(json, Options);

        private const int MaxUnpacked = 128 * 1024 * 1024;   // a small message must not be able to fill the memory

        public static byte[] Pack(byte[] raw)
        {
            using var ms = new MemoryStream();
            using (var z = new DeflateStream(ms, CompressionLevel.Fastest)) z.Write(raw, 0, raw.Length);
            return ms.ToArray();
        }

        public static byte[] UnpackBytes(byte[] data)
        {
            using var z = new DeflateStream(new MemoryStream(data), CompressionMode.Decompress);
            using var ms = new MemoryStream();
            var chunk = new byte[64 * 1024];
            for (int n; (n = z.Read(chunk, 0, chunk.Length)) > 0;)
            {
                if (ms.Length + n > MaxUnpacked) throw new InvalidDataException("message too large");
                ms.Write(chunk, 0, n);
            }
            return ms.ToArray();
        }

        public static byte[] Pack(string text) => Pack(Encoding.UTF8.GetBytes(text));
        public static string Unpack(byte[] data) => Encoding.UTF8.GetString(UnpackBytes(data));

        public static void WriteText(this BinaryWriter w, string text) { byte[] b = Pack(text); w.Write(b.Length); w.Write(b); }
        public static string ReadText(this BinaryReader r) => Unpack(r.ReadBytes(r.ReadInt32()));
    }
}
