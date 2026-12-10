using System.Drawing;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Server.MirDatabase;
using Server.MirEnvir;

namespace Server.ConsoleHost
{
    /// <summary>
    /// Web replacement for the simple WinForms database editors (items, monsters, NPCs, magic, maps)
    /// and the account editor.
    ///
    /// Database records are edited on <see cref="Envir.Edit"/>, like the WinForms editors. Because the
    /// running world (<see cref="Envir.Main"/>) periodically writes its own copy to Server.MirDB, edits
    /// are applied with a single "apply" call: stop the world, save the edit copy, start the world again.
    /// Accounts are edited live on <see cref="Envir.Main"/>, like the WinForms account editor.
    /// </summary>
    internal static class DbAdminApi
    {
        private const int MaxStringLength = 2000;
        private static readonly object DbLock = new();
        private static bool _dirty;
        private static int _applying;

        private sealed record TableDef(string Key, string Label, Type Type, Func<System.Collections.IList> List,
            Func<object> Create, string[] Columns);

        private static readonly TableDef[] Tables =
        {
            new("items", "物品", typeof(ItemInfo), () => Envir.Edit.ItemInfoList,
                () => { Envir.Edit.CreateItemInfo(); return Envir.Edit.ItemInfoList[^1]; },
                new[] { "Index", "Name", "Type", "Grade", "RequiredAmount", "Price" }),
            new("monsters", "怪物", typeof(MonsterInfo), () => Envir.Edit.MonsterInfoList,
                () => { Envir.Edit.CreateMonsterInfo(); return Envir.Edit.MonsterInfoList[^1]; },
                new[] { "Index", "Name", "Level", "AI", "Experience" }),
            new("npcs", "NPC", typeof(NPCInfo), () => Envir.Edit.NPCInfoList,
                () => { Envir.Edit.CreateNPCInfo(); return Envir.Edit.NPCInfoList[^1]; },
                new[] { "Index", "Name", "FileName", "MapIndex", "Location" }),
            new("magics", "魔法", typeof(MagicInfo), () => Envir.Edit.MagicInfoList,
                null,
                new[] { "Spell", "Name", "Level1", "BaseCost" }),
            new("maps", "地图", typeof(MapInfo), () => Envir.Edit.MapInfoList,
                () => { Envir.Edit.CreateMapInfo(); return Envir.Edit.MapInfoList[^1]; },
                new[] { "Index", "FileName", "Title", "MiniMap", "Light" }),
        };

        public static void Map(WebApplication app)
        {
            MapDatabase(app);
            MapAccounts(app);
        }

        // ---------------------------------------------------------------- database tables

        private static void MapDatabase(WebApplication app)
        {
            app.MapGet("/api/db/types", () =>
            {
                lock (DbLock)
                {
                    return Results.Ok(new
                    {
                        dirty = _dirty,
                        types = Tables.Select(t => new
                        {
                            key = t.Key, label = t.Label, count = t.List().Count, canCreate = t.Create != null,
                            columns = t.Columns,
                        }),
                    });
                }
            });

            app.MapGet("/api/db/labels", () => Results.Ok(LoadEnumLabels()));

            app.MapGet("/api/db/{type}/schema", (string type) =>
            {
                var table = Find(type);
                return table == null ? Results.NotFound() : Results.Ok(Fields(table.Type).Select(DescribeField));
            });

            app.MapGet("/api/db/{type}", (string type, string q, int? page, int? size) =>
            {
                var table = Find(type);
                if (table == null) return Results.NotFound();

                int pageSize = Math.Clamp(size ?? 50, 1, 500);
                int pageNo = Math.Max(page ?? 1, 1);
                var fields = table.Columns.Select(c => table.Type.GetField(c)).ToArray();
                var nameField = table.Type.GetField(table.Type == typeof(MapInfo) ? "Title" : "Name");

                lock (DbLock)
                {
                    var rows = table.List().Cast<object>().Select((record, position) => (record, position));
                    if (!string.IsNullOrWhiteSpace(q))
                    {
                        string term = q.Trim();
                        rows = rows.Where(r =>
                            (nameField?.GetValue(r.record) as string)?.Contains(term, StringComparison.OrdinalIgnoreCase) == true ||
                            Key(r.record, r.position).ToString() == term ||
                            (table.Type == typeof(MapInfo) && ((MapInfo)r.record).FileName.Contains(term, StringComparison.OrdinalIgnoreCase)));
                    }

                    var list = rows.ToList();
                    return Results.Ok(new
                    {
                        total = list.Count,
                        page = pageNo,
                        size = pageSize,
                        rows = list.Skip((pageNo - 1) * pageSize).Take(pageSize).Select(r => new
                        {
                            key = Key(r.record, r.position),
                            values = fields.ToDictionary(f => f.Name, f => ToJson(f.GetValue(r.record))),
                        }),
                    });
                }
            });

            app.MapGet("/api/db/{type}/{key:int}", (string type, int key) =>
            {
                var table = Find(type);
                if (table == null) return Results.NotFound();

                lock (DbLock)
                {
                    var record = FindRecord(table, key);
                    return record == null ? Results.NotFound() : Results.Ok(Values(table.Type, record));
                }
            });

            app.MapPut("/api/db/{type}/{key:int}", (string type, int key, Dictionary<string, JsonElement> body) =>
            {
                var table = Find(type);
                if (table == null) return Results.NotFound();
                if (body == null || body.Count == 0) return Results.BadRequest(new { error = "没有要修改的字段" });

                lock (DbLock)
                {
                    var record = FindRecord(table, key);
                    if (record == null) return Results.NotFound();

                    var fields = Fields(table.Type).ToDictionary(f => f.Name);
                    var pending = new List<(FieldInfo Field, object Value)>();

                    // Validate everything first so a bad field does not leave a half-updated record.
                    foreach (var (name, json) in body)
                    {
                        if (!fields.TryGetValue(name, out var field) || IsReadOnly(field))
                            return Results.BadRequest(new { error = $"字段 {name} 不能修改" });

                        if (!TryConvert(field.FieldType, json, out object value, out string error))
                            return Results.BadRequest(new { error = $"字段 {name}：{error}" });

                        pending.Add((field, value));
                    }

                    foreach (var (field, value) in pending)
                    {
                        if (field.FieldType == typeof(Stats))
                        {
                            var stats = (Stats)field.GetValue(record) ?? new Stats();
                            stats.Clear();
                            foreach (var pair in ((Stats)value).Values) stats[pair.Key] = pair.Value;
                            field.SetValue(record, stats);
                        }
                        else
                        {
                            field.SetValue(record, value);
                        }
                    }

                    _dirty = true;
                    return Results.Ok(Values(table.Type, record));
                }
            });

            app.MapPost("/api/db/{type}", (string type) =>
            {
                var table = Find(type);
                if (table == null) return Results.NotFound();
                if (table.Create == null) return Results.BadRequest(new { error = "该类型不支持新增" });

                lock (DbLock)
                {
                    var record = table.Create();
                    _dirty = true;
                    return Results.Ok(new { key = Key(record, table.List().Count - 1) });
                }
            });

            // Stop the world, write the edit copy to Server.MirDB, start the world again.
            app.MapPost("/api/db/apply", () =>
            {
                if (Interlocked.Exchange(ref _applying, 1) == 1)
                    return Results.Conflict(new { error = "正在应用修改，请稍候" });

                try
                {
                    lock (DbLock)
                    {
                        MessageQueue.Instance.Enqueue("网页管理端：正在保存数据库并重启游戏世界…");
                        Envir.Main.Stop();
                        Envir.Edit.SaveDB();
                        _dirty = false;
                        Envir.Main.Start();
                    }
                    return Results.Ok();
                }
                finally
                {
                    Interlocked.Exchange(ref _applying, 0);
                }
            });

            // Throw away unapplied edits by reloading the edit copy from Server.MirDB.
            app.MapPost("/api/db/discard", () =>
            {
                lock (DbLock)
                {
                    if (!Envir.Edit.LoadDB()) return Results.Problem("重新加载数据库失败");
                    _dirty = false;
                    return Results.Ok();
                }
            });
        }

        private static TableDef Find(string key) => Tables.FirstOrDefault(t => t.Key == key);

        /// <summary>MagicInfo has no Index; it is identified by its Spell value.</summary>
        private static int Key(object record, int position) => record switch
        {
            MagicInfo magic => (int)magic.Spell,
            _ => (int)record.GetType().GetField("Index").GetValue(record),
        };

        private static object FindRecord(TableDef table, int key)
        {
            var list = table.List();
            for (int i = 0; i < list.Count; i++)
                if (Key(list[i], i) == key) return list[i];
            return null;
        }

        private static IEnumerable<FieldInfo> Fields(Type type) =>
            type.GetFields(BindingFlags.Public | BindingFlags.Instance)
                .Where(f => !f.IsInitOnly && IsSupported(f.FieldType))
                .OrderBy(f => f.MetadataToken);

        private static bool IsSupported(Type t) =>
            t == typeof(string) || t == typeof(bool) || t.IsEnum || t == typeof(Stats) || t == typeof(Point) ||
            t == typeof(Color) || t == typeof(byte) || t == typeof(sbyte) || t == typeof(short) ||
            t == typeof(ushort) || t == typeof(int) || t == typeof(uint) || t == typeof(long) ||
            t == typeof(ulong) || t == typeof(float) || t == typeof(double);

        private static bool IsReadOnly(FieldInfo f) => f.Name == "Index";

        private static object DescribeField(FieldInfo f)
        {
            var t = f.FieldType;
            string kind = t == typeof(string) ? "string"
                : t == typeof(bool) ? "bool"
                : t.IsEnum ? "enum"
                : t == typeof(Stats) ? "stats"
                : t == typeof(Point) ? "point"
                : t == typeof(Color) ? "color"
                : t == typeof(float) || t == typeof(double) ? "float"
                : "int";

            object range = null;
            if (kind == "int")
            {
                range = new
                {
                    min = Convert.ToDecimal(t.GetField("MinValue").GetValue(null)),
                    max = Convert.ToDecimal(t.GetField("MaxValue").GetValue(null)),
                };
            }

            object enumValues = null;
            if (t.IsEnum)
                enumValues = EnumValues(t);
            else if (t == typeof(Stats))
                enumValues = EnumValues(typeof(Stat));

            return new
            {
                name = f.Name,
                kind,
                enumType = t.IsEnum ? t.Name : t == typeof(Stats) ? nameof(Stat) : null,
                flags = t.IsEnum && t.IsDefined(typeof(FlagsAttribute), false),
                enumValues,
                range,
                readOnly = IsReadOnly(f),
            };
        }

        private static object EnumValues(Type enumType) =>
            // Group by value and use ToString() so aliased names match what records serialize to.
            Enum.GetValues(enumType).Cast<object>()
                .GroupBy(Convert.ToInt64)
                .Select(g => new { name = g.First().ToString(), value = g.Key })
                .ToArray();

        private static Dictionary<string, object> Values(Type type, object record) =>
            Fields(type).ToDictionary(f => f.Name, f => ToJson(f.GetValue(record)));

        private static object ToJson(object value) => value switch
        {
            null => null,
            Stats stats => stats.Values.ToDictionary(p => p.Key.ToString(), p => p.Value),
            Point p => new { x = p.X, y = p.Y },
            Color c => $"#{c.A:X2}{c.R:X2}{c.G:X2}{c.B:X2}",
            Enum e => e.ToString(),
            _ => value,
        };

        private static bool TryConvert(Type t, JsonElement json, out object value, out string error)
        {
            value = null;
            error = null;
            try
            {
                if (t == typeof(string))
                {
                    if (json.ValueKind != JsonValueKind.String) { error = "需要文本"; return false; }
                    string s = json.GetString();
                    if (s.Length > MaxStringLength) { error = $"不能超过 {MaxStringLength} 个字符"; return false; }
                    value = s;
                }
                else if (t == typeof(bool))
                {
                    if (json.ValueKind != JsonValueKind.True && json.ValueKind != JsonValueKind.False) { error = "需要 true/false"; return false; }
                    value = json.GetBoolean();
                }
                else if (t.IsEnum)
                {
                    value = ParseEnum(t, json, out error);
                    if (value == null) return false;
                }
                else if (t == typeof(Point))
                {
                    value = new Point(json.GetProperty("x").GetInt32(), json.GetProperty("y").GetInt32());
                }
                else if (t == typeof(Color))
                {
                    string hex = json.GetString()?.TrimStart('#') ?? string.Empty;
                    if (hex.Length == 6) hex = "FF" + hex;
                    if (hex.Length != 8 || !uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint argb))
                    { error = "颜色格式应为 #RRGGBB 或 #AARRGGBB"; return false; }
                    value = Color.FromArgb(unchecked((int)argb));
                }
                else if (t == typeof(Stats))
                {
                    if (json.ValueKind != JsonValueKind.Object) { error = "需要属性表"; return false; }
                    var stats = new Stats();
                    foreach (var prop in json.EnumerateObject())
                    {
                        if (!Enum.TryParse(prop.Name, out Stat stat) || !Enum.IsDefined(stat)) { error = $"未知属性 {prop.Name}"; return false; }
                        stats[stat] = prop.Value.GetInt32();
                    }
                    value = stats;
                }
                else if (t == typeof(float) || t == typeof(double))
                {
                    double d = json.GetDouble();
                    if (double.IsNaN(d) || double.IsInfinity(d)) { error = "数值无效"; return false; }
                    value = Convert.ChangeType(d, t, CultureInfo.InvariantCulture);
                }
                else
                {
                    if (json.ValueKind != JsonValueKind.Number || !json.TryGetDecimal(out decimal d) || d != Math.Truncate(d))
                    { error = "需要整数"; return false; }
                    decimal min = Convert.ToDecimal(t.GetField("MinValue").GetValue(null));
                    decimal max = Convert.ToDecimal(t.GetField("MaxValue").GetValue(null));
                    if (d < min || d > max) { error = $"取值范围 {min} ~ {max}"; return false; }
                    value = Convert.ChangeType(d, t, CultureInfo.InvariantCulture);
                }
                return true;
            }
            catch (Exception ex) when (ex is InvalidOperationException or KeyNotFoundException or FormatException or OverflowException)
            {
                error = "格式不正确";
                return false;
            }
        }

        private static object ParseEnum(Type t, JsonElement json, out string error)
        {
            error = null;
            object result = null;
            if (json.ValueKind == JsonValueKind.String && Enum.TryParse(t, json.GetString(), out var parsed))
                result = parsed;
            else if (json.ValueKind == JsonValueKind.Number && json.TryGetInt64(out long n))
                result = Enum.ToObject(t, n);

            bool flags = t.IsDefined(typeof(FlagsAttribute), false);
            if (result == null || (!flags && !Enum.IsDefined(t, result)))
            {
                error = $"不是有效的 {t.Name} 值";
                return null;
            }
            return result;
        }

        /// <summary>
        /// Chinese names for enum values, taken from the client language file (read-only; never written).
        /// </summary>
        private static Dictionary<string, string> LoadEnumLabels()
        {
            string path = Path.Combine(AppContext.BaseDirectory, "Localization", "Client", Settings.Language + ".json");
            if (!File.Exists(path)) return new Dictionary<string, string>();

            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                return doc.RootElement.TryGetProperty("Enum", out var e)
                    ? e.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString())
                    : new Dictionary<string, string>();
            }
            catch (JsonException)
            {
                return new Dictionary<string, string>();
            }
        }

        // ---------------------------------------------------------------- accounts (live)

        private static void MapAccounts(WebApplication app)
        {
            var envir = Envir.Main;

            app.MapGet("/api/accounts", (string q, string by, int? page, int? size) =>
            {
                int pageSize = Math.Clamp(size ?? 50, 1, 500);
                int pageNo = Math.Max(page ?? 1, 1);

                List<AccountInfo> accounts;
                lock (Envir.AccountLock)
                {
                    if (string.IsNullOrWhiteSpace(q))
                        accounts = envir.AccountList.ToList();
                    else if (by == "player")
                        accounts = envir.MatchAccountsByPlayer(q.Trim());
                    else if (by == "ip")
                        accounts = envir.MatchAccountsByIP(q.Trim());
                    else
                        accounts = envir.MatchAccounts(q.Trim());
                }

                return Results.Ok(new
                {
                    total = accounts.Count,
                    page = pageNo,
                    size = pageSize,
                    rows = accounts.Skip((pageNo - 1) * pageSize).Take(pageSize).Select(AccountSummary),
                });
            });

            app.MapGet("/api/accounts/{index:int}", (int index) =>
            {
                var account = FindAccount(index);
                if (account == null) return Results.NotFound();

                return Results.Ok(new
                {
                    account = AccountSummary(account),
                    characters = account.Characters.ToArray().Select(c => new
                    {
                        index = c.Index,
                        name = c.Name,
                        level = c.Level,
                        playerClass = c.Class.ToString(),
                        gender = c.Gender.ToString(),
                        deleted = c.Deleted,
                        lastLogin = c.LastLoginDate,
                        online = c.Player != null,
                    }),
                });
            });

            app.MapPut("/api/accounts/{index:int}", (int index, AccountUpdate req) =>
            {
                var account = FindAccount(index);
                if (account == null) return Results.NotFound();
                if (req == null) return Results.BadRequest();
                if (req.BanReason?.Length > 200) return Results.BadRequest(new { error = "封禁原因不能超过 200 个字符" });

                lock (Envir.AccountLock)
                {
                    if (req.Banned.HasValue) account.Banned = req.Banned.Value;
                    if (req.BanReason != null) account.BanReason = req.BanReason;
                    if (req.ExpiryDate.HasValue) account.ExpiryDate = req.ExpiryDate.Value;
                    if (req.AdminAccount.HasValue) account.AdminAccount = req.AdminAccount.Value;
                    if (req.RequirePasswordChange.HasValue) account.RequirePasswordChange = req.RequirePasswordChange.Value;
                }

                // A ban should take effect immediately, not on the next login.
                if (req.Banned == true && account.ExpiryDate > envir.Now)
                    account.Connection?.SendDisconnect(4);

                return Results.Ok(AccountSummary(account));
            });

            app.MapPost("/api/accounts/{index:int}/password", (int index, PasswordReset req) =>
            {
                var account = FindAccount(index);
                if (account == null) return Results.NotFound();

                string password = req?.Password ?? string.Empty;
                if (password.Length < Globals.MinPasswordLength || password.Length > Globals.MaxPasswordLength)
                    return Results.BadRequest(new { error = $"密码长度需在 {Globals.MinPasswordLength}-{Globals.MaxPasswordLength} 位之间" });

                lock (Envir.AccountLock)
                {
                    account.Password = password; // setter generates a new salt and stores the hash
                    account.WrongPasswordCount = 0;
                    if (req.RequireChange.HasValue) account.RequirePasswordChange = req.RequireChange.Value;
                }

                MessageQueue.Instance.Enqueue($"网页管理端：已重置账号 {account.AccountID} 的密码");
                return Results.Ok();
            });
        }

        private static AccountInfo FindAccount(int index)
        {
            lock (Envir.AccountLock)
                return Envir.Main.AccountList.FirstOrDefault(a => a.Index == index);
        }

        private static object AccountSummary(AccountInfo a) => new
        {
            index = a.Index,
            accountId = a.AccountID,
            userName = a.UserName,
            email = a.EMailAddress,
            admin = a.AdminAccount,
            banned = a.Banned,
            banReason = a.BanReason,
            expiryDate = a.ExpiryDate,
            requirePasswordChange = a.RequirePasswordChange,
            creationDate = a.CreationDate,
            creationIP = a.CreationIP,
            lastIP = a.LastIP,
            lastDate = a.LastDate,
            gold = a.Gold,
            credit = a.Credit,
            characters = a.Characters.Count,
            online = a.Connection != null,
        };

        private sealed record AccountUpdate(bool? Banned, string BanReason, DateTime? ExpiryDate, bool? AdminAccount,
            bool? RequirePasswordChange);

        private sealed record PasswordReset(string Password, bool? RequireChange);
    }
}
