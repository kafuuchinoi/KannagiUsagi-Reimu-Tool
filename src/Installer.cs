using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace ReimuTool
{
    public sealed class InstallState
    {
        public string Version { get; set; }
        public string ModelSha256 { get; set; }
        public bool HideSheath { get; set; }
        public bool MigratedLegacy { get; set; }
    }
    public sealed class BackupEntry
    {
        public string Path { get; set; }
        public bool Existed { get; set; }
        public string Sha256 { get; set; }
    }
    public sealed class Inspection
    {
        public bool Enabled;
        public bool Running;
        public bool Legacy;
        public string Message;
    }
    public sealed class Payload : IDisposable
    {
        readonly Dictionary<string, byte[]> files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        public Payload(Assembly assembly)
        {
            var json = new JavaScriptSerializer();
            Dictionary<string, string> manifest;
            using (var input = assembly.GetManifestResourceStream("payload-manifest.json"))
            {
                if (input == null) throw new InvalidDataException("程序缺少安装清单，请重新下载。");
                using (var reader = new StreamReader(input)) manifest = json.Deserialize<Dictionary<string,string>>(reader.ReadToEnd());
            }
            using (var input = assembly.GetManifestResourceStream("payload.zip"))
            {
                if (input == null) throw new InvalidDataException("程序缺少安装文件，请重新下载。");
                using (var archive = new ZipArchive(input, ZipArchiveMode.Read))
                    foreach (var entry in archive.Entries)
                    {
                        string key = entry.FullName;
                        if (!manifest.ContainsKey(key) || key.Contains("..") || key.StartsWith("/") || key.Contains("\\") || key.Contains(":"))
                            throw new InvalidDataException("安装包包含无效文件路径。");
                        if (entry.Length > 100 * 1024 * 1024) throw new InvalidDataException("安装文件大小异常。");
                        using (var stream = entry.Open()) using (var memory = new MemoryStream())
                        {
                            stream.CopyTo(memory);
                            byte[] data = memory.ToArray();
                            if (!String.Equals(Hash(data), manifest[key], StringComparison.OrdinalIgnoreCase))
                                throw new InvalidDataException("安装文件校验失败：" + key);
                            files.Add(key, data);
                        }
                    }
            }
            if (files.Count != manifest.Count) throw new InvalidDataException("安装包不完整。");
            foreach (string required in new [] {"runtime/UE4SS.dll", "runtime/dwmapi.dll", "mod/main.lua", "mod/attachments.lua", "model/reimu_full.vrm"})
                if (!files.ContainsKey(required)) throw new InvalidDataException("安装包缺少：" + required);
        }
        public byte[] Get(string path) { return files[path]; }
        public static string Hash(byte[] data)
        {
            using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(data)).Replace("-", "").ToLowerInvariant();
        }
        public void Dispose() { files.Clear(); }
    }

    public sealed class Installer
    {
        public const string Version = "1.0.0";
        public const string ModName = "ReimuSwapMod";
        public const string BinRelative = "Chanbara/Binaries/Win64";
        const string MarkerRelative = "Mods/ReimuSwapMod/.reimu-tool.json";
        readonly string root;
        readonly string bin;
        readonly Payload payload;
        readonly Func<bool> running;
        readonly Action<string> beforeWrite;
        readonly JavaScriptSerializer json = new JavaScriptSerializer();
        public string LastBackup { get; private set; }

        public Installer(string gameRoot, Payload payload, Func<bool> runningCheck = null, Action<string> writeProbe = null)
        {
            root = NormalizeGameRoot(gameRoot);
            bin = System.IO.Path.Combine(root, BinRelative.Replace('/', System.IO.Path.DirectorySeparatorChar));
            this.payload = payload;
            running = runningCheck ?? IsGameRunning;
            beforeWrite = writeProbe;
        }
        public static string NormalizeGameRoot(string input)
        {
            if (String.IsNullOrWhiteSpace(input)) throw new ArgumentException("请先选择游戏目录。");
            string p = System.IO.Path.GetFullPath(input.Trim().Trim('"')).TrimEnd('\\', '/');
            if (File.Exists(p)) p = System.IO.Path.GetDirectoryName(p);
            if (p.EndsWith("Chanbara\\Binaries\\Win64", StringComparison.OrdinalIgnoreCase))
                p = Directory.GetParent(Directory.GetParent(Directory.GetParent(p).FullName).FullName).FullName;
            if (!File.Exists(System.IO.Path.Combine(p, BinRelative.Replace('/', '\\'), "Chanbara-Win64-Shipping.exe")))
                throw new ArgumentException("这不是 Kannagi Usagi 的游戏目录，请选择包含 Chanbara 文件夹的游戏根目录。");
            return p;
        }
        public static bool IsGameRunning()
        {
            var processes = Process.GetProcessesByName("Chanbara-Win64-Shipping");
            bool found = processes.Length != 0;
            foreach (var process in processes) process.Dispose();
            return found;
        }
        public string SafePath(string relative)
        {
            if (String.IsNullOrEmpty(relative) || System.IO.Path.IsPathRooted(relative) || relative.Split('/', '\\').Any(x => x == ".."))
                throw new InvalidDataException("拒绝访问游戏目录外的文件。");
            string full = System.IO.Path.GetFullPath(System.IO.Path.Combine(bin, relative.Replace('/', '\\')));
            if (!full.StartsWith(bin + "\\", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("文件路径越界。");
            for (string current = full; current.Length > bin.Length; current = System.IO.Path.GetDirectoryName(current))
                if ((File.Exists(current) || Directory.Exists(current)) && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("目标包含链接目录或链接文件，请选择真实的游戏目录。");
            return full;
        }
        string Read(string relative)
        {
            string path = SafePath(relative);
            return File.Exists(path) ? File.ReadAllText(path, Encoding.UTF8) : "";
        }
        bool Legacy()
        {
            string path = SafePath("Mods/CharacterSwapMod/Scripts/main.lua");
            if (!File.Exists(path)) return false;
            string text = File.ReadAllText(path, Encoding.UTF8);
            return text.Contains("[ReimuSwap]") && text.Contains("reimu_full.vrm");
        }
        bool Owned()
        {
            string path = SafePath(MarkerRelative);
            if (!File.Exists(path)) return false;
            try { return json.Deserialize<InstallState>(File.ReadAllText(path)).Version != null; }
            catch { throw new InvalidDataException("现有工具记录损坏，请先从备份恢复后再试。"); }
        }
        public Inspection Inspect()
        {
            bool owned = Owned(), legacy = Legacy();
            string mods = Read("Mods/mods.txt");
            bool enabled = owned && (ModEnabled(mods, ModName) || File.Exists(SafePath("Mods/" + ModName + "/enabled.txt")));
            bool legacyEnabled = legacy && (ModEnabled(mods, "CharacterSwapMod") || File.Exists(SafePath("Mods/CharacterSwapMod/enabled.txt")));
            bool busy = running();
            return new Inspection {Enabled=enabled, Legacy=legacyEnabled, Running=busy,
                Message = enabled ? "灵梦替换已启用" : legacyEnabled ? "检测到当前灵梦替换，点击启用可交给工具管理" : "当前使用原角色"};
        }
        public string Enable(bool hideSheath, Action<string> log)
        {
            RequireStopped();
            using (var guard = Lock())
            {
                bool owned = Owned();
                if (!owned && Directory.Exists(SafePath("Mods/" + ModName)) && Directory.EnumerateFileSystemEntries(SafePath("Mods/" + ModName)).Any())
                    throw new IOException("同名 Mod 文件夹已存在，但不属于本工具。请先为该文件夹改名或移走后重试。");
                var changes = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
                foreach (string name in new [] {"UE4SS.dll", "dwmapi.dll"})
                {
                    string path = SafePath(name); byte[] data = payload.Get("runtime/" + name);
                    if (File.Exists(path))
                    {
                        if (Payload.Hash(File.ReadAllBytes(path)) != Payload.Hash(data))
                            throw new IOException("检测到其它版本的运行组件（" + name + "）。为保留现有设置，本工具没有覆盖它。需要使用随附的 UE4SS 3.0.1，或先处理现有版本。");
                    }
                    else changes[name] = data;
                }
                bool legacy = Legacy();
                string mods = SetMod(Read("Mods/mods.txt"), ModName, true);
                if (legacy) mods = SetMod(mods, "CharacterSwapMod", false);
                if (legacy && File.Exists(SafePath("Mods/CharacterSwapMod/enabled.txt")))
                    changes["Mods/CharacterSwapMod/enabled.txt"] = null;
                string settings = Read("UE4SS-settings.ini");
                settings = SetIni(settings, "Overrides", "ModsFolderPath", System.IO.Path.Combine(bin, "Mods"));
                if (!File.Exists(SafePath("UE4SS-settings.ini")))
                {
                    settings = SetIni(settings, "Debug", "ConsoleEnabled", "0");
                    settings = SetIni(settings, "Debug", "GuiConsoleEnabled", "0");
                }
                string modFolder = System.IO.Path.Combine(bin, "Mods", ModName).Replace('\\','/');
                string main = Encoding.UTF8.GetString(payload.Get("mod/main.lua"));
                if (!main.Contains("__MOD_DIRECTORY__")) throw new InvalidDataException("脚本模板无效。");
                main = main.Replace("__MOD_DIRECTORY__", LuaPath(modFolder));
                string attachments = Encoding.UTF8.GetString(payload.Get("mod/attachments.lua"));
                if (!attachments.Contains("__HIDE_SHEATH__")) throw new InvalidDataException("外观模板无效。");
                attachments = attachments.Replace("__HIDE_SHEATH__", hideSheath ? "true" : "false");
                changes["Mods/" + ModName + "/Scripts/main.lua"] = Utf8(main);
                changes["Mods/" + ModName + "/Scripts/attachments.lua"] = Utf8(attachments);
                changes["Mods/" + ModName + "/Model/reimu_full.vrm"] = payload.Get("model/reimu_full.vrm");
                changes[MarkerRelative] = Utf8(json.Serialize(new InstallState {Version=Version, ModelSha256=Payload.Hash(payload.Get("model/reimu_full.vrm")), HideSheath=hideSheath, MigratedLegacy=legacy}));
                changes["UE4SS-settings.ini"] = Utf8(settings);
                changes["Mods/mods.txt"] = Utf8(mods);
                log("正在备份并安装灵梦替换…");
                Commit(changes);
                log("启用完成。进入游戏自动替换；F6 启用灵梦，F9 临时切回原主角。");
                if (legacy) log("已接管原来的灵梦替换，避免两套替换同时运行。");
                return "灵梦已启用，可以启动游戏了。";
            }
        }
        public string Restore(Action<string> log)
        {
            RequireStopped();
            using (var guard = Lock())
            {
                bool owned = Owned(), legacy = Legacy();
                if (!owned && !legacy) return "当前已经是原角色。";
                string mods = Read("Mods/mods.txt");
                if (owned) mods = SetMod(mods, ModName, false);
                if (legacy) mods = SetMod(mods, "CharacterSwapMod", false);
                var changes=new Dictionary<string,byte[]> {{"Mods/mods.txt", Utf8(mods)}};
                if (owned && File.Exists(SafePath("Mods/" + ModName + "/enabled.txt"))) changes["Mods/" + ModName + "/enabled.txt"]=null;
                if (legacy && File.Exists(SafePath("Mods/CharacterSwapMod/enabled.txt"))) changes["Mods/CharacterSwapMod/enabled.txt"]=null;
                Commit(changes);
                log("已关闭灵梦替换，下次进入游戏使用原主角。");
                return "已恢复原角色。";
            }
        }
        void RequireStopped()
        {
            if (running()) throw new InvalidOperationException("请先退出游戏，再点击启用或恢复。");
        }
        FileStream Lock()
        {
            string path = SafePath("ReimuToolBackups/.lock");
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path));
            try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) { throw new IOException("另一个安装操作正在进行，请稍后重试。"); }
        }
        void Commit(Dictionary<string,byte[]> changes)
        {
            RequireStopped();
            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N").Substring(0,8);
            string backup = SafePath("ReimuToolBackups/" + stamp);
            Directory.CreateDirectory(backup);
            var entries = new List<BackupEntry>();
            foreach (var change in changes)
            {
                string target = SafePath(change.Key);
                bool existed = File.Exists(target);
                var entry = new BackupEntry {Path=change.Key, Existed=existed};
                if (existed)
                {
                    byte[] bytes = File.ReadAllBytes(target); entry.Sha256 = Payload.Hash(bytes);
                    string copy = SafePath("ReimuToolBackups/" + stamp + "/files/" + change.Key);
                    Directory.CreateDirectory(System.IO.Path.GetDirectoryName(copy)); File.WriteAllBytes(copy, bytes);
                }
                entries.Add(entry);
            }
            File.WriteAllText(System.IO.Path.Combine(backup, "backup.json"), json.Serialize(entries), new UTF8Encoding(false));
            LastBackup = backup;
            var written = new List<string>();
            try
            {
                foreach (var change in changes)
                {
                    RequireStopped();
                    if (beforeWrite != null) beforeWrite(change.Key);
                    if (change.Value == null)
                    {
                        // UE4SS also loads enabled.txt even when mods.txt says 0.
                        // Quarantine that marker inside the transaction backup.
                        string destination=SafePath("ReimuToolBackups/" + stamp + "/disabled/" + change.Key);
                        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(destination));
                        if (File.Exists(SafePath(change.Key))) File.Move(SafePath(change.Key),destination);
                    }
                    else AtomicWrite(SafePath(change.Key), change.Value);
                    written.Add(change.Key);
                }
            }
            catch (Exception original)
            {
                var failures = new List<string>();
                foreach (string key in written.AsEnumerable().Reverse())
                {
                    try
                    {
                        var entry = entries.First(x => x.Path == key);
                        string target = SafePath(key);
                        if (entry.Existed) AtomicWrite(target, File.ReadAllBytes(SafePath("ReimuToolBackups/" + stamp + "/files/" + key)));
                        else if (File.Exists(target)) File.Delete(target);
                    }
                    catch { failures.Add(key); }
                }
                if (failures.Count > 0) throw new IOException("安装失败，部分文件需要从以下备份恢复：" + backup + "\r\n" + String.Join("、", failures), original);
                foreach (string folder in new[]{"Mods/ReimuSwapMod/Scripts", "Mods/ReimuSwapMod/Model", "Mods/ReimuSwapMod"})
                {
                    string path=SafePath(folder);
                    if (Directory.Exists(path) && !Directory.EnumerateFileSystemEntries(path).Any()) Directory.Delete(path,false);
                }
                throw new IOException("操作未完成，已还原本次写入。备份保存在：" + backup + "\r\n" + original.Message, original);
            }
        }
        static void AtomicWrite(string path, byte[] bytes)
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path));
            string temp = path + ".reimu-" + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllBytes(temp, bytes);
                if (File.Exists(path)) File.Replace(temp, path, null); else File.Move(temp, path);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
        static byte[] Utf8(string text) { return new UTF8Encoding(false).GetBytes(text); }
        static string LuaPath(string value)
        {
            if (value.Any(c => c < 32)) throw new ArgumentException("游戏目录包含无效字符。");
            return value.Replace("\\", "/").Replace("'", "\\'");
        }
        public static bool ModEnabled(string text, string mod)
        {
            return Regex.IsMatch(text, @"(?mi)^\s*" + Regex.Escape(mod) + @"\s*:\s*1\s*(?:;.*)?$");
        }
        public static string SetMod(string text, string mod, bool enabled)
        {
            var lines = Split(text); bool replaced=false; var output=new List<string>();
            string pattern=@"^\s*" + Regex.Escape(mod) + @"\s*:";
            foreach (string line in lines)
                if (Regex.IsMatch(line, pattern, RegexOptions.IgnoreCase))
                { if (!replaced) output.Add(mod + " : " + (enabled ? "1" : "0")); replaced=true; }
                else output.Add(line);
            if (!replaced) output.Add(mod + " : " + (enabled ? "1" : "0"));
            return String.Join("\r\n", output) + "\r\n";
        }
        public static string SetIni(string text, string section, string key, string value)
        {
            var lines=Split(text); var output=new List<string>(); bool inside=false, foundSection=false, written=false;
            foreach (string line in lines)
            {
                var match=Regex.Match(line, @"^\s*\[([^\]]+)\]\s*(?:;.*)?$");
                if (match.Success)
                {
                    if (inside && !written) {output.Add(key + " = " + value); written=true;}
                    inside=String.Equals(match.Groups[1].Value, section, StringComparison.OrdinalIgnoreCase);
                    if (inside) foundSection=true;
                    output.Add(line); continue;
                }
                if (inside && Regex.IsMatch(line, @"^\s*" + Regex.Escape(key) + @"\s*=", RegexOptions.IgnoreCase))
                { if (!written) {output.Add(key + " = " + value); written=true;} }
                else output.Add(line);
            }
            if (!written)
            {
                if (!foundSection) {if (output.Count>0) output.Add("");output.Add("["+section+"]");}
                output.Add(key + " = " + value);
            }
            return String.Join("\r\n",output)+"\r\n";
        }
        static List<string> Split(string text)
        {
            var lines=Regex.Split(text ?? "", "\r\n|\n|\r").ToList();
            while (lines.Count>0 && lines[lines.Count-1]=="") lines.RemoveAt(lines.Count-1);
            return lines;
        }
        public static IEnumerable<string> DetectGames()
        {
            var steamRoots=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string key in new [] {@"HKEY_CURRENT_USER\Software\Valve\Steam", @"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam"})
                foreach (string name in new [] {"SteamPath","InstallPath"})
                {
                    var value=Registry.GetValue(key,name,null) as string;
                    if (!String.IsNullOrEmpty(value)) steamRoots.Add(value);
                }
            var libraries=new HashSet<string>(steamRoots,StringComparer.OrdinalIgnoreCase);
            foreach (string steam in steamRoots)
            {
                string file=System.IO.Path.Combine(steam,"steamapps","libraryfolders.vdf");
                if (File.Exists(file)) foreach (Match m in Regex.Matches(File.ReadAllText(file), "\"path\"\\s*\"([^\"]+)\""))
                    libraries.Add(m.Groups[1].Value.Replace("\\\\","\\"));
            }
            foreach (var drive in DriveInfo.GetDrives())
                if (drive.IsReady && drive.DriveType==DriveType.Fixed) libraries.Add(System.IO.Path.Combine(drive.RootDirectory.FullName,"SteamLibrary"));
            var found=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string library in libraries)
            {
                string installDir="KannagiUsagi", manifest=System.IO.Path.Combine(library,"steamapps","appmanifest_2551500.acf");
                if (File.Exists(manifest))
                {var m=Regex.Match(File.ReadAllText(manifest), "\"installdir\"\\s*\"([^\"]+)\"");if(m.Success)installDir=m.Groups[1].Value;}
                string path=System.IO.Path.Combine(library,"steamapps","common",installDir);
                if (File.Exists(System.IO.Path.Combine(path,BinRelative.Replace('/','\\'),"Chanbara-Win64-Shipping.exe"))) found.Add(System.IO.Path.GetFullPath(path));
            }
            return found;
        }
    }
}
