using System.Text.RegularExpressions;

internal static class ReleaseGuides
{
    // The source version can lead the public download. Use the README's explicit
    // tag so a pending release never forces docs to link to unpublished assets.
    public static void Check(string repository, List<string> failures)
    {
        const string releases = "https://github.com/sandwi-dev/WidgetRail/releases";
        const string label = "Download WidgetRail for Windows x64";
        const string verify = "docs/users/getting-started.md#verify-your-download";
        var readme = Read("README.md");
        var guide = Read("docs/users/getting-started.md");
        var match = Regex.Match(readme, Regex.Escape($"[{label}]({releases}/download/v") +
            @"(?<version>\d+\.\d+\.\d+(?:-[a-zA-Z0-9.-]+)?)/");
        if (!match.Success)
        {
            failures.Add("README.md needs a primary standard download with an explicit release tag.");
            return;
        }

        var version = match.Groups["version"].Value;
        // Drafts have their own versioned asset links before the README changes.
        CheckDownloads("README.md", readme, version);
        CheckDownloads("docs/users/getting-started.md", guide, version);
        var directory = Path.Combine(repository, "docs", "releases");
        if (!File.Exists(Path.Combine(directory, version + ".md")))
            failures.Add($"Missing release notes for the public download {version}.");
        if (Directory.Exists(directory))
        {
            foreach (var file in Directory.EnumerateFiles(directory, "*.md"))
            {
                var tag = Path.GetFileNameWithoutExtension(file);
                if (!Regex.IsMatch(tag, @"^\d+\.\d+\.\d+(?:-[a-zA-Z0-9.-]+)?$")) continue;
                var notes = File.ReadAllText(file);
                var path = $"docs/releases/{tag}.md";
                CheckDownloads(path, notes, tag, releaseNotes: true);
                Require(notes, $"[Verify download](https://github.com/sandwi-dev/WidgetRail/blob/main/{verify})", path);
                if (tag == version && notes.Contains("Draft for review", StringComparison.OrdinalIgnoreCase))
                    failures.Add($"{path} still has a draft notice for the public download.");
            }
        }

        void CheckDownloads(string path, string text, string tag, bool releaseNotes = false)
        {
            var standard = $"WidgetRail-{tag}-win-x64-setup.exe";
            var bare = $"WidgetRail-Bare-{tag}-win-x64-setup.exe";
            var assets = $"{releases}/download/v{tag}/";
            var firstLink = Regex.Matches(text, @"\[[^\]\r\n]+\]\([^)\r\n]+\)")
                .Select(m => m.Value).FirstOrDefault(link => releaseNotes ||
                    link.Contains(releases + "/download/", StringComparison.Ordinal) ||
                    link.Contains("-setup.exe", StringComparison.Ordinal));
            if (firstLink != $"[{label}]({assets}{standard})")
                failures.Add($"{path} must lead with the standard installer for {tag}.");
            var bareLabel = releaseNotes ? "Bare installer" : "Bare";
            Require(text, $"[{bareLabel}]({assets}{bare})", path);
            foreach (Match link in Regex.Matches(text, @"\]\((?<target>[^)\s]+(?:-setup\.exe|SHA256SUMS\.txt))\)"))
            {
                var target = link.Groups["target"].Value;
                if (target != assets + standard && target != assets + bare && target != assets + "SHA256SUMS.txt")
                    failures.Add($"{path} mixes release tags or installer filenames: {target}");
            }
            if (path == "README.md") return;
            Require(text, $"]({assets}SHA256SUMS.txt)", path);

            // Published preview.50 notes link to the guide without repeating the commands.
            if (releaseNotes && !text.Contains("Get-FileHash", StringComparison.Ordinal)) return;
            foreach (var (edition, filename) in new[] { ("Standard", standard), ("Bare", bare) })
            {
                var command = $"(Get-FileHash -Algorithm SHA256 -LiteralPath '.\\{filename}').Hash";
                if (!Regex.IsMatch(text, Regex.Escape($"**{edition}**") + @"\s+```powershell\s+" +
                    Regex.Escape(command) + @"\s+```"))
                    failures.Add($"{path} needs a SHA-256 example for the {edition} installer {filename}.");
            }
        }
        Require(readme, $"]({releases})", "README.md");
        Require(readme, $"]({verify})", "README.md");
        Require(guide, "## Verify your download", "Getting started");

        const string startup = "Start WidgetRail when I sign in";
        var installer = Read("eng/installer/WidgetRail.iss");
        if (!Regex.IsMatch(installer, @"(?m)^Name: startup;[^\r\n]*" + startup + @"[^\r\n]*Flags: unchecked\b"))
            failures.Add("Review the documented sign-in default against the installer's startup task.");
        Require(Read("src/FirstPartyWidgets/SettingsWidget/SettingsPresentation.cs"),
            $"UI.Select(\"{startup}\"", "Settings");
        foreach (var page in new[] { "customization", "troubleshooting" })
            Require(Read($"docs/users/{page}.md"), startup, page);
        var signIn = Regex.Match(guide, @"(?ms)^## Start at sign-in\s+.*?(?=^## |\z)").Value;
        Require(signIn, "Settings → General → Startup", "Getting started sign-in section");
        Require(signIn, startup, "Getting started sign-in section");
        foreach (var mode in new[] { "Off", "Standard", "Early" })
            Require(signIn, $"**{mode}**", "Getting started sign-in section");
        Require(signIn, "Disabled in Windows", "Getting started sign-in section");

        string Read(string path)
        {
            var file = Path.Combine(repository, path);
            if (File.Exists(file)) return File.ReadAllText(file);
            failures.Add($"Missing release documentation or source: {path}");
            return string.Empty;
        }

        void Require(string text, string term, string page)
        {
            if (!text.Contains(term, StringComparison.Ordinal)) failures.Add($"{page} is missing '{term}'.");
        }
    }
}
