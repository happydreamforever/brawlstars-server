using System;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;

namespace BrawlServer.Persistence
{
    /// <summary>Atomic JSON file persistence with camelCase naming to match the client's JsonUtility field names.</summary>
    public sealed class JsonStore
    {
        private static readonly JsonSerializerOptions Options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = true,
        };

        private readonly string _directory;

        public JsonStore(string directory)
        {
            _directory = directory;
            System.IO.Directory.CreateDirectory(directory);
        }

        public string BaseDirectory => _directory;

        public T Load<T>(string fileName, Func<T> fallbackFactory)
        {
            string path = Path.Combine(_directory, fileName);
            try
            {
                if (!File.Exists(path))
                {
                    var seeded = fallbackFactory();
                    Save(fileName, seeded);
                    return seeded;
                }
                using (var stream = File.OpenRead(path))
                {
                    return JsonSerializer.DeserializeAsync<T>(stream, Options).GetAwaiter().GetResult();
                }
            }
            catch (Exception)
            {
                return fallbackFactory();
            }
        }

        public void Save(string fileName, object value)
        {
            string path = Path.Combine(_directory, fileName);
            string tmp = path + ".tmp";
            string json = JsonSerializer.Serialize(value, Options);
            File.WriteAllText(tmp, json, new UTF8Encoding(false));
            File.Move(tmp, path, overwrite: true);
        }

        public string[] LoadLines(string fileName, string[] fallback)
        {
            string path = Path.Combine(_directory, fileName);
            try
            {
                if (!File.Exists(path))
                {
                    File.WriteAllLines(path, fallback ?? Array.Empty<string>());
                    return fallback ?? Array.Empty<string>();
                }
                return File.ReadAllLines(path);
            }
            catch
            {
                return fallback ?? Array.Empty<string>();
            }
        }

        public static string Escape(string value)
        {
            if (string.IsNullOrEmpty(value)) return string.Empty;
            return JsonEncodedText.Encode(value).ToString();
        }

        public static string Serialize(object value)
        {
            return JsonSerializer.Serialize(value, Options);
        }
    }
}
