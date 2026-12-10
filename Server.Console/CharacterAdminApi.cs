using System.Drawing;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Server.MirDatabase;
using Server.MirEnvir;

namespace Server.ConsoleHost
{
    /// <summary>
    /// Web replacement for the WinForms player/character editor, plus inventory, equipment, skills and flags.
    ///
    /// Data edits (name, level, items, skills, position...) are only allowed while the account is offline:
    /// the client caches character data and would go out of sync. Online players can be messaged, kicked,
    /// killed, sent to their bind point and chat-banned. Every change runs on the game thread
    /// (<see cref="Envir.RunOnGameThread{T}"/>) so it cannot race with the game loop or account saving.
    /// </summary>
    internal static class CharacterAdminApi
    {
        private static readonly Regex NameRegex =
            new(@"^[\u4e00-\u9fa5_A-Za-z0-9]{" + Globals.MinCharacterNameLength + "," + Globals.MaxCharacterNameLength + "}$");

        private static Envir Main => Envir.Main;

        private sealed class AdminError : Exception
        {
            public int Status { get; }
            public AdminError(string message, int status = StatusCodes.Status400BadRequest) : base(message) { Status = status; }
        }

        private static IResult Run(Func<object> action)
        {
            try
            {
                var result = Main.RunOnGameThread(action);
                return result is IResult r ? r : Results.Ok(result);
            }
            catch (AggregateException ex) when (ex.InnerException is AdminError e) { return Results.Json(new { error = e.Message }, statusCode: e.Status); }
            catch (AdminError e) { return Results.Json(new { error = e.Message }, statusCode: e.Status); }
            catch (TimeoutException) { return Results.Json(new { error = "游戏世界没有响应，请稍后重试" }, statusCode: StatusCodes.Status503ServiceUnavailable); }
        }

        private static CharacterInfo Get(int index) =>
            Main.CharacterList.FirstOrDefault(c => c.Index == index) ?? throw new AdminError("角色不存在", StatusCodes.Status404NotFound);

        private static bool IsOnline(CharacterInfo c) => c.Player != null || c.AccountInfo?.Connection != null;

        private static void RequireOffline(CharacterInfo c)
        {
            if (IsOnline(c)) throw new AdminError("该账号在线，请先踢下线再修改", StatusCodes.Status409Conflict);
        }

        public static void Map(WebApplication app)
        {
            app.MapGet("/api/characters", (string q, bool? deleted, int? page, int? size) => Run(() =>
            {
                int pageSize = Math.Clamp(size ?? 50, 1, 500);
                int pageNo = Math.Max(page ?? 1, 1);
                var list = Main.CharacterList.Where(c => deleted == true || !c.Deleted);
                if (!string.IsNullOrWhiteSpace(q))
                    list = list.Where(c => c.Name.Contains(q.Trim(), StringComparison.OrdinalIgnoreCase) ||
                                           c.AccountInfo?.AccountID.Contains(q.Trim(), StringComparison.OrdinalIgnoreCase) == true ||
                                           c.Index.ToString() == q.Trim());
                var rows = list.ToList();
                return new
                {
                    total = rows.Count,
                    page = pageNo,
                    size = pageSize,
                    rows = rows.Skip((pageNo - 1) * pageSize).Take(pageSize).Select(Summary).ToArray(),
                };
            }));

            app.MapGet("/api/characters/{index:int}", (int index) => Run(() => Detail(Get(index))));

            app.MapPut("/api/characters/{index:int}", (int index, Dictionary<string, JsonElement> body) => Run(() =>
            {
                var c = Get(index);
                if (body == null || body.Count == 0) throw new AdminError("没有要修改的字段");

                // Chat ban can be changed while online; everything else needs the account offline.
                bool onlyChatBan = body.Keys.All(k => k is "chatBanned" or "chatBanExpiryDate");
                if (!onlyChatBan) RequireOffline(c);

                var apply = new List<Action>();
                foreach (var (key, v) in body)
                {
                    switch (key)
                    {
                        case "name":
                            string name = v.GetString()?.Trim() ?? string.Empty;
                            if (!NameRegex.IsMatch(name)) throw new AdminError($"角色名需为 {Globals.MinCharacterNameLength}-{Globals.MaxCharacterNameLength} 个中文、字母、数字或下划线");
                            if (!string.Equals(name, c.Name, StringComparison.OrdinalIgnoreCase) && Main.CharacterExists(name)) throw new AdminError("角色名已被使用");
                            apply.Add(() => c.Name = name);
                            break;
                        case "level":
                            ushort level = ReadUShort(v, "等级");
                            if (level < 1) throw new AdminError("等级至少为 1");
                            apply.Add(() => c.Level = level);
                            break;
                        case "experience":
                            long exp = v.GetInt64();
                            if (exp < 0) throw new AdminError("经验不能为负数");
                            apply.Add(() => c.Experience = exp);
                            break;
                        case "pkPoints":
                            int pk = v.GetInt32();
                            apply.Add(() => c.PKPoints = pk);
                            break;
                        case "gender":
                            var gender = ParseEnum<MirGender>(v, "性别");
                            apply.Add(() => c.Gender = gender);
                            break;
                        case "hair":
                            byte hair = (byte)ReadRange(v, 0, 255, "发型");
                            apply.Add(() => c.Hair = hair);
                            break;
                        case "currentMapIndex":
                            int map = RequireMap(v.GetInt32());
                            apply.Add(() => c.CurrentMapIndex = map);
                            break;
                        case "currentLocation":
                            var loc = ReadPoint(v);
                            apply.Add(() => c.CurrentLocation = loc);
                            break;
                        case "bindMapIndex":
                            int bind = RequireMap(v.GetInt32());
                            apply.Add(() => c.BindMapIndex = bind);
                            break;
                        case "bindLocation":
                            var bindLoc = ReadPoint(v);
                            apply.Add(() => c.BindLocation = bindLoc);
                            break;
                        case "chatBanned":
                            bool cb = v.GetBoolean();
                            apply.Add(() => c.ChatBanned = cb);
                            break;
                        case "chatBanExpiryDate":
                            var cbDate = v.GetDateTime();
                            apply.Add(() => c.ChatBanExpiryDate = cbDate);
                            break;
                        case "deleted":
                            bool del = v.GetBoolean();
                            if (!del && Main.CharacterList.Any(o => o != c && !o.Deleted && string.Equals(o.Name, c.Name, StringComparison.OrdinalIgnoreCase)))
                                throw new AdminError("已有同名的未删除角色，先改名再恢复");
                            apply.Add(() => { c.Deleted = del; if (del) c.DeleteDate = Main.Now; });
                            break;
                        case "gold":
                            uint gold = v.GetUInt32();
                            apply.Add(() => c.AccountInfo.Gold = gold);
                            break;
                        case "credit":
                            uint credit = v.GetUInt32();
                            apply.Add(() => c.AccountInfo.Credit = credit);
                            break;
                        default:
                            throw new AdminError($"字段 {key} 不能修改");
                    }
                }

                apply.ForEach(a => a());
                MessageQueue.Instance.Enqueue($"网页管理端：修改了角色 {c.Name}（{string.Join(", ", body.Keys)}）");
                return Detail(c);
            }));

            // ---- items
            app.MapPost("/api/characters/{index:int}/items", (int index, AddItem req) => Run(() =>
            {
                var c = Get(index);
                RequireOffline(c);
                var info = Main.GetItemInfo(req?.ItemIndex ?? 0) ?? throw new AdminError($"物品编号 {req?.ItemIndex} 不存在");
                ushort count = req.Count ?? 1;
                if (count < 1 || count > info.StackSize) throw new AdminError($"数量需在 1-{info.StackSize} 之间（该物品最多堆叠 {info.StackSize}）");

                var target = req.Container == "quest" ? c.QuestInventory : c.Inventory;
                int slot = req.Slot ?? FirstFree(target, req.Container == "quest" ? 0 : 6);
                if (slot < 0 || slot >= target.Length) throw new AdminError("背包没有空位");
                if (target[slot] != null) throw new AdminError($"格子 {slot} 已有物品");

                var item = Main.CreateFreshItem(info);
                item.Count = count;
                target[slot] = item;
                MessageQueue.Instance.Enqueue($"网页管理端：给角色 {c.Name} 添加了 {info.Name} x{count}");
                return Detail(c);
            }));

            app.MapPut("/api/characters/{index:int}/items/{container}/{slot:int}", (int index, string container, int slot, EditItem req) => Run(() =>
            {
                var c = Get(index);
                RequireOffline(c);
                var array = Container(c, container);
                var item = slot >= 0 && slot < array.Length ? array[slot] : null;
                if (item == null) throw new AdminError("格子里没有物品", StatusCodes.Status404NotFound);

                if (req.Count.HasValue)
                {
                    if (req.Count < 1 || req.Count > item.Info.StackSize) throw new AdminError($"数量需在 1-{item.Info.StackSize} 之间");
                    item.Count = req.Count.Value;
                }
                if (req.MaxDura.HasValue) item.MaxDura = req.MaxDura.Value;
                if (req.CurrentDura.HasValue)
                {
                    if (req.CurrentDura > item.MaxDura) throw new AdminError("当前持久不能超过最大持久");
                    item.CurrentDura = req.CurrentDura.Value;
                }
                if (req.AddedStats != null)
                {
                    var stats = new Stats();
                    foreach (var (k, v) in req.AddedStats)
                    {
                        if (!Enum.TryParse(k, out Stat stat) || !Enum.IsDefined(stat)) throw new AdminError($"未知属性 {k}");
                        stats[stat] = v;
                    }
                    item.AddedStats = stats;
                }
                return Detail(c);
            }));

            app.MapDelete("/api/characters/{index:int}/items/{container}/{slot:int}", (int index, string container, int slot) => Run(() =>
            {
                var c = Get(index);
                RequireOffline(c);
                var array = Container(c, container);
                if (slot < 0 || slot >= array.Length || array[slot] == null) throw new AdminError("格子里没有物品", StatusCodes.Status404NotFound);
                string removed = array[slot].Info?.Name;
                array[slot] = null;
                MessageQueue.Instance.Enqueue($"网页管理端：删除了角色 {c.Name} 的 {removed}");
                return Detail(c);
            }));

            // ---- skills
            app.MapPost("/api/characters/{index:int}/magics", (int index, EditMagic req) => Run(() =>
            {
                var c = Get(index);
                RequireOffline(c);
                if (req?.Spell == null || !Enum.TryParse(req.Spell, out Spell spell) || !Enum.IsDefined(spell)) throw new AdminError("技能无效");
                if (Main.MagicInfoList.All(m => m.Spell != spell)) throw new AdminError("数据库里没有这个技能");
                if (c.Magics.Any(m => m.Spell == spell)) throw new AdminError("已经学会这个技能");
                var magic = new UserMagic(spell) { Level = (byte)Math.Clamp(req.Level ?? 0, 0, 3) };
                c.Magics.Add(magic);
                return Detail(c);
            }));

            app.MapPut("/api/characters/{index:int}/magics/{spell}", (int index, string spell, EditMagic req) => Run(() =>
            {
                var c = Get(index);
                RequireOffline(c);
                var magic = c.Magics.FirstOrDefault(m => m.Spell.ToString() == spell) ?? throw new AdminError("没有这个技能", StatusCodes.Status404NotFound);
                if (req.Level.HasValue)
                {
                    if (req.Level < 0 || req.Level > 3) throw new AdminError("技能等级需在 0-3 之间");
                    magic.Level = (byte)req.Level.Value;
                }
                if (req.Key.HasValue)
                {
                    if (req.Key < 0 || req.Key > 16) throw new AdminError("快捷键需在 0-16 之间");
                    magic.Key = (byte)req.Key.Value;
                }
                return Detail(c);
            }));

            app.MapDelete("/api/characters/{index:int}/magics/{spell}", (int index, string spell) => Run(() =>
            {
                var c = Get(index);
                RequireOffline(c);
                int removed = c.Magics.RemoveAll(m => m.Spell.ToString() == spell);
                if (removed == 0) throw new AdminError("没有这个技能", StatusCodes.Status404NotFound);
                return Detail(c);
            }));

            // ---- flags
            app.MapPut("/api/characters/{index:int}/flags/{flag:int}", (int index, int flag, FlagSet req) => Run(() =>
            {
                var c = Get(index);
                RequireOffline(c);
                if (flag < 0 || flag >= c.Flags.Length) throw new AdminError($"标记编号需在 0-{c.Flags.Length - 1} 之间");
                c.Flags[flag] = req?.Value == true;
                return Detail(c);
            }));

            // ---- actions on online players
            app.MapPost("/api/characters/{index:int}/action/{action}", (int index, string action, ActionRequest req) => Run(() =>
            {
                var c = Get(index);
                var p = c.Player;
                if (action != "kick" && p == null) throw new AdminError("角色不在线", StatusCodes.Status409Conflict);

                switch (action)
                {
                    case "kick":
                        var conn = p?.Connection ?? c.AccountInfo?.Connection;
                        if (conn == null) throw new AdminError("账号不在线", StatusCodes.Status409Conflict);
                        conn.SendDisconnect(4);
                        break;
                    case "kill":
                        p.Die();
                        break;
                    case "killpets":
                        for (int i = p.Pets.Count - 1; i >= 0; i--) p.Pets[i].Die();
                        break;
                    case "safezone":
                        p.Teleport(Main.GetMap(c.BindMapIndex), c.BindLocation);
                        break;
                    case "message":
                        string text = req?.Message?.Trim();
                        if (string.IsNullOrEmpty(text) || text.Length > 200) throw new AdminError("消息长度需在 1-200 个字符之间");
                        p.ReceiveChat(text, ChatType.Announcement);
                        break;
                    default:
                        throw new AdminError("未知操作", StatusCodes.Status404NotFound);
                }
                MessageQueue.Instance.Enqueue($"网页管理端：对角色 {c.Name} 执行了 {action}");
                return Results.Ok();
            }));
        }

        private static int FirstFree(UserItem[] array, int start)
        {
            for (int i = start; i < array.Length; i++) if (array[i] == null) return i;
            return -1;
        }

        private static UserItem[] Container(CharacterInfo c, string name) => name switch
        {
            "inventory" => c.Inventory,
            "equipment" => c.Equipment,
            "quest" => c.QuestInventory,
            _ => throw new AdminError("未知的物品栏", StatusCodes.Status404NotFound),
        };

        private static int RequireMap(int index) =>
            Main.GetMapInfo(index) != null ? index : throw new AdminError($"地图编号 {index} 不存在");

        private static ushort ReadUShort(JsonElement v, string label) => (ushort)ReadRange(v, 0, ushort.MaxValue, label);

        private static long ReadRange(JsonElement v, long min, long max, string label)
        {
            if (v.ValueKind != JsonValueKind.Number || !v.TryGetInt64(out long n) || n < min || n > max)
                throw new AdminError($"{label}需在 {min}-{max} 之间");
            return n;
        }

        private static T ParseEnum<T>(JsonElement v, string label) where T : struct, Enum =>
            v.ValueKind == JsonValueKind.String && Enum.TryParse(v.GetString(), out T r) && Enum.IsDefined(r) ? r : throw new AdminError($"{label}无效");

        private static Point ReadPoint(JsonElement v)
        {
            try { return new Point(v.GetProperty("x").GetInt32(), v.GetProperty("y").GetInt32()); }
            catch (Exception) { throw new AdminError("坐标格式应为 {x, y}"); }
        }

        private static object Summary(CharacterInfo c) => new
        {
            index = c.Index,
            name = c.Name,
            level = c.Level,
            playerClass = c.Class.ToString(),
            gender = c.Gender.ToString(),
            account = c.AccountInfo?.AccountID,
            deleted = c.Deleted,
            online = c.Player != null,
            lastLogin = c.LastLoginDate,
            map = MapInfo.GetMapTitleByIndex(c.CurrentMapIndex),
        };

        private static object Items(UserItem[] array, string container) => array
            .Select((item, slot) => (item, slot))
            .Where(x => x.item != null)
            .Select(x => new
            {
                container,
                slot = x.slot,
                uniqueId = x.item.UniqueID.ToString(),
                itemIndex = x.item.ItemIndex,
                name = x.item.Info?.FriendlyName ?? $"#{x.item.ItemIndex}",
                count = x.item.Count,
                stackSize = x.item.Info?.StackSize ?? 1,
                currentDura = x.item.CurrentDura,
                maxDura = x.item.MaxDura,
                addedStats = x.item.AddedStats?.Values.ToDictionary(p => p.Key.ToString(), p => p.Value),
            }).ToArray();

        private static object Detail(CharacterInfo c) => new
        {
            summary = Summary(c),
            accountOnline = IsOnline(c),
            accountIndex = c.AccountInfo?.Index,
            name = c.Name,
            level = c.Level,
            experience = c.Experience,
            pkPoints = c.PKPoints,
            gender = c.Gender.ToString(),
            hair = c.Hair,
            currentMapIndex = c.CurrentMapIndex,
            currentLocation = new { x = c.CurrentLocation.X, y = c.CurrentLocation.Y },
            bindMapIndex = c.BindMapIndex,
            bindLocation = new { x = c.BindLocation.X, y = c.BindLocation.Y },
            chatBanned = c.ChatBanned,
            chatBanExpiryDate = c.ChatBanExpiryDate,
            deleted = c.Deleted,
            gold = c.AccountInfo?.Gold ?? 0,
            credit = c.AccountInfo?.Credit ?? 0,
            creationDate = c.CreationDate,
            creationIP = c.CreationIP,
            lastIP = c.LastIP,
            guildIndex = c.GuildIndex,
            inventory = Items(c.Inventory, "inventory"),
            equipment = Items(c.Equipment, "equipment"),
            questInventory = Items(c.QuestInventory, "quest"),
            inventorySize = c.Inventory.Length,
            magics = c.Magics.Select(m => new { spell = m.Spell.ToString(), name = m.Info?.Name, level = m.Level, key = m.Key, experience = m.Experience }).ToArray(),
            flags = Enumerable.Range(0, c.Flags.Length).Where(i => c.Flags[i]).ToArray(),
            flagCount = c.Flags.Length,
            completedQuests = c.CompletedQuests.Count,
            currentQuests = c.CurrentQuests.Count,
        };

        private sealed record AddItem(int? ItemIndex, ushort? Count, string Container, int? Slot);
        private sealed record EditItem(ushort? Count, ushort? CurrentDura, ushort? MaxDura, Dictionary<string, int> AddedStats);
        private sealed record EditMagic(string Spell, int? Level, int? Key);
        private sealed record FlagSet(bool? Value);
        private sealed record ActionRequest(string Message);
    }
}
