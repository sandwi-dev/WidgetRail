using System.Security.Cryptography;
using System.Text;

namespace WidgetRail.Shared;

// Only the owner of an offline file needs the eviction address. Neither
// filenames nor delivery URLs are written to the host's derived-data cache.
internal static class AudioPeakFiles
{
    internal static string Folder(string profile) => Path.Combine(profile, "cache", "audio-peaks");

    internal static string Location(string profile, string package, string file)
    {
        var key = SHA256.HashData(Encoding.UTF8.GetBytes(package + "\0" + Path.GetFullPath(file)));
        return Path.Combine(Folder(profile), Convert.ToHexString(key) + ".peak");
    }

    internal static string? OwnerProfile(string directory, string package)
    {
        var root = new DirectoryInfo(directory);
        return root.Name == package && root.Parent?.Name == "applications" ? root.Parent.Parent?.FullName : null;
    }

    internal static bool Retired(string profile, string package, string path)
    {
        // Never probe a sibling of a user-selected file for cache control.
        if (package.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || package is "." or ".." or "") return false;
        var home = Path.Combine(profile, "applications", package);
        var relative = Path.GetRelativePath(home,path);
        return !Path.IsPathRooted(relative) && !relative.StartsWith("..",StringComparison.Ordinal) &&
            File.Exists(path+".remove");
    }

    internal static void Forget(string? profile, string package, string file)
    {
        if (profile == null) return;
        try { File.Delete(Location(profile,package,file)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
