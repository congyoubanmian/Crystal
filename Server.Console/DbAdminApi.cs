using System.Collections;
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
        internal static readonly object DbLock = new();
        private static bool _dirty;

        private sealed record TableDef(string Key, string Label, Type Type, Func<System.Collections.IList> List,
            Func<object> Create, string[] Columns);

        private static readonly TableDef[] Tables =
        {
            new("items", "物品", typeof(ItemInfo), () => Envir.Edit.ItemInfoList,
                () => { var e = Envir.Edit; e.ItemIndex = MaxIndex(e.ItemIndex, e.ItemInfoList.Select(x => x.Index)); e.CreateItemInfo(); return e.ItemInfoList[^1]; },
                new[] { "Index", "Name", "Type", "Grade", "RequiredAmount", "Price" }),
            new("monsters", "怪物", typeof(MonsterInfo), () => Envir.Edit.MonsterInfoList,
                () => { var e = Envir.Edit; e.MonsterIndex = MaxIndex(e.MonsterIndex, e.MonsterInfoList.Select(x => x.Index)); e.CreateMonsterInfo(); return e.MonsterInfoList[^1]; },
                new[] { "Index", "Name", "Level", "AI", "Experience" }),
            new("npcs", "NPC", typeof(NPCInfo), () => Envir.Edit.NPCInfoList,
                () => { var e = Envir.Edit; e.NPCIndex = MaxIndex(e.NPCIndex, e.NPCInfoList.Select(x => x.Index)); e.CreateNPCInfo(); return e.NPCInfoList[^1]; },
                new[] { "Index", "Name", "FileName", "MapIndex", "Location" }),
            new("magics", "魔法", typeof(MagicInfo), () => Envir.Edit.MagicInfoList,
                null,
                new[] { "Spell", "Name", "Level1", "BaseCost" }),
            new("maps", "地图", typeof(MapInfo), () => Envir.Edit.MapInfoList,
                () => { var e = Envir.Edit; e.MapIndex = MaxIndex(e.MapIndex, e.MapInfoList.Select(x => x.Index)); e.CreateMapInfo(); return e.MapInfoList[^1]; },
                new[] { "Index", "FileName", "Title", "MiniMap", "Light" }),
            new("quests", "任务", typeof(QuestInfo), () => Envir.Edit.QuestInfoList,
                () => { var e = Envir.Edit; e.QuestIndex = MaxIndex(e.QuestIndex, e.QuestInfoList.Select(x => x.Index)); e.CreateQuestInfo(); return e.QuestInfoList[^1]; },
                new[] { "Index", "Name", "Group", "Type", "FileName", "RequiredMinLevel" }),
            new("conquests", "攻城", typeof(ConquestInfo), () => Envir.Edit.ConquestInfoList,
                () =>
                {
                    Envir.Edit.ConquestIndex = MaxIndex(Envir.Edit.ConquestIndex, Envir.Edit.ConquestInfoList.Select(x => x.Index));
                    var c = new ConquestInfo { Index = ++Envir.Edit.ConquestIndex, Location = new Point(0, 0), Size = 10, Name = "新攻城", MapIndex = 1, PalaceIndex = 2 };
                    Envir.Edit.ConquestInfoList.Add(c);
                    return c;
                },
                new[] { "Index", "Name", "MapIndex", "PalaceIndex", "Type", "Game", "StartHour" }),
            new("gameshop", "商城", typeof(GameShopItem), () => Envir.Edit.GameShopList,
                null, // created with POST /api/db/gameshop?item=<item index>
                new[] { "GIndex", "ItemIndex", "Category", "GoldPrice", "CreditPrice", "Count", "Stock" }),
        };

        /// <summary>
        /// Public fields that are not written by the class's Save() (runtime state or values loaded from
        /// text files). Editing them would be silently lost, so they are hidden.
        /// </summary>
        private static readonly Dictionary<Type, HashSet<string>> NotPersisted = new()
        {
            [typeof(MonsterInfo)] = new() { nameof(MonsterInfo.HasSpawnScript), nameof(MonsterInfo.HasDieScript) },
            [typeof(NPCInfo)] = new() { nameof(NPCInfo.Colour), nameof(NPCInfo.Sabuk) },
            [typeof(MapInfo)] = new() { nameof(MapInfo.NeedHole) },
            [typeof(QuestInfo)] = new() { nameof(QuestInfo.NpcIndex), nameof(QuestInfo.GoldReward), nameof(QuestInfo.ExpReward), nameof(QuestInfo.CreditReward) },
        };

        /// <summary>Nested lists that can be edited as a whole (the client sends the full list back).</summary>
        private sealed record NestedDef(Type Owner, string Field, Type Item, string Label, Func<object, object> Create);

        private static readonly NestedDef[] NestedLists =
        {
            new(typeof(MapInfo), nameof(MapInfo.Respawns), typeof(RespawnInfo), "刷怪点", _ => new RespawnInfo()),
            new(typeof(MapInfo), nameof(MapInfo.SafeZones), typeof(SafeZoneInfo), "安全区", owner => new SafeZoneInfo { Info = (MapInfo)owner }),
            new(typeof(MapInfo), nameof(MapInfo.Movements), typeof(MovementInfo), "传送点", _ => new MovementInfo()),
            new(typeof(MapInfo), nameof(MapInfo.MineZones), typeof(MineZone), "矿区", _ => new MineZone()),
            new(typeof(ConquestInfo), nameof(ConquestInfo.ConquestGuards), typeof(ConquestArcherInfo), "弓箭手", _ => new ConquestArcherInfo()),
            new(typeof(ConquestInfo), nameof(ConquestInfo.ConquestGates), typeof(ConquestGateInfo), "城门", _ => new ConquestGateInfo()),
            new(typeof(ConquestInfo), nameof(ConquestInfo.ConquestWalls), typeof(ConquestWallInfo), "城墙", _ => new ConquestWallInfo()),
            new(typeof(ConquestInfo), nameof(ConquestInfo.ConquestSieges), typeof(ConquestSiegeInfo), "攻城器械", _ => new ConquestSiegeInfo()),
            new(typeof(ConquestInfo), nameof(ConquestInfo.ConquestFlags), typeof(ConquestFlagInfo), "旗帜", _ => new ConquestFlagInfo()),
            new(typeof(ConquestInfo), nameof(ConquestInfo.ControlPoints), typeof(ConquestFlagInfo), "控制点", _ => new ConquestFlagInfo()),
        };

        /// <summary>List&lt;int&gt; fields that can be edited, with the table their values point at.</summary>
        private static readonly Dictionary<(Type, string), string> IntLists = new()
        {
            [(typeof(ConquestInfo), nameof(ConquestInfo.ExtraMaps))] = "maps",
        };

        /// <summary>Counter used to give new nested entries a unique Index (as the WinForms editor does).</summary>
        private static readonly Dictionary<(Type, string), string> NestedCounters = new()
        {
            [(typeof(ConquestInfo), nameof(ConquestInfo.ConquestGuards))] = nameof(ConquestInfo.GuardIndex),
            [(typeof(ConquestInfo), nameof(ConquestInfo.ConquestGates))] = nameof(ConquestInfo.GateIndex),
            [(typeof(ConquestInfo), nameof(ConquestInfo.ConquestWalls))] = nameof(ConquestInfo.WallIndex),
            [(typeof(ConquestInfo), nameof(ConquestInfo.ConquestSieges))] = nameof(ConquestInfo.SiegeIndex),
            [(typeof(ConquestInfo), nameof(ConquestInfo.ConquestFlags))] = nameof(ConquestInfo.FlagIndex),
            [(typeof(ConquestInfo), nameof(ConquestInfo.ControlPoints))] = nameof(ConquestInfo.ControlPointIndex),
        };

        private const int MaxNestedItems = 5000;

        private static NestedDef FindNested(FieldInfo f) =>
            NestedLists.FirstOrDefault(n => n.Owner == f.DeclaringType && n.Field == f.Name);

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
                            key = t.Key, label = t.Label, count = t.List().Count, canCreate = t.Create != null || t.Key == "gameshop",
                            createNeedsItem = t.Key == "gameshop",
                            canDelete = t.Key != "magics",
                            columns = t.Columns,
                        }),
                    });
                }
            });

            app.MapGet("/api/db/labels", () => Results.Ok(LoadEnumLabels()));

            // Index -> name, used by the editor to show what an index field (MonsterIndex, MapIndex...) points at.
            app.MapGet("/api/db/{type}/names", (string type) =>
            {
                var table = Find(type);
                if (table == null) return Results.NotFound();
                var nameField = table.Type.GetField(table.Type == typeof(MapInfo) ? "Title" : "Name");
                lock (DbLock)
                {
                    return Results.Ok(table.List().Cast<object>().Select((r, i) => new
                    {
                        key = Key(r, i),
                        name = nameField?.GetValue(r) as string,
                    }).ToArray());
                }
            });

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
                            (r.record is GameShopItem shop && shop.Info?.Name?.Contains(term, StringComparison.OrdinalIgnoreCase) == true) ||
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

                        if (IntLists.TryGetValue((field.DeclaringType, field.Name), out string refTable))
                        {
                            if (json.ValueKind != JsonValueKind.Array) return Results.BadRequest(new { error = $"字段 {name}：需要编号列表" });
                            var ints = new List<int>();
                            foreach (var e in json.EnumerateArray())
                            {
                                if (!e.TryGetInt32(out int v)) return Results.BadRequest(new { error = $"字段 {name}：需要整数" });
                                if (refTable == "maps" && !Envir.Edit.MapInfoList.Any(m => m.Index == v))
                                    return Results.BadRequest(new { error = $"字段 {name}：地图编号 {v} 不存在" });
                                ints.Add(v);
                            }
                            pending.Add((field, ints));
                            continue;
                        }

                        var nested = FindNested(field);
                        if (nested != null)
                        {
                            if (!TryConvertList(nested, record, (IList)field.GetValue(record), json, out IList list, out string listError))
                                return Results.BadRequest(new { error = $"{nested.Label}：{listError}" });
                            pending.Add((field, list));
                            continue;
                        }

                        if (!TryConvert(field.FieldType, json, out object value, out string error))
                            return Results.BadRequest(new { error = $"字段 {name}：{error}" });

                        string refError = CheckReference(field, value, new HashSet<object> { field.GetValue(record) });
                        if (refError != null)
                            return Results.BadRequest(new { error = $"字段 {name}：{refError}" });

                        pending.Add((field, value));
                    }

                    foreach (var (field, value) in pending)
                    {
                        if (FindNested(field) != null || IntLists.ContainsKey((field.DeclaringType, field.Name)))
                        {
                            // Replace contents in place: other objects may hold a reference to the list.
                            var target = (IList)field.GetValue(record);
                            target.Clear();
                            foreach (var item in (IList)value) target.Add(item);
                            AssignIdentities(record, field.Name, target);
                        }
                        else if (field.FieldType == typeof(Stats))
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

            app.MapPost("/api/db/{type}", (string type, int? item) =>
            {
                var table = Find(type);
                if (table == null) return Results.NotFound();

                if (table.Key == "gameshop")
                {
                    lock (DbLock)
                    {
                        var info = Envir.Edit.ItemInfoList.FirstOrDefault(i => i.Index == item);
                        if (info == null) return Results.BadRequest(new { error = $"物品编号 {item} 不存在" });
                        Envir.Edit.GameshopIndex = MaxIndex(Envir.Edit.GameshopIndex, Envir.Edit.GameShopList.Select(x => x.GIndex));
                        Envir.Edit.AddToGameShop(info);
                        _dirty = true;
                        return Results.Ok(new { key = Envir.Edit.GameShopList[^1].GIndex });
                    }
                }

                if (table.Create == null) return Results.BadRequest(new { error = "该类型不支持新增" });

                lock (DbLock)
                {
                    var record = table.Create();
                    _dirty = true;
                    return Results.Ok(new { key = Key(record, table.List().Count - 1) });
                }
            });

            app.MapGet("/api/db/{type}/{key:int}/references", (string type, int key) =>
            {
                var table = Find(type);
                if (table == null || table.Key == "magics") return Results.NotFound();
                lock (DbLock)
                {
                    var record = FindRecord(table, key);
                    return record == null ? Results.NotFound() : Results.Ok(DeleteCheck.Check(table.Key, record));
                }
            });

            // Delete from the edit copy. Refused while other records still point at it; player data and
            // text-file mentions need force=true (the client shows them and asks first).
            app.MapDelete("/api/db/{type}/{key:int}", (string type, int key, bool? force) =>
            {
                var table = Find(type);
                if (table == null) return Results.NotFound();
                if (table.Key == "magics") return Results.BadRequest(new { error = "魔法不能删除" });

                lock (DbLock)
                {
                    var record = FindRecord(table, key);
                    if (record == null) return Results.NotFound();

                    var check = DeleteCheck.Check(table.Key, record);
                    if (check.Blocking.Count > 0)
                        return Results.Conflict(new { error = "还有其他数据引用这条记录，请先处理", references = check });
                    if (check.WarningTotal > 0 && force != true)
                        return Results.Conflict(new { error = "需要确认", needsConfirm = true, references = check });

                    DeleteCheck.Remove(record);
                    _dirty = true;
                    MessageQueue.Instance.Enqueue($"网页管理端：从编辑副本删除了 {table.Label} {key}");
                    return Results.Ok();
                }
            });

            // Stop the world, write the edit copy to Server.MirDB, start the world again.
            app.MapPost("/api/db/apply", () =>
            {
                bool done = WorldControl.TryRestart("保存数据库", () =>
                {
                    lock (DbLock)
                    {
                        Envir.Edit.SaveDB();
                        _dirty = false;
                    }
                });
                return done ? Results.Ok() : Results.Conflict(new { error = "正在重启游戏世界，请稍候" });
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

        /// <summary>
        /// Index counters stored in the database can be lower than indexes already in use (seen in
        /// existing databases); creating a record would then reuse an index. Start above both.
        /// </summary>
        private static int MaxIndex(int counter, IEnumerable<int> used) => Math.Max(counter, used.DefaultIfEmpty(0).Max());

        /// <summary>MagicInfo has no Index; it is identified by its Spell value.</summary>
        private static int Key(object record, int position) => record switch
        {
            MagicInfo magic => (int)magic.Spell,
            GameShopItem shop => shop.GIndex,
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
                .Where(f => !f.IsInitOnly && (IsSupported(f.FieldType) || FindNested(f) != null || IntLists.ContainsKey((f.DeclaringType, f.Name))))
                .Where(f => !NotPersisted.TryGetValue(type, out var hidden) || !hidden.Contains(f.Name))
                .OrderBy(f => f.MetadataToken);

        /// <summary>
        /// Checks that index fields point at existing records. Values already present in the old data are
        /// accepted so that stale references in an existing database do not block unrelated edits.
        /// </summary>
        private static string CheckReference(FieldInfo f, object value, ISet<object> alreadyPresent)
        {
            if (alreadyPresent != null && alreadyPresent.Contains(value)) return null;
            var edit = Envir.Edit;
            return f.Name switch
            {
                "MonsterIndex" or "MobIndex" when value is int m && !edit.MonsterInfoList.Any(x => x.Index == m) => $"怪物编号 {m} 不存在",
                "PalaceIndex" when value is int pal && !edit.MapInfoList.Any(x => x.Index == pal) => $"地图编号 {pal} 不存在",
                "MapIndex" when value is int map && !edit.MapInfoList.Any(x => x.Index == map) => $"地图编号 {map} 不存在",
                "ItemIndex" when value is int item && !edit.ItemInfoList.Any(x => x.Index == item) => $"物品编号 {item} 不存在",
                "NpcIndex" when value is uint npc && !edit.NPCInfoList.Any(x => x.Index == npc) => $"NPC 编号 {npc} 不存在",
                _ => null,
            };
        }

        private static bool TryConvertList(NestedDef def, object owner, IList oldList, JsonElement json,
            out IList result, out string error)
        {
            result = null;
            error = null;
            if (json.ValueKind != JsonValueKind.Array) { error = "需要列表"; return false; }
            if (json.GetArrayLength() > MaxNestedItems) { error = $"最多 {MaxNestedItems} 条"; return false; }

            var itemFields = Fields(def.Item).ToArray();
            var oldValues = itemFields.ToDictionary(f => f.Name,
                f => (ISet<object>)new HashSet<object>(oldList.Cast<object>().Select(f.GetValue)));
            var list = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(def.Item));

            int row = 0;
            foreach (var element in json.EnumerateArray())
            {
                row++;
                if (element.ValueKind != JsonValueKind.Object) { error = $"第 {row} 行格式不正确"; return false; }

                var item = def.Create(owner);
                foreach (var f in itemFields)
                {
                    if (!element.TryGetProperty(f.Name, out var prop))
                    {
                        if (IsReadOnly(f)) f.SetValue(item, -1); // new entry
                        continue;
                    }

                    if (IsReadOnly(f))
                    {
                        // Identity fields (RespawnIndex) are kept for existing entries, including legacy 0.
                        // Rows without the field, or with an unknown/duplicated id, are new entries (-1 marker).
                        bool keep = prop.TryGetInt32(out int id) &&
                                    (id == 0 || (oldValues[f.Name].Contains(id) && !list.Cast<object>().Any(x => Equals(f.GetValue(x), id))));
                        f.SetValue(item, keep ? id : -1);
                        continue;
                    }

                    if (!TryConvert(f.FieldType, prop, out object value, out string fieldError))
                    { error = $"第 {row} 行 {f.Name}：{fieldError}"; return false; }

                    string refError = CheckReference(f, value, oldValues[f.Name]);
                    if (refError != null) { error = $"第 {row} 行：{refError}"; return false; }

                    f.SetValue(item, value);
                }
                list.Add(item);
            }

            result = list;
            return true;
        }

        /// <summary>
        /// Gives new nested entries (marked -1) a unique id: RespawnIndex for spawn points (used to persist
        /// respawn timers), and Index from the owner's counter for siege guards, gates, walls, etc.
        /// </summary>
        private static void AssignIdentities(object owner, string field, IList list)
        {
            NestedCounters.TryGetValue((owner.GetType(), field), out string counterName);
            var counter = counterName == null ? null : owner.GetType().GetField(counterName);

            if (list.Cast<object>().Any(i => i is RespawnInfo r && r.RespawnIndex == -1))
                Envir.Edit.RespawnIndex = MaxIndex(Envir.Edit.RespawnIndex,
                    Envir.Edit.MapInfoList.SelectMany(m => m.Respawns).Select(r => r.RespawnIndex));
            if (counter != null)
                counter.SetValue(owner, MaxIndex((int)counter.GetValue(owner),
                    list.Cast<object>().Select(i => (int)i.GetType().GetField("Index").GetValue(i))));

            foreach (var item in list)
            {
                if (item is RespawnInfo respawn && respawn.RespawnIndex == -1)
                    respawn.RespawnIndex = ++Envir.Edit.RespawnIndex;

                var indexField = item?.GetType().GetField("Index");
                if (counter != null && indexField != null && (int)indexField.GetValue(item) == -1)
                {
                    int next = (int)counter.GetValue(owner) + 1;
                    counter.SetValue(owner, next);
                    indexField.SetValue(item, next);
                }
            }
        }

        private static bool IsSupported(Type t) =>
            t == typeof(string) || t == typeof(bool) || t.IsEnum || t == typeof(Stats) || t == typeof(Point) ||
            t == typeof(Color) || t == typeof(byte) || t == typeof(sbyte) || t == typeof(short) ||
            t == typeof(ushort) || t == typeof(int) || t == typeof(uint) || t == typeof(long) ||
            t == typeof(ulong) || t == typeof(float) || t == typeof(double);

        private static bool IsReadOnly(FieldInfo f) =>
            f.Name == "Index" || (f.DeclaringType == typeof(RespawnInfo) && f.Name == nameof(RespawnInfo.RespawnIndex)) ||
            (f.DeclaringType == typeof(GameShopItem) && f.Name is nameof(GameShopItem.GIndex) or nameof(GameShopItem.ItemIndex)) ||
            (f.DeclaringType == typeof(ConquestInfo) && NestedCounters.ContainsValue(f.Name));

        private static object DescribeField(FieldInfo f)
        {
            var nested = FindNested(f);
            if (nested != null)
            {
                return new
                {
                    name = f.Name,
                    kind = "list",
                    label = nested.Label,
                    itemFields = Fields(nested.Item).Select(DescribeField).ToArray(),
                    readOnly = false,
                };
            }

            if (IntLists.TryGetValue((f.DeclaringType, f.Name), out string refTable))
                return new { name = f.Name, kind = "intlist", refTable, readOnly = false };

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
            Fields(type).ToDictionary(f => f.Name, f =>
            {
                if (IntLists.ContainsKey((f.DeclaringType, f.Name))) return ((List<int>)f.GetValue(record)).ToArray();
                var nested = FindNested(f);
                if (nested == null) return ToJson(f.GetValue(record));
                var list = (IList)f.GetValue(record);
                return list == null ? Array.Empty<object>() : list.Cast<object>().Select(i => (object)Values(nested.Item, i)).ToArray();
            });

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

                // Run on the game thread so the change cannot race with account saving.
                envir.RunOnGameThread(() =>
                {
                    if (req.Banned.HasValue) account.Banned = req.Banned.Value;
                    if (req.BanReason != null) account.BanReason = req.BanReason;
                    if (req.ExpiryDate.HasValue) account.ExpiryDate = req.ExpiryDate.Value;
                    if (req.AdminAccount.HasValue) account.AdminAccount = req.AdminAccount.Value;
                    if (req.RequirePasswordChange.HasValue) account.RequirePasswordChange = req.RequirePasswordChange.Value;

                    // A ban should take effect immediately, not on the next login.
                    if (req.Banned == true && account.ExpiryDate > envir.Now)
                        account.Connection?.SendDisconnect(4);
                    return true;
                });

                return Results.Ok(AccountSummary(account));
            });

            app.MapPost("/api/accounts/{index:int}/password", (int index, PasswordReset req) =>
            {
                var account = FindAccount(index);
                if (account == null) return Results.NotFound();

                string password = req?.Password ?? string.Empty;
                if (password.Length < Globals.MinPasswordLength || password.Length > Globals.MaxPasswordLength)
                    return Results.BadRequest(new { error = $"密码长度需在 {Globals.MinPasswordLength}-{Globals.MaxPasswordLength} 位之间" });

                Envir.Main.RunOnGameThread(() =>
                {
                    account.Password = password; // setter generates a new salt and stores the hash
                    account.WrongPasswordCount = 0;
                    if (req.RequireChange.HasValue) account.RequirePasswordChange = req.RequireChange.Value;
                    return true;
                });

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
