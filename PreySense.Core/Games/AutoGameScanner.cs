using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.Win32;
using PreySense.Mode;

namespace PreySense.Core.Games;

public readonly record struct DiscoveredGame(string DisplayName, string ExecutablePath, string Store);

/// <summary>
/// On-demand local scanner for installed Steam, Epic Games, GOG, and Xbox / Microsoft Store games.
/// </summary>
public static class AutoGameScanner
{
    private static readonly string[] IgnoredExeSubstrings =
    [
        "unins", "setup", "install", "redist", "vcredist", "dxsetup", "crash", "report",
        "updater", "launcher", "eac_", "easyanticheat", "battleye", "beservice", "benchmark",
        "config", "helper", "webview", "cefprocess", "unitycrashhandler", "ue4prereq", "ueprereq"
    ];

    private static readonly int[] IgnoredSteamAppIds = [228980, 1070560, 1391110, 1628350, 1493710, 1887720, 2348590];

    public static IReadOnlyList<DiscoveredGame> ScanAll()
    {
        var results = new List<DiscoveredGame>();
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void TryAdd(string name, string? exePath, string store)
        {
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(exePath)) return;
            string normalized = GameProfileStore.NormalizeExecutablePath(exePath);
            if (!normalized.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(normalized)) return;
            if (seenPaths.Add(normalized))
                results.Add(new DiscoveredGame(name.Trim(), normalized, store));
        }

        try { foreach (var g in ScanSteam()) TryAdd(g.DisplayName, g.ExecutablePath, g.Store); } catch { }
        try { foreach (var g in ScanEpic()) TryAdd(g.DisplayName, g.ExecutablePath, g.Store); } catch { }
        try { foreach (var g in ScanGog()) TryAdd(g.DisplayName, g.ExecutablePath, g.Store); } catch { }
        try { foreach (var g in ScanXbox()) TryAdd(g.DisplayName, g.ExecutablePath, g.Store); } catch { }

        return results.OrderBy(g => g.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static IEnumerable<DiscoveredGame> ScanSteam(string? steamRootOverride = null)
    {
        string? steamPath = steamRootOverride;
        if (string.IsNullOrWhiteSpace(steamPath))
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam")
                ?? Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Valve\Steam");
            steamPath = key?.GetValue("SteamPath") as string ?? key?.GetValue("InstallPath") as string;
        }
        if (string.IsNullOrWhiteSpace(steamPath) || !Directory.Exists(steamPath))
            yield break;

        var libraries = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { steamPath };
        string vdfPath = Path.Combine(steamPath, "steamapps", "libraryfolders.vdf");
        if (File.Exists(vdfPath))
        {
            string vdf = File.ReadAllText(vdfPath);
            foreach (Match m in Regex.Matches(vdf, "\"path\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase))
            {
                string lib = m.Groups[1].Value.Replace(@"\\", @"\");
                if (Directory.Exists(lib)) libraries.Add(lib);
            }
        }

        foreach (string lib in libraries)
        {
            string steamapps = Path.Combine(lib, "steamapps");
            if (!Directory.Exists(steamapps)) continue;
            foreach (string manifest in Directory.EnumerateFiles(steamapps, "appmanifest_*.acf"))
            {
                string text = File.ReadAllText(manifest);
                var appIdMatch = Regex.Match(text, "\"appid\"\\s+\"(\\d+)\"", RegexOptions.IgnoreCase);
                var nameMatch = Regex.Match(text, "\"name\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase);
                var dirMatch = Regex.Match(text, "\"installdir\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase);
                if (!appIdMatch.Success || !nameMatch.Success || !dirMatch.Success) continue;
                if (int.TryParse(appIdMatch.Groups[1].Value, out int appId) && IgnoredSteamAppIds.Contains(appId)) continue;

                string installDir = Path.Combine(steamapps, "common", dirMatch.Groups[1].Value);
                string? exe = FindPrimaryExecutable(installDir, nameMatch.Groups[1].Value);
                if (exe != null)
                    yield return new DiscoveredGame(nameMatch.Groups[1].Value, exe, "Steam");
            }
        }
    }

    public static IEnumerable<DiscoveredGame> ScanEpic(string? manifestsDirOverride = null)
    {
        string manifestsDir = manifestsDirOverride
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "Epic", "EpicGamesLauncher", "Data", "Manifests");
        if (!Directory.Exists(manifestsDir)) yield break;

        foreach (string itemFile in Directory.EnumerateFiles(manifestsDir, "*.item"))
        {
            DiscoveredGame? found = null;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(itemFile));
                var root = doc.RootElement;
                string? name = root.TryGetProperty("DisplayName", out var dn) ? dn.GetString() : null;
                string? installLoc = root.TryGetProperty("InstallLocation", out var il) ? il.GetString() : null;
                string? launchExe = root.TryGetProperty("LaunchExecutable", out var le) ? le.GetString() : null;
                if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(installLoc))
                {
                    string? exe = !string.IsNullOrWhiteSpace(launchExe)
                        ? Path.Combine(installLoc, launchExe)
                        : FindPrimaryExecutable(installLoc, name);
                    if (exe != null && File.Exists(exe))
                        found = new DiscoveredGame(name, exe, "Epic");
                }
            }
            catch { }
            if (found is { } g) yield return g;
        }
    }

    public static IEnumerable<DiscoveredGame> ScanGog()
    {
        using var root = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\GOG.com\Games")
            ?? Registry.LocalMachine.OpenSubKey(@"SOFTWARE\GOG.com\Games");
        if (root == null) yield break;

        foreach (string subName in root.GetSubKeyNames())
        {
            using var sub = root.OpenSubKey(subName);
            if (sub == null) continue;
            string? name = sub.GetValue("gameName") as string;
            string? exe = sub.GetValue("exe") as string;
            string? path = sub.GetValue("path") as string;
            if (string.IsNullOrWhiteSpace(name)) continue;
            if (string.IsNullOrWhiteSpace(exe) && !string.IsNullOrWhiteSpace(path))
                exe = FindPrimaryExecutable(path, name);
            if (!string.IsNullOrWhiteSpace(exe) && File.Exists(exe))
                yield return new DiscoveredGame(name, exe, "GOG");
        }
    }

    public static IEnumerable<DiscoveredGame> ScanXbox(IEnumerable<string>? xboxRootsOverride = null)
    {
        IEnumerable<string> roots = xboxRootsOverride ?? DriveInfo.GetDrives()
            .Where(d => d.DriveType == DriveType.Fixed && d.IsReady)
            .Select(d => Path.Combine(d.RootDirectory.FullName, "XboxGames"));

        foreach (string xboxRoot in roots)
        {
            if (!Directory.Exists(xboxRoot)) continue;
            foreach (string gameDir in Directory.EnumerateDirectories(xboxRoot))
            {
                string contentDir = Path.Combine(gameDir, "Content");
                string searchRoot = Directory.Exists(contentDir) ? contentDir : gameDir;
                string configPath = Path.Combine(searchRoot, "MicrosoftGame.config");
                string displayName = Path.GetFileName(gameDir);
                string? exe = null;

                if (File.Exists(configPath))
                {
                    try
                    {
                        var xml = XDocument.Load(configPath);
                        string? shellName = xml.Descendants("ShellVisuals").FirstOrDefault()?.Attribute("DefaultDisplayName")?.Value;
                        if (!string.IsNullOrWhiteSpace(shellName) && !shellName.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase))
                            displayName = shellName;
                        string? relExe = xml.Descendants("Executable").FirstOrDefault()?.Attribute("Name")?.Value;
                        if (!string.IsNullOrWhiteSpace(relExe))
                        {
                            string candidate = Path.Combine(searchRoot, relExe);
                            if (File.Exists(candidate)) exe = candidate;
                        }
                    }
                    catch { }
                }

                exe ??= FindPrimaryExecutable(searchRoot, displayName);
                if (exe != null && File.Exists(exe))
                    yield return new DiscoveredGame(displayName, exe, "Xbox");
            }
        }
    }

    public static string? FindPrimaryExecutable(string installDir, string gameName)
    {
        if (string.IsNullOrWhiteSpace(installDir) || !Directory.Exists(installDir)) return null;
        var candidates = new List<FileInfo>();
        try
        {
            var opts = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 3, IgnoreInaccessible = true };
            foreach (string path in Directory.EnumerateFiles(installDir, "*.exe", opts))
            {
                string fileName = Path.GetFileName(path);
                if (IgnoredExeSubstrings.Any(s => fileName.Contains(s, StringComparison.OrdinalIgnoreCase))) continue;
                candidates.Add(new FileInfo(path));
            }
        }
        catch { return null; }

        if (candidates.Count == 0) return null;
        string cleanName = Regex.Replace(gameName, "[^a-zA-Z0-9]", "");
        return candidates
            .OrderByDescending(f => !string.IsNullOrEmpty(cleanName) &&
                Regex.Replace(Path.GetFileNameWithoutExtension(f.Name), "[^a-zA-Z0-9]", "")
                    .Contains(cleanName, StringComparison.OrdinalIgnoreCase))
            .ThenBy(f => f.DirectoryName?.Length ?? int.MaxValue)
            .ThenByDescending(f => f.Length)
            .First().FullName;
    }
}
