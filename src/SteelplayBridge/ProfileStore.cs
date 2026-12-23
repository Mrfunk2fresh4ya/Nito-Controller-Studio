using System.Text.Json;
using System.Text.Json.Serialization;

namespace SteelplayBridge;

public static class ProfileStore
{
    private static readonly object Writer = new();
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true, MaxDepth = 16, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public static BridgeProfile LoadOrCreate(string path)
    {
        lock (Writer)
        {
            if (File.Exists(path)) return Load(path);
            var profile = BridgeProfile.CreateDefault();
            Save(path, profile);
            return profile;
        }
    }

    public static BridgeProfile Load(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length > 256 * 1024) throw new InvalidDataException("Profile exceeds 256 KiB.");
        using var document = JsonDocument.Parse(stream, new JsonDocumentOptions { MaxDepth = 16 });
        ValidateProperties(document.RootElement);
        var profile = document.RootElement.Deserialize<BridgeProfile>(JsonOptions);
        Validate(profile);
        return profile!;
    }

    private static void ValidateProperties(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var property in element.EnumerateObject())
            {
                if (!names.Add(property.Name)) throw new InvalidDataException("Duplicate JSON property.");
                ValidateProperties(property.Value);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
            foreach (var value in element.EnumerateArray()) ValidateProperties(value);
    }

    private static void Validate(BridgeProfile? profile)
    {
        var errors = ProfileValidator.Validate(profile);
        if (errors.Count > 0) throw new InvalidDataException(string.Join(" ", errors));
    }

    public static void Save(string path, BridgeProfile profile)
    {
        lock (Writer)
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(profile, JsonOptions);
            Validate(JsonSerializer.Deserialize<BridgeProfile>(bytes, JsonOptions));
            if (bytes.Length > 256 * 1024) throw new InvalidDataException("Profile exceeds 256 KiB.");
            path = Path.GetFullPath(path);
            var directory = Path.GetDirectoryName(path)!;
            Directory.CreateDirectory(directory);
            var temp = Path.Combine(directory, $"{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
            try
            {
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    stream.Write(bytes);
                    stream.Flush(flushToDisk: true);
                }
                if (File.Exists(path))
                {
                    // Normal saves must never rotate invalid destination bytes into a valid backup.
                    _ = Load(path);
                    File.Replace(temp, path, path + ".bak", true);
                }
                else File.Move(temp, path);
            }
            finally { File.Delete(temp); }
        }
    }
}
