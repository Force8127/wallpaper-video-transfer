using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.Win32;

namespace WallVault {
    // Discovery only. Existing local directories/files, normalized without a trailing slash.
    // A library with appmanifest_431960.acf need not be the one with the Workshop items.
    internal static class SteamLocator {
        const string Id = "431960";
        const string DefaultInstall = "wallpaper_engine";
        static readonly StringComparer CI = StringComparer.OrdinalIgnoreCase;
        static bool Eq(string a, string b) { return CI.Equals(a, b); }

        static string LocalPath(string input) {
            if (String.IsNullOrWhiteSpace(input)) return null;
            string s = input.Trim().Trim('"').Replace('/', '\\');
            // Steam libraries use absolute local drive paths. Do not follow UNC/device names from VDF.
            if (s.Length < 3 || !Char.IsLetter(s[0]) || s[1] != ':' || s[2] != '\\' ||
                s.IndexOf(':', 2) >= 0 || s.IndexOfAny(Path.GetInvalidPathChars()) >= 0) return null;
            try {
                string path = Path.GetFullPath(s);
                if (path.Length > 3) path = path.TrimEnd('\\');
                return path;
            } catch (Exception) { return null; }
        }

        static List<string> MachineRoots() {
            var roots = new List<string>();
            foreach (RegistryHive hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
            foreach (RegistryView view in new[] { RegistryView.Registry64, RegistryView.Registry32 }) {
                try {
                    using (var h = RegistryKey.OpenBaseKey(hive, view))
                    using (var key = h.OpenSubKey(@"Software\Valve\Steam", false)) {
                        if (key == null) continue;
                        foreach (string value in new[] { "SteamPath", "InstallPath", "SteamExe" }) {
                            string s = LocalPath(key.GetValue(value) as string);
                            if (s != null) roots.Add(value == "SteamExe" ? Path.GetDirectoryName(s) : s);
                        }
                    }
                } catch (Exception) { }
            }
            foreach (string name in new[] { "steam", "wallpaper32", "wallpaper64" }) {
                try {
                    foreach (var proc in Process.GetProcessesByName(name)) {
                        using (proc) try { roots.Add(Path.GetDirectoryName(proc.MainModule.FileName)); }
                        catch (Exception) { }
                    }
                } catch (Exception) { }
            }
            foreach (var kind in new[] { Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.ProgramFiles }) {
                string baseDir = Environment.GetFolderPath(kind);
                if (baseDir.Length != 0) roots.Add(Path.Combine(baseDir, "Steam"));
            }
            try {
                foreach (var drive in DriveInfo.GetDrives()) {
                    try {
                        if (drive.DriveType != DriveType.Fixed || !drive.IsReady) continue;
                        foreach (string sub in new[] { "Steam", "SteamLibrary", @"Games\Steam", @"Games\SteamLibrary",
                                                       @"Program Files (x86)\Steam", @"Program Files\Steam", "" })
                            roots.Add(Path.Combine(drive.Name, sub));
                    } catch (Exception) { }
                }
            } catch (Exception) { }
            return roots;
        }

        // Read a bounded snapshot even while Steam is rewriting its config. Ignore malformed files.
        // KeyValues quotes escape backslashes and quotes. Keep single Windows separators intact.
        static string Token(string text, ref int i) {
            while (i < text.Length) {
                char ch = text[i++];
                if (Char.IsWhiteSpace(ch)) continue;
                if (ch == '/' && i < text.Length && text[i] == '/') {
                    while (i < text.Length && text[i] != '\n') i++;
                    continue;
                }
                if (ch == '{' || ch == '}') return ch.ToString();
                if (ch != '"') {
                    int start = i - 1;
                    while (i < text.Length && !Char.IsWhiteSpace(text[i]) && text[i] != '{' && text[i] != '}') i++;
                    return text.Substring(start, i - start);
                }
                var b = new StringBuilder();
                while (i < text.Length) {
                    ch = text[i++];
                    if (ch == '"') return b.ToString();
                    if (ch == '\\' && i < text.Length && (text[i] == '\\' || text[i] == '"')) ch = text[i++];
                    b.Append(ch);
                }
            }
            return null;
        }

        static void ReadPairs(string path, Action<string, string, string> pair) {
            try {
                if (!File.Exists(path)) return;
                string text;
                const int limit = 8 * 1024 * 1024;
                using (var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) {
                    if (f.Length > limit) return;
                    byte[] data = new BinaryReader(f).ReadBytes((int)f.Length);
                    try { text = new UTF8Encoding(false, true).GetString(data); }
                    catch (DecoderFallbackException) { text = Encoding.Default.GetString(data); }
                }
                int idx = text.Length > 0 && text[0] == '\uFEFF' ? 1 : 0;
                var stack = new Stack<string>();
                while (idx < text.Length) {
                    string key = Token(text, ref idx);
                    if (key == null || key == "{") return;
                    if (key == "}") {
                        if (stack.Count == 0) return;
                        stack.Pop();
                        continue;
                    }
                    string value = Token(text, ref idx);
                    if (value == null || value == "}") return;
                    if (value == "{") {
                        if (stack.Count >= 32) return;
                        stack.Push(key);
                    } else pair(stack.Count == 0 ? "" : stack.Peek(), key, value);
                }
            } catch (Exception) { }
        }

        static string InstallName(string apps) {
            string name = null, app = null;
            ReadPairs(Path.Combine(apps, "appmanifest_" + Id + ".acf"), (section, key, value) => {
                if (section.Length != 0 && !Eq(section, "AppState")) return;
                if (Eq(key, "installdir")) name = value;
                if (Eq(key, "appid")) app = value;
            });
            if ((app != null && app != Id) || String.IsNullOrWhiteSpace(name) ||
                name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.TrimEnd('.', ' ') != name) return null;
            return name;
        }

        static string AppsFolder(string raw) {
            string folder = LocalPath(raw);
            if (folder == null || !Directory.Exists(folder)) return null;
            var d = new DirectoryInfo(folder);
            if (Eq(d.Name, "steamapps")) return folder;
            if (Eq(d.Name, Id)) d = d.Parent;
            if (d != null && Eq(d.Name, "content")) d = d.Parent;
            if (d != null && Eq(d.Name, "workshop") && d.Parent != null && Eq(d.Parent.Name, "steamapps"))
                return d.Parent.FullName;
            d = new DirectoryInfo(folder);
            if (Eq(d.Name, "bin")) d = d.Parent;
            if (d != null && d.Parent != null && Eq(d.Parent.Name, "common") && d.Parent.Parent != null &&
                Eq(d.Parent.Parent.Name, "steamapps")) {
                string apps = d.Parent.Parent.FullName;
                if (Eq(d.Name, DefaultInstall) || Eq(d.Name, InstallName(apps))) return apps;
            }
            string child = Path.Combine(folder, "steamapps");
            if (Directory.Exists(child) || File.Exists(Path.Combine(folder, "config", "libraryfolders.vdf"))) return child;
            return null;
        }

        // Only visit explicit roots and libraries named by Steam. No disk-wide or recursive folder scan.
        static List<string> Discover(IEnumerable<string> roots) {
            var list = new List<string>();
            var seen = new HashSet<string>(CI);
            Action<string> add = raw => {
                if (list.Count >= 256) return;
                string apps = AppsFolder(raw);
                if (apps != null && seen.Add(apps)) list.Add(apps);
            };
            foreach (string root in roots ?? Enumerable.Empty<string>()) add(root);
            Action<string, string, string> collect = (section, key, value) => {
                uint number;
                if ((Eq(key, "path") && UInt32.TryParse(section, out number)) ||
                    ((section.Length == 0 || Eq(section, "libraryfolders")) && UInt32.TryParse(key, out number)))
                    add(value);
            };
            for (int i = 0; i < list.Count; i++) {
                string apps = list[i];
                ReadPairs(Path.Combine(apps, "libraryfolders.vdf"), collect);
                ReadPairs(Path.Combine(Path.GetDirectoryName(apps), "config", "libraryfolders.vdf"), collect);
            }
            return list;
        }

        static string Workshop(string apps) { return Path.Combine(apps, "workshop", "content", Id); }
        static bool HasProject(string workshop) {
            try {
                foreach (var dir in Directory.EnumerateDirectories(workshop)) {
                    ulong id;
                    if (UInt64.TryParse(Path.GetFileName(dir), out id) && id > 0 &&
                        File.Exists(Path.Combine(dir, "project.json"))) return true;
                }
            } catch (Exception) { }
            return false;
        }
        static List<string> Rank(IEnumerable<string> apps) {
            return apps.Where(a => Directory.Exists(Workshop(a)))
                .OrderByDescending(a => HasProject(Workshop(a)))
                .ThenByDescending(a => File.Exists(Path.Combine(a, "workshop", "appworkshop_" + Id + ".acf")))
                .ThenByDescending(a => InstallName(a) != null)
                .Select(Workshop).Distinct(CI).ToList();
        }
        internal static List<string> FindLibraries() { return FindLibraries(MachineRoots()); }
        internal static List<string> FindLibraries(IEnumerable<string> roots) { return Rank(Discover(roots)); }

        internal static List<string> FindApis() { return FindApis(MachineRoots()); }
        internal static List<string> FindApis(IEnumerable<string> roots) {
            var result = new List<string>();
            foreach (string apps in Discover(roots).OrderByDescending(a => InstallName(a) != null)) {
                foreach (string folder in new[] { InstallName(apps), DefaultInstall }) {
                    if (folder == null) continue;
                    string file = Path.Combine(apps, "common", folder, @"bin\steam_api64.dll");
                    if (File.Exists(file) && !result.Contains(file, CI)) result.Add(file);
                }
            }
            return result;
        }

        internal static string ResolveSelection(string selected) {
            string path = LocalPath(selected);
            if (path == null || !Directory.Exists(path)) return null;
            if (Eq(Path.GetFileName(path), Id)) return path;
            var own = Discover(new[] { path });
            if (own.Count == 0) return null;
            string best = Rank(own).FirstOrDefault();
            if (best != null && HasProject(best)) return best;
            // A secondary library may have no libraryfolders.vdf of its own.
            // Consult the main client only if it recognizes this exact library.
            var system = Discover(MachineRoots());
            if (!system.Contains(own[0], CI)) return best;
            return Rank(own.Concat(system).Distinct(CI)).FirstOrDefault();
        }
    }
}
