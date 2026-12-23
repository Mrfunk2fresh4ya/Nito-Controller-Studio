namespace SteelplayBridge;

/// <summary>Named Steelplay profiles stored as one JSON file each in the app's own profile folder.</summary>
public sealed class ProfileLibrary(string root)
{
    public const string DefaultName = "default";

    /// <summary>LocalAppData\NitoControllerStudio\Public\Profiles — easy to find and back up, and separate from DS4Windows.</summary>
    public static string DefaultRoot { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NitoControllerStudio", "Public", "Profiles");

    private static readonly System.Text.RegularExpressions.Regex DuplicateSuffix = new(@" \(\d+\)$");

    /// <summary>
    /// Copies profiles from <paramref name="oldRoot"/> that are not already here. "Name (2)" copies that are
    /// identical to "Name" are skipped. The old folder is left untouched. Returns the number copied.
    /// </summary>
    public int MigrateFrom(string oldRoot)
    {
        if (!Directory.Exists(oldRoot) || string.Equals(Path.GetFullPath(oldRoot), Path.GetFullPath(Root), StringComparison.OrdinalIgnoreCase)) return 0;
        Directory.CreateDirectory(Root);
        var copied = 0;
        foreach (var file in Directory.EnumerateFiles(oldRoot, "*.json"))
        {
            var name = Path.GetFileNameWithoutExtension(file);
            if (DuplicateSuffix.IsMatch(name))
            {
                var original = Path.Combine(oldRoot, DuplicateSuffix.Replace(name, "") + ".json");
                if (File.Exists(original) && SameContent(file, original)) continue;
            }
            var target = Path.Combine(Root, Path.GetFileName(file));
            if (File.Exists(target)) continue;
            try { _ = ProfileStore.Load(file); } catch (InvalidDataException) { continue; } // never migrate a broken profile
            File.Copy(file, target);
            copied++;
        }
        return copied;
    }

    /// <summary>True when <paramref name="name"/> exists and has the same macros/mappings (description ignored).</summary>
    public bool IsIdentical(string name, BridgeProfile profile)
    {
        if (!Exists(name)) return false;
        try { return Canonical(ProfileStore.Load(PathFor(name))) == Canonical(profile); }
        catch (Exception error) when (error is InvalidDataException or System.Text.Json.JsonException) { return false; }
    }

    private static bool SameContent(string a, string b)
    {
        try { return Canonical(ProfileStore.Load(a)) == Canonical(ProfileStore.Load(b)); }
        catch (Exception error) when (error is InvalidDataException or System.Text.Json.JsonException) { return false; }
    }

    private static string Canonical(BridgeProfile profile)
    {
        var description = profile.Description;
        profile.Description = "";
        try { return System.Text.Json.JsonSerializer.Serialize(profile); }
        finally { profile.Description = description; }
    }

    public string Root { get; } = root ?? throw new ArgumentNullException(nameof(root));

    public IReadOnlyList<string> List()
    {
        Directory.CreateDirectory(Root);
        var names = Directory.EnumerateFiles(Root, "*.json")
            .Select(Path.GetFileNameWithoutExtension)
            .OfType<string>()
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (!names.Contains(DefaultName, StringComparer.OrdinalIgnoreCase)) names.Insert(0, DefaultName);
        return names;
    }

    public string PathFor(string name) => Path.Combine(Root, SafeName(name) + ".json");

    public BridgeProfile LoadOrCreate(string name) => ProfileStore.LoadOrCreate(PathFor(name));

    public void Save(string name, BridgeProfile profile) => ProfileStore.Save(PathFor(name), profile);

    public bool Exists(string name) => File.Exists(PathFor(name));

    /// <summary>Keep invalid profiles intact and recover with a separate, inactive profile.</summary>
    public (string Name, BridgeProfile Profile, bool Recovered) OpenAtStartup(string? requested)
    {
        try
        {
            var name = !string.IsNullOrWhiteSpace(requested) && Exists(requested) ? SafeName(requested) : DefaultName;
            var profile = LoadOrCreate(name);
            _ = Profiles.ProfileCompiler.Compile(profile);
            return (name, profile, false);
        }
        catch (Exception error) when (error is InvalidDataException or System.Text.Json.JsonException or ArgumentException or IOException or UnauthorizedAccessException)
        {
            var fallback = UniqueName("Recovery");
            var profile = BridgeProfile.CreateDefault();
            Save(fallback, profile);
            return (fallback, profile, true);
        }
    }

    /// <summary>Returns a name that does not collide with an existing profile ("Arcade", "Arcade (2)", ...).</summary>
    public string UniqueName(string requested)
    {
        var baseName = SafeName(requested);
        if (!Exists(baseName)) return baseName;
        for (var i = 2; ; i++)
        {
            var suffix = FormattableString.Invariant($" ({i})");
            var candidate = Truncate(baseName, 80 - suffix.Length) + suffix;
            if (!Exists(candidate)) return candidate;
        }
    }

    public static string SafeName(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(name.Trim().Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim('.', ' ');
        if (cleaned.Length == 0) throw new ArgumentException("Profile name has no usable characters.", nameof(name));
        cleaned = Truncate(cleaned, 80).TrimEnd('.', ' ');
        if (System.Text.RegularExpressions.Regex.IsMatch(cleaned, @"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(\.|$)",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant))
            throw new ArgumentException("Choose a non-reserved Windows filename.", nameof(name));
        return cleaned;
    }

    private static string Truncate(string value, int limit)
    {
        if (value.Length <= limit) return value;
        return value[..(char.IsHighSurrogate(value[limit - 1]) ? limit - 1 : limit)];
    }
}
