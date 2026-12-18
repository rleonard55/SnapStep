using System.IO;
using SnapStep.Core;

namespace SnapStep.Studio;

internal static class ProjectFolders
{
    internal static void CheckLocation(string path)
    {
        if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal) ||
            !Directory.Exists(path) || new DriveInfo(path).DriveType == DriveType.Network ||
            (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Choose a local folder.");
    }

    internal static string NewPath(string parent, string name)
    {
        var path = CheckedPath(parent, name);
        if (Path.Exists(path)) throw new IOException("That project already exists.");
        return path;
    }

    internal static string CheckedPath(string parent, string name)
    {
        CheckLocation(parent);
        if (string.IsNullOrWhiteSpace(name) || name.Length > 80 || name != name.Trim() ||
            name.EndsWith('.') || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new InvalidDataException("Invalid project name.");
        var stem = name.Split('.')[0].TrimEnd().ToUpperInvariant();
        if (stem is "CON" or "PRN" or "AUX" or "NUL" ||
            stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && "123456789¹²³".Contains(stem[3]))
            throw new InvalidDataException("Reserved project name.");
        return Path.Combine(parent, name);
    }

    internal static string Create(string parent, string name, Recording recording, Dictionary<int, byte[]> images)
    {
        string path = NewPath(parent, name);
        // A same-parent rename publishes the complete project without replacing a racing writer.
        string staging = Path.Combine(parent, $".snapstep-{Guid.NewGuid():N}");
        using (var store = new LocalProfile(staging)) store.SaveRecording(recording, images);
        Directory.Move(staging, path);
        return path;
    }

    internal static (LocalProfile Store, Guid Id) Open(string path)
    {
        CheckLocation(path);
        var ids = LocalProfile.FindRecordings(path).Take(2).ToArray();
        if (ids.Length != 1 || File.Exists(Path.Combine(path, "registration.v1.bin")))
            throw new InvalidDataException("Choose a single project folder.");
        foreach (var file in Directory.EnumerateFiles(path))
        {
            var name = Path.GetFileName(file);
            if ((name.Equals("profile.lock", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("tutorial-", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("images-", StringComparison.OrdinalIgnoreCase)) &&
                (File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Linked project files are unsupported.");
        }
        return (new LocalProfile(path), ids[0]);
    }
}
