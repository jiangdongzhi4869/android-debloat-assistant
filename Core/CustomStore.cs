using System.IO;
using System.Text.Json;

namespace DebloatAssistant.Core;

public sealed record CustomEntry(string Name, string Package, string Note);

/// <summary>自定义应用的外部保存：程序同目录的 custom-apps.json。</summary>
public static class CustomStore
{
    private sealed class Payload
    {
        public List<CustomEntry> Apps { get; set; } = new();
    }

    public static string DefaultPath => Path.Combine(AppContext.BaseDirectory, "custom-apps.json");

    public static List<CustomEntry> Load(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return new List<CustomEntry>();
            }
            var payload = JsonSerializer.Deserialize<Payload>(File.ReadAllText(path));
            return payload?.Apps ?? new List<CustomEntry>();
        }
        catch
        {
            return new List<CustomEntry>();
        }
    }

    public static void Save(string path, IEnumerable<CustomEntry> apps)
    {
        var payload = new Payload { Apps = apps.ToList() };
        var json = JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(path, json);
    }
}
