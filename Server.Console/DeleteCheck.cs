using System.Text.RegularExpressions;
using Server.MirDatabase;
using Server.MirEnvir;

namespace Server.ConsoleHost
{
    /// <summary>
    /// Finds what still refers to a database record before it is deleted.
    ///
    /// Blocking references are other database records that would point at nothing (spawn points,
    /// shop entries, siege guards, NPCs on a map...): delete or change those first.
    /// Warnings are player data and text files that mention the record (items in bags, characters
    /// standing on a map, drop lists...): the delete can go ahead after confirmation.
    /// </summary>
    internal static class DeleteCheck
    {
        internal sealed record Reference(string Where, string What);

        internal sealed record Result(List<Reference> Blocking, List<Reference> Warnings, int WarningTotal);

        private const int MaxListed = 50;

        public static Result Check(string type, object record)
        {
            var blocking = new List<Reference>();
            var warnings = new List<Reference>();
            int warningTotal = 0;
            void Warn(string where, string what)
            {
                warningTotal++;
                if (warnings.Count < MaxListed) warnings.Add(new(where, what));
            }

            var edit = Envir.Edit;
            switch (record)
            {
                case ItemInfo item:
                    foreach (var shop in edit.GameShopList.Where(s => s.ItemIndex == item.Index))
                        blocking.Add(new("商城", $"商城编号 {shop.GIndex}"));
                    ScanPlayerItems(item.Index, Warn);
                    ScanTextFiles(item.Name, Warn, includeRecipeFileName: true);
                    break;

                case MonsterInfo monster:
                    foreach (var map in edit.MapInfoList)
                        foreach (var r in map.Respawns.Where(r => r.MonsterIndex == monster.Index))
                            blocking.Add(new("刷怪点", $"地图 {map.Index} {map.Title} 坐标 {r.Location.X},{r.Location.Y}"));
                    foreach (var c in edit.ConquestInfoList)
                    {
                        void Check(string label, IEnumerable<(int Mob, string Name)> list)
                        {
                            foreach (var x in list.Where(x => x.Mob == monster.Index))
                                blocking.Add(new("攻城", $"攻城 {c.Index} {c.Name} 的{label} {x.Name}"));
                        }
                        Check("弓箭手", c.ConquestGuards.Select(x => (x.MobIndex, x.Name)));
                        Check("城门", c.ConquestGates.Select(x => (x.MobIndex, x.Name)));
                        Check("城墙", c.ConquestWalls.Select(x => (x.MobIndex, x.Name)));
                        Check("攻城器械", c.ConquestSieges.Select(x => (x.MobIndex, x.Name)));
                    }
                    ScanTextFiles(monster.Name, Warn, includeRecipeFileName: false);
                    break;

                case MapInfo map:
                    foreach (var npc in edit.NPCInfoList.Where(n => n.MapIndex == map.Index))
                        blocking.Add(new("NPC", $"NPC {npc.Index} {npc.Name}"));
                    foreach (var other in edit.MapInfoList.Where(m => m != map))
                        foreach (var mv in other.Movements.Where(mv => mv.MapIndex == map.Index))
                            blocking.Add(new("传送点", $"地图 {other.Index} {other.Title} 坐标 {mv.Source.X},{mv.Source.Y}"));
                    foreach (var c in edit.ConquestInfoList.Where(c => c.MapIndex == map.Index || c.PalaceIndex == map.Index || c.ExtraMaps.Contains(map.Index)))
                        blocking.Add(new("攻城", $"攻城 {c.Index} {c.Name}"));
                    OnGameThread(() =>
                    {
                        foreach (var ch in Envir.Main.CharacterList.Where(ch => !ch.Deleted && (ch.CurrentMapIndex == map.Index || ch.BindMapIndex == map.Index)))
                            Warn("角色", $"{ch.Name} 在这张地图上或绑定在这里");
                    });
                    ScanTextFiles(map.FileName, Warn, includeRecipeFileName: false);
                    break;

                case NPCInfo npc:
                    foreach (var c in edit.ConquestInfoList.Where(c => c.Index == npc.Conquest && npc.Conquest > 0))
                        Warn("攻城", $"NPC 属于攻城 {c.Index} {c.Name}");
                    string goods = Path.Combine(Settings.GoodsPath, npc.Index + ".msd");
                    if (File.Exists(goods)) Warn("商店存货", $"Envir/Goods/{npc.Index}.msd 会保留，不会删除");
                    break;

                case QuestInfo quest:
                    foreach (var q in edit.QuestInfoList.Where(q => q != quest && q.RequiredQuest == quest.Index))
                        blocking.Add(new("任务", $"任务 {q.Index} {q.Name} 的前置任务是它"));
                    OnGameThread(() =>
                    {
                        foreach (var ch in Envir.Main.CharacterList.Where(ch => ch.CurrentQuests.Any(p => p.Index == quest.Index)))
                            Warn("角色", $"{ch.Name} 正在做这个任务");
                        int done = Envir.Main.CharacterList.Count(ch => ch.CompletedQuests.Contains(quest.Index));
                        if (done > 0) Warn("角色", $"{done} 个角色完成过这个任务");
                    });
                    break;

                case ConquestInfo conquest:
                    foreach (var npc in edit.NPCInfoList.Where(n => n.Conquest == conquest.Index))
                        blocking.Add(new("NPC", $"NPC {npc.Index} {npc.Name} 属于这个攻城"));
                    break;

                case GameShopItem:
                    break;
            }

            return new Result(blocking, warnings, warningTotal);
        }

        /// <summary>Removes the record from the edit copy (same as the WinForms editors).</summary>
        public static void Remove(object record)
        {
            var edit = Envir.Edit;
            switch (record)
            {
                case ItemInfo x: edit.Remove(x); break;
                case MonsterInfo x: edit.Remove(x); break;
                case NPCInfo x: edit.Remove(x); break;
                case MapInfo x: edit.Remove(x); break;
                case QuestInfo x: edit.Remove(x); break;
                case GameShopItem x: edit.Remove(x); break;
                case ConquestInfo x: edit.ConquestInfoList.Remove(x); break;
                default: throw new InvalidOperationException("该类型不能删除");
            }
        }

        private static void OnGameThread(Action action) => Envir.Main.RunOnGameThread(() => { action(); return true; });

        /// <summary>Item instances owned by players, accounts, guilds, mail and auctions (live data).</summary>
        private static void ScanPlayerItems(int itemIndex, Action<string, string> warn)
        {
            OnGameThread(() =>
            {
                var envir = Envir.Main;
                int Count(IEnumerable<UserItem> items) => items.Count(i => i != null && i.ItemIndex == itemIndex);

                foreach (var ch in envir.CharacterList.Where(c => !c.Deleted))
                {
                    int n = Count(ch.Inventory) + Count(ch.Equipment) + Count(ch.QuestInventory) + Count(ch.Trade) + Count(ch.Refine);
                    n += ch.Mail.Sum(m => Count(m.Items));
                    if (n > 0) warn("角色物品", $"{ch.Name} 有 {n} 件");
                }
                foreach (var acc in envir.AccountList)
                {
                    int n = Count(acc.Storage);
                    if (n > 0) warn("仓库", $"账号 {acc.AccountID} 的仓库有 {n} 件");
                }
                foreach (var hero in envir.HeroList)
                {
                    int n = Count(hero.Inventory) + Count(hero.Equipment);
                    if (n > 0) warn("英雄物品", $"英雄 {hero.Name} 有 {n} 件");
                }
                foreach (var guild in envir.GuildList)
                {
                    int n = Count(guild.StoredItems.Where(s => s != null).Select(s => s.Item));
                    if (n > 0) warn("行会仓库", $"{guild.Name} 有 {n} 件");
                }
                int auctions = envir.Auctions.Count(a => a.Item?.ItemIndex == itemIndex);
                if (auctions > 0) warn("拍卖", $"{auctions} 件正在拍卖");
            });
        }

        /// <summary>Lines in drop lists, NPC/system scripts, quest and recipe files that mention the name.</summary>
        private static void ScanTextFiles(string name, Action<string, string> warn, bool includeRecipeFileName)
        {
            if (string.IsNullOrWhiteSpace(name)) return;
            string token = name.Replace(" ", "");
            var dirs = new[] { Settings.DropPath, Settings.NPCPath, Path.Combine(Settings.EnvirPath, "SystemScripts"), Settings.QuestPath, Settings.RecipePath };
            var separators = new Regex(@"[\s,\[\]\(\)""=/]+");

            foreach (string dir in dirs.Where(Directory.Exists))
            {
                foreach (string file in Directory.EnumerateFiles(dir, "*.txt", SearchOption.AllDirectories))
                {
                    string rel = Path.GetRelativePath(Settings.EnvirPath, file).Replace('\\', '/');
                    if (includeRecipeFileName && dir == Settings.RecipePath &&
                        string.Equals(Path.GetFileNameWithoutExtension(file), token, StringComparison.OrdinalIgnoreCase))
                        warn("配方", $"{rel}（配方的产物）");

                    int lineNo = 0;
                    foreach (string line in File.ReadLines(file))
                    {
                        lineNo++;
                        if (line.Length == 0 || line.StartsWith(";") || !line.Contains(token, StringComparison.OrdinalIgnoreCase)) continue;
                        if (separators.Split(line).Any(t => string.Equals(t, token, StringComparison.OrdinalIgnoreCase)))
                            warn("文本文件", $"{rel} 第 {lineNo} 行：{line.Trim()}");
                    }
                }
            }
        }
    }
}
