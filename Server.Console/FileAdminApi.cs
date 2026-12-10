using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Server.MirEnvir;

namespace Server.ConsoleHost
{
    /// <summary>
    /// Web editor for the text files under Envir/: drop lists, quest text, recipes, NPC and system scripts,
    /// routes and name lists. Saves keep a timestamped backup and the file's original encoding (BOM) and
    /// line endings. Drop and recipe files are checked against the item database before saving.
    /// </summary>
    internal static class FileAdminApi
    {
        private const long MaxFileBytes = 2 * 1024 * 1024;
        private static readonly object FileLock = new();

        private sealed record RootDef(string Key, string Label, Func<string> Path, string Reload, string[] Extensions = null)
        {
            public string[] AllowedExtensions => Extensions ?? new[] { ".txt" };
        }

        private static readonly RootDef[] Roots =
        {
            new("drops", "掉落", () => Settings.DropPath, "drops"),
            new("quests", "任务文本", () => Settings.QuestPath, null),
            new("recipes", "配方", () => Settings.RecipePath, null),
            new("npcs", "NPC 脚本", () => Settings.NPCPath, "npcs"),
            new("system", "系统脚本", () => System.IO.Path.Combine(Settings.EnvirPath, "SystemScripts"), "npcs"),
            new("routes", "巡逻路线", () => Settings.RoutePath, null),
            new("namelists", "名单", () => Settings.NameListPath, null),
            new("configs", "系统设置 (Configs)", () => Settings.ConfigPath, "settings", new[] { ".ini", ".txt" }),
        };

        private static readonly string BackupRoot = Path.Combine(".", "Back Up", "Files");

        public static void Map(WebApplication app)
        {
            app.MapGet("/api/files", () => Results.Ok(Roots.Select(r => new { key = r.Key, label = r.Label, reload = r.Reload, extensions = r.AllowedExtensions })));

            app.MapGet("/api/files/{root}", (string root, string q) =>
            {
                var def = Find(root);
                if (def == null) return Results.NotFound();
                string dir = Path.GetFullPath(def.Path());
                if (!Directory.Exists(dir)) return Results.Ok(Array.Empty<object>());

                var files = Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)
                    .Where(f => def.AllowedExtensions.Contains(Path.GetExtension(f).ToLowerInvariant()))
                    .Select(f => new FileInfo(f))
                    .Select(f => new
                    {
                        path = Path.GetRelativePath(dir, f.FullName).Replace('\\', '/'),
                        size = f.Length,
                        modified = f.LastWriteTimeUtc,
                    });
                if (!string.IsNullOrWhiteSpace(q))
                    files = files.Where(f => f.path.Contains(q.Trim(), StringComparison.OrdinalIgnoreCase));

                return Results.Ok(files.OrderBy(f => f.path, StringComparer.OrdinalIgnoreCase).Take(5000).ToArray());
            });

            app.MapGet("/api/files/{root}/content", (string root, string path) =>
            {
                if (!TryResolve(root, path, out var def, out string full, out string error)) return Results.BadRequest(new { error });
                if (!File.Exists(full)) return Results.NotFound();
                var info = new FileInfo(full);
                if (info.Length > MaxFileBytes) return Results.BadRequest(new { error = "文件太大，不能在网页上编辑" });

                return Results.Ok(new
                {
                    path,
                    content = File.ReadAllText(full).Replace("\r\n", "\n"),
                    modified = info.LastWriteTimeUtc,
                    issues = Validate(def, path, File.ReadAllText(full)),
                });
            });

            app.MapPost("/api/files/{root}/validate", (string root, string path, FileSave body) =>
            {
                if (!TryResolve(root, path, out var def, out _, out string error)) return Results.BadRequest(new { error });
                return Results.Ok(Validate(def, path, body?.Content ?? string.Empty));
            });

            app.MapPut("/api/files/{root}/content", (string root, string path, FileSave body) =>
            {
                if (!TryResolve(root, path, out var def, out string full, out string error)) return Results.BadRequest(new { error });
                if (body?.Content == null) return Results.BadRequest(new { error = "没有内容" });
                if (Encoding.UTF8.GetByteCount(body.Content) > MaxFileBytes) return Results.BadRequest(new { error = "内容太大" });

                var issues = Validate(def, path, body.Content);
                if (issues.Any(i => i.Level == "error") && body.Force != true)
                    return Results.UnprocessableEntity(new { error = "内容有错误，确认后可强制保存", issues });

                lock (FileLock)
                {
                    bool exists = File.Exists(full);
                    if (exists && body.Modified.HasValue &&
                        Math.Abs((File.GetLastWriteTimeUtc(full) - body.Modified.Value).TotalSeconds) > 1)
                        return Results.Conflict(new { error = "文件在你打开之后被修改过，请重新打开后再编辑" });
                    if (!exists && body.Create != true) return Results.NotFound();

                    // Keep the original BOM and line endings so the file still diffs cleanly.
                    bool bom = false, crlf = OperatingSystem.IsWindows();
                    if (exists)
                    {
                        byte[] old = File.ReadAllBytes(full);
                        bom = old.Length >= 3 && old[0] == 0xEF && old[1] == 0xBB && old[2] == 0xBF;
                        crlf = Encoding.UTF8.GetString(old).Contains("\r\n");
                        Backup(def, path, full);
                    }

                    string text = body.Content.Replace("\r\n", "\n");
                    if (crlf) text = text.Replace("\n", "\r\n");

                    Directory.CreateDirectory(Path.GetDirectoryName(full));
                    string tmp = full + ".tmp";
                    File.WriteAllText(tmp, text, new UTF8Encoding(bom));
                    File.Move(tmp, full, overwrite: true);
                    MessageQueue.Instance.Enqueue($"网页管理端：已保存 {def.Label} {path}");
                    if (def.Reload == "settings") WorldControl.ConfigsChangedOnDisk = true;

                    return Results.Ok(new { modified = File.GetLastWriteTimeUtc(full), issues });
                }
            });

            app.MapPost("/api/reload/{what}", (string what) =>
            {
                switch (what)
                {
                    case "drops": Envir.Main.ReloadDrops(); return Results.Ok();
                    case "npcs": Envir.Main.ReloadNPCs(); return Results.Ok();
                    case "linemessages": Envir.Main.ReloadLineMessages(); return Results.Ok();
                    case "settings":
                        bool done = WorldControl.TryRestart("重新加载系统设置", () =>
                        {
                            Settings.ReloadFromDisk();
                            WorldControl.ConfigsChangedOnDisk = false;
                        });
                        return done ? Results.Ok() : Results.Conflict(new { error = "正在重启游戏世界，请稍候" });
                    default: return Results.NotFound();
                }
            });
        }

        private static RootDef Find(string key) => Roots.FirstOrDefault(r => r.Key == key);

        /// <summary>Maps a relative path to a file inside the root; rejects anything that escapes it.</summary>
        private static bool TryResolve(string root, string path, out RootDef def, out string full, out string error)
        {
            def = Find(root);
            full = null;
            error = null;
            if (def == null) { error = "未知目录"; return false; }
            if (string.IsNullOrWhiteSpace(path) || path.Length > 260) { error = "文件路径无效"; return false; }
            if (!def.AllowedExtensions.Contains(Path.GetExtension(path).ToLowerInvariant()))
            { error = $"只能编辑 {string.Join("、", def.AllowedExtensions)} 文件"; return false; }

            string baseDir = Path.GetFullPath(def.Path());
            string candidate = Path.GetFullPath(Path.Combine(baseDir, path.Replace('\\', '/')));
            if (!candidate.StartsWith(baseDir.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            { error = "文件路径无效"; return false; }

            full = PathHelper.Resolve(candidate);
            return true;
        }

        private static void Backup(RootDef def, string path, string full)
        {
            string target = Path.Combine(BackupRoot, def.Key, path.Replace('\\', '/') + "." + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
            Directory.CreateDirectory(Path.GetDirectoryName(target));
            File.Copy(full, target, overwrite: true);
        }

        // ---------------------------------------------------------------- validation

        internal sealed record Issue(int Line, string Level, string Message);

        private static readonly Regex ChanceRegex = new(@"^\d+/\d+$", RegexOptions.Compiled);
        private static readonly Regex InsertRegex = new(@"^#INSERT\s*\[(.*?)\]", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static List<Issue> Validate(RootDef def, string path, string content)
        {
            var issues = new List<Issue>();
            string[] lines = content.Replace("\r\n", "\n").Split('\n');

            if (def.Key == "drops") ValidateDrops(lines, issues);
            else if (def.Key == "recipes") ValidateRecipe(path, lines, issues);
            else if (path.EndsWith(".ini", StringComparison.OrdinalIgnoreCase)) ValidateIni(lines, issues);

            return issues;
        }

        private static bool ItemExists(string name) => Envir.Edit.GetItemInfo(name) != null;

        /// <summary>Mirrors DropInfo.Load / DropInfo.FromLine in MonsterInfo.cs.</summary>
        private static void ValidateDrops(string[] lines, List<Issue> issues)
        {
            int depth = 0;
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].Trim();
                int n = i + 1;
                if (line.Length == 0 || line.StartsWith(";")) continue;

                if (line == "{") { depth++; continue; }
                if (line == "}")
                {
                    if (depth == 0) issues.Add(new(n, "error", "多余的 }"));
                    else depth--;
                    continue;
                }

                var insert = InsertRegex.Match(line);
                if (insert.Success)
                {
                    string target = PathHelper.Resolve(Path.Combine(Settings.DropPath, insert.Groups[1].Value));
                    if (!File.Exists(target)) issues.Add(new(n, "error", $"#INSERT 的文件不存在：{insert.Groups[1].Value}"));
                    continue;
                }

                string[] parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2) { issues.Add(new(n, "error", "格式应为：几率 物品名，例如 1/100 木剑")); continue; }
                if (!ChanceRegex.IsMatch(parts[0])) { issues.Add(new(n, "error", $"几率格式不正确：{parts[0]}，应为 1/100 这样的写法")); continue; }

                if (parts[1].Equals("Gold", StringComparison.OrdinalIgnoreCase))
                {
                    if (parts.Length < 3 || !uint.TryParse(parts[2], out uint gold) || gold == 0)
                        issues.Add(new(n, "error", "金币数量必须是大于 0 的整数"));
                }
                else if (parts[1].StartsWith("GROUP", StringComparison.OrdinalIgnoreCase))
                {
                    if (i + 1 >= lines.Length || lines[i + 1].Trim() != "{")
                        issues.Add(new(n, "warning", "GROUP 后面应该紧跟一行 {"));
                }
                else if (!ItemExists(parts[1]))
                {
                    issues.Add(new(n, "error", $"物品不存在：{parts[1]}（服务端加载时会跳过这一行）"));
                }
                else if (parts.Length > 2 && !parts[2].Equals("Q", StringComparison.OrdinalIgnoreCase))
                {
                    issues.Add(new(n, "warning", $"未知的附加参数：{parts[2]}（只支持 Q 表示需要任务）"));
                }
            }
            if (depth > 0) issues.Add(new(lines.Length, "error", "缺少 }"));
        }

        /// <summary>Mirrors RecipeInfo: file name is the crafted item; [ingredients]/[tools] lines are "item count".</summary>
        private static void ValidateRecipe(string path, string[] lines, List<Issue> issues)
        {
            string itemName = Path.GetFileNameWithoutExtension(path);
            if (!ItemExists(itemName)) issues.Add(new(1, "error", $"文件名对应的物品不存在：{itemName}"));

            string mode = "ingredients";
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                int n = i + 1;
                if (string.IsNullOrEmpty(line)) continue;
                if (line.StartsWith("["))
                {
                    if (!line.TrimEnd().EndsWith("]")) issues.Add(new(n, "error", "段名格式应为 [名称]"));
                    mode = line.Trim().Trim('[', ']').ToLowerInvariant();
                    continue;
                }

                string[] data = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (mode is "ingredients" or "tools")
                {
                    if (data.Length == 0) continue;
                    if (!ItemExists(data[0])) issues.Add(new(n, "error", $"物品不存在：{data[0]}"));
                    if (data.Length > 1 && !ushort.TryParse(data[1], out _)) issues.Add(new(n, "error", $"数量必须是 0-65535 的整数：{data[1]}"));
                }
                else if (mode == "recipe" && data.Length >= 2)
                {
                    string key = data[0].ToLowerInvariant();
                    if (key == "chance" && (!byte.TryParse(data[1], out byte c) || c > 100))
                        issues.Add(new(n, "error", "chance 必须是 0-100 的整数"));
                    else if (key == "amount" && !ushort.TryParse(data[1], out _))
                        issues.Add(new(n, "error", "amount 必须是 0-65535 的整数"));
                }
            }
        }

        /// <summary>Matches what InIReader understands: [Section] headers and Key=Value lines.</summary>
        private static void ValidateIni(string[] lines, List<Issue> issues)
        {
            bool inSection = false;
            var seen = new HashSet<string>();
            string section = null;
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                int n = i + 1;
                if (line.Trim().Length == 0 || line.StartsWith(";") || line.StartsWith("#")) continue;

                if (line.StartsWith("[") && line.EndsWith("]"))
                {
                    section = line;
                    inSection = true;
                    if (!seen.Add("S" + line)) issues.Add(new(n, "warning", $"重复的段 {line}，服务端只读第一个"));
                    continue;
                }
                if (line.TrimStart().StartsWith("[")) { issues.Add(new(n, "error", "段名前后不能有空格，格式应为 [名称]")); continue; }
                if (!line.Contains('=')) { issues.Add(new(n, "error", "格式应为 键=值")); continue; }
                if (!inSection) issues.Add(new(n, "warning", "这一行不在任何 [段] 下面，不会被读取"));

                string key = line.Split('=')[0];
                if (key != key.Trim()) issues.Add(new(n, "error", "等号左边不能有空格，服务端按原样匹配键名"));
                if (!seen.Add(section + "|" + key)) issues.Add(new(n, "warning", $"重复的键 {key}，服务端只读第一个"));
            }
        }

        private sealed record FileSave(string Content, DateTime? Modified, bool? Force, bool? Create);
    }
}
