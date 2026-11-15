using System;
using System.Collections.Generic;
using System.Linq;
using Game;
using VoxelEngine;

namespace EvoCore
{
    // A probe (2026-11-13): can a computer fill an assembler's build queue? The game's own window does it from
    // ordinary code (UI_Assembler.OnSchematicSlotClick): a schematic becomes an item, a copy of it goes into the
    // assembler's queue storage, and the assembler's job picks it up from there. These do the same by hand, for
    // DevBridge. Circuits reach them through
    // the device connector and the build order part.
    public static class Machines
    {
        static List<(int id, AssemblerCommandData a)> All()
        {
            var list = new List<(int, AssemblerCommandData)>();
            var all = AssemblerCommandData.datas.ToArray();
            for (int i = 0; i < all.Length; i++)
            {
                try { if (all[i].queueStorageId != 0 && all[i].brickCoord.entity != null) list.Add((i, all[i])); }
                catch { }
            }
            return list;
        }

        // Every assembler loaded: its id here, its ship, what it is doing.
        public static string Assemblers()
        {
            var list = All();
            if (list.Count == 0) return "no assemblers loaded";
            return string.Join("\n", list.Select(p =>
            {
                string ship = "?";
                try { ship = p.a.brickCoord.entity.Parent.EntityName; } catch { }
                return $"assembler {p.id} on {ship}: {p.a.debugState}, crafting {p.a.isCrafting.IsTrue}, queue storage {p.a.queueStorageId}";
            }).ToArray());
        }

        // Schematics an assembler can build whose name has `filter` in it: number, name, level.
        public static string Schematics(string filter)
        {
            var found = new List<string>();
            foreach (var s in CraftingSchematic.Index)
            {
                if (!s.IsValid) continue;
                string name;
                try { name = s.CraftingName(); } catch { continue; }
                if (string.IsNullOrEmpty(filter) || name.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0) found.Add($"{s.id} {name} ({s.craftingLevel})");
            }
            return found.Count == 0 ? "none" : string.Join("\n", found.Take(60).ToArray());
        }

        // Puts `count` of a schematic into an assembler's queue, as its window would.
        public static string Queue(int assembler, int schematic, double count)
        {
            var match = All().Where(p => p.id == assembler).ToList();
            if (match.Count == 0) return "no such assembler: see Assemblers()";
            if (schematic < 0 || schematic >= CraftingSchematic.Index.Length || !CraftingSchematic.Index[schematic].IsValid) return "no such schematic: see Schematics(\"\")";
            var a = match[0].a;
            var s = CraftingSchematic.Index[schematic];
            var item = s.ToSchematicItemData;
            item.Register();
            var copy = ItemInstanceCommon.DuplicateItem(item.id, StorageCommon.CONTEXT);
            var data = ItemInstanceResources.GetItemData(copy);
            data.quantity = (float)Math.Max(1, count);
            ItemInstanceResources.SetItemData(data, copy);
            var ok = StorageCommon.InsertItem(a.queueStorageId, copy, StorageCommon.CONTEXT, 0, StorageInsertCapacityPolicy.ignoreCapacity, StorageInsertMergePolicy.tryMerge);
            return ok ? $"queued {data.quantity:0} x {s.CraftingName()} on assembler {assembler}" : "the queue refused it";
        }

        // Empties an assembler's queue, an entry at a time, as clicking each one in its window would.
        public static string ClearQueue(int assembler)
        {
            var match = All().Where(p => p.id == assembler).ToList();
            if (match.Count == 0) return "no such assembler: see Assemblers()";
            var storage = match[0].a.queueStorageId;
            var taken = 0;
            for (int n = 0; n < 64; n++)
            {
                var root = StorageCommon.CONTEXT.GetStorageData(storage).rootItemId;
                if (root == 0) break;
                StorageCommon.PopupItemQuantityAndRelease(storage, root, 1000000f, StorageCommon.CONTEXT);
                taken++;
            }
            return $"took {taken} entries off assembler {assembler}'s queue";
        }

        // ---- For circuits ----

        // The live assembler a linked block is, when it is one.
        internal static bool Assembler(ICommand block, out AssemblerCommandData found)
        {
            found = default(AssemblerCommandData);
            if (block == null) return false;
            var key = Lua.KeyOf(block);
            if (string.IsNullOrEmpty(key)) return false;
            foreach (var p in All())
                if (Lua.KeyOf(p.a) == key) { found = p.a; return true; }
            return false;
        }

        // What an assembler builds, by name, for a part's dropdown: the schematics its own window lists.
        static string[] schematicNames;
        static readonly Dictionary<string, int> schematicIds = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        internal static string[] SchematicNames()
        {
            if (schematicNames != null && schematicNames.Length > 0) return schematicNames;
            var names = new List<string>();
            schematicIds.Clear();
            foreach (var s in CraftingSchematic.Index)
            {
                if (!s.IsValid || !(s.craftingLevel == CraftingLevel.assembler || s.craftingLevel == CraftingLevel.craftingBench || s.craftingLevel == CraftingLevel.player)) continue;
                string name;
                try { name = s.CraftingName().Trim(); } catch { continue; }
                if (name == "" || schematicIds.ContainsKey(name)) continue;
                schematicIds[name] = s.id;
                names.Add(name);
            }
            names.Sort(StringComparer.OrdinalIgnoreCase);
            return schematicNames = names.ToArray();
        }

        internal static int SchematicId(string name)
        {
            SchematicNames();
            return name != null && schematicIds.TryGetValue(name.Trim(), out var id) ? id : -1;
        }

        internal static bool Enqueue(AssemblerCommandData a, int schematic, double count)
        {
            if (schematic < 0 || schematic >= CraftingSchematic.Index.Length || !CraftingSchematic.Index[schematic].IsValid) return false;
            var item = CraftingSchematic.Index[schematic].ToSchematicItemData;
            item.Register();
            var copy = ItemInstanceCommon.DuplicateItem(item.id, StorageCommon.CONTEXT);
            var data = ItemInstanceResources.GetItemData(copy);
            data.quantity = (float)Math.Max(1, Math.Min(9999, Math.Round(count)));
            ItemInstanceResources.SetItemData(data, copy);
            return StorageCommon.InsertItem(a.queueStorageId, copy, StorageCommon.CONTEXT, 0, StorageInsertCapacityPolicy.ignoreCapacity, StorageInsertMergePolicy.tryMerge);
        }

        // ---- Any machine's own settings (a probe, 2026-11-13) ----
        // Every machine that has a config window keeps its settings as properties of a save-data struct, marked
        // with the game's CommandCustomizableField attributes; the window edits a copy and hands it back through
        // OnGenericParamsUpdated. These read and write the same way, by reflection, so one piece of code covers
        // the furnace, the crusher, the collector and the rest.

        const System.Reflection.BindingFlags Any = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static |
            System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;

        // The machine as it is now: a linked block is a copy made when it was linked.
        static object LiveOf(ICommand block)
        {
            if (!(block is ICommandData data)) return null;
            var t = block.GetType();
            var datas = t.GetField("datas", Any)?.GetValue(null);
            var item = datas?.GetType().GetProperty("Item");
            return item == null ? null : item.GetValue(datas, new object[] { data.CommandId });
        }

        static List<System.Reflection.PropertyInfo> Fields(object save) =>
            save == null ? new List<System.Reflection.PropertyInfo>() : save.GetType().GetProperties()
                .Where(p => p.CanWrite && p.GetCustomAttributes(true).Any(a => a.GetType().Name.StartsWith("CommandCustomizableField"))).ToList();

        static object SaveOf(object live) => live?.GetType().GetMethod("GetSaveData", Any, null, Type.EmptyTypes, null)?.Invoke(live, null);

        // name = value for every setting the machine's window has; "" when it has none we can reach.
        internal static string SettingsOf(ICommand block)
        {
            var save = SaveOf(LiveOf(block));
            return string.Join(", ", Fields(save).Select(p => $"{p.Name} = {p.GetValue(save)}").ToArray());
        }

        // Sets one, as the window would. Returns what happened, for the probe.
        internal static string SetSetting(ICommand block, string name, double value)
        {
            var live = LiveOf(block);
            if (!(live is ICommandGenericParamsEditable editable)) return "that machine has no settings window";
            var save = SaveOf(live);
            var field = Fields(save).FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
            if (field == null) return "no such setting: " + SettingsOf(block);
            object v;
            var type = field.PropertyType;
            if (type == typeof(bool)) v = value > 0.5;
            else if (type == typeof(int)) v = (int)Math.Round(value);
            else if (type == typeof(float)) v = (float)value;
            else if (type.IsEnum) v = Enum.ToObject(type, (int)Math.Round(value));
            else return $"{field.Name} is a {type.Name}: not a kind this can set";
            field.SetValue(save, v);   // save is boxed, so this changes the copy we hand back
            editable.OnGenericParamsUpdated(save, true, false);
            return $"{field.Name} = {v}; now: {SettingsOf(block)}";
        }

        // ---- What a machine holds (a probe, 2026-11-13) ----
        // A machine with an inventory is a storage container: a chain of items from rootItemId. Reading it,
        // putting an item in and moving one across are the game's general item calls, the ones its own windows use.

        static int StorageOf(ICommand block) => block is ICommandDataStorage s ? s.StorageId : 0;

        static IEnumerable<int> ItemsIn(int storage)
        {
            var ctx = StorageCommon.CONTEXT;
            int id = ctx.GetStorageData(storage).rootItemId, guard = 0;
            while (id != 0 && guard++ < 10000)
            {
                yield return id;
                id = ctx.GetItemData(id).nextElementId;
            }
        }

        internal static string ContentsOf(ICommand block)
        {
            var storage = StorageOf(block);
            if (storage == 0) return "no inventory";
            var ctx = StorageCommon.CONTEXT;
            var held = ItemsIn(storage).Select(id =>
            {
                var item = ctx.GetItemData(id);
                string name;
                try { name = item.Name(); } catch { name = "item " + item.prefabId; }
                return $"{item.quantity:0.##} x {name.Trim()}";
            }).ToList();
            var box = ctx.GetStorageData(storage);
            return (held.Count == 0 ? "empty" : string.Join(", ", held.ToArray())) + $" [{box.currentVolume:0}/{box.maximumVolume:0} l]";
        }

        // Puts `count` of what a schematic makes into a machine's inventory (creative-style: from nothing).
        internal static string Give(ICommand block, int schematic, double count)
        {
            var storage = StorageOf(block);
            if (storage == 0) return "no inventory";
            if (schematic < 0 || schematic >= CraftingSchematic.Index.Length || !CraftingSchematic.Index[schematic].IsValid) return "no such schematic";
            var item = CraftingSchematic.Index[schematic].ToSchematicItemData;
            item.Register();
            var copy = ItemInstanceCommon.DuplicateItem(item.id, StorageCommon.CONTEXT);
            var data = ItemInstanceResources.GetItemData(copy);
            data.quantity = (float)Math.Max(1, Math.Round(count));
            ItemInstanceResources.SetItemData(data, copy);
            var ok = StorageCommon.InsertItem(storage, copy, StorageCommon.CONTEXT, 0, StorageInsertCapacityPolicy.ignoreCapacity, StorageInsertMergePolicy.tryMerge);
            return ok ? "put in; now: " + ContentsOf(block) : "the inventory refused it";
        }

        // Moves the first item one machine holds into another's inventory.
        internal static string Move(ICommand from, ICommand to)
        {
            int a = StorageOf(from), b = StorageOf(to);
            if (a == 0 || b == 0) return "one of them has no inventory";
            var first = ItemsIn(a).FirstOrDefault();
            if (first == 0) return "nothing to move";
            var ctx = StorageCommon.CONTEXT;
            if (!StorageCommon.CanInsertItem(b, first, ctx)) return "it won't fit there";
            if (!StorageCommon.RemoveItemFromStorage(a, first, ctx)) return "couldn't take it out";
            var ok = StorageCommon.InsertItem(b, first, ctx, 0, StorageInsertCapacityPolicy.ignoreCapacity, StorageInsertMergePolicy.tryMerge);
            return (ok ? "moved" : "taken out but not put in") + $"; from: {ContentsOf(from)}; to: {ContentsOf(to)}";
        }

        // For DevBridge: the rig's network as a circuit would see it.
        public static string RigStock()
        {
            var c = RigComputer();
            if (c == null) return "no rig";
            var stock = StockOf(c);
            return $"{StoresOf(c).Count} stores, {stock.Count} kinds: " + string.Join(", ", stock.Select(p => $"{p.Value:0.##} x {p.Key}").ToArray());
        }

        public static string RigContents()
        {
            var c = RigComputer();
            return c == null ? "no rig" : string.Join(" | ", c.Inputs.Select((b, i) => $"{i + 1} {Lua.Describe(b)}: {ContentsOf(b)}").ToArray());
        }

        public static string RigGive(int link, int schematic, double count)
        {
            var c = RigComputer();
            return c == null ? "no rig" : link < 1 || link > c.Inputs.Count ? "no such link" : Give(c.Inputs[link - 1], schematic, count);
        }

        public static string RigMove(int from, int to)
        {
            var c = RigComputer();
            if (c == null) return "no rig";
            return from < 1 || to < 1 || from > c.Inputs.Count || to > c.Inputs.Count ? "no such link" : Move(c.Inputs[from - 1], c.Inputs[to - 1]);
        }

        // ---- Digital matter storage, slice 1 (2026-11-13): a network you can see into ----
        // The network is the computer plus every Storage Unit, crate and tank linked into it (a storage bus by
        // link: the box stays a box, its contents count as the network's stock). Nothing is moved.

        static string Clean(string name) => System.Text.RegularExpressions.Regex.Replace(name ?? "", "<.*?>", "").Trim();

        internal static bool IsStore(ICommand block) => block != null && block.GetType().Name == "StorageCommandData";

        // A link in that an intake or outlet connector has taken for itself is not one of the network's stores.
        // The connectors say so every tick; a claim that isn't renewed lapses, so an edited circuit lets go.
        static readonly Dictionary<LuaComputer, Dictionary<int, float>> claims = new Dictionary<LuaComputer, Dictionary<int, float>>();

        internal static void Claim(LuaComputer c, int link)
        {
            if (c == null) return;
            if (!claims.TryGetValue(c, out var mine)) claims[c] = mine = new Dictionary<int, float>();
            mine[link] = UnityEngine.Time.unscaledTime;
        }

        static bool Claimed(LuaComputer c, int link) =>
            claims.TryGetValue(c, out var mine) && mine.TryGetValue(link, out var at) && UnityEngine.Time.unscaledTime - at < 5f;

        internal static List<ICommand> StoresOf(LuaComputer c) =>
            c == null ? new List<ICommand>() : c.Inputs.Where((b, i) => IsStore(b) && !Claimed(c, i + 1)).ToList();

        // Moves up to `want` of one stack from one inventory to another, as much as fits. Returns how much moved.
        static double Transfer(int from, int itemId, double want, int to)
        {
            var ctx = StorageCommon.CONTEXT;
            var item = ctx.GetItemData(itemId);
            if (item.id == 0 || from == to) return 0;
            // Solid things only for now: fluids are fuel items and live in tanks, a later slice. The game's own
            // insert doesn't mind a plate in a tank, so the rule is kept here.
            if (item.itemType == WorldItemType.fuel || ctx.GetStorageData(to).tankType != FuelCommon.TankType.none) return 0;
            var amount = (float)Math.Min(want, item.quantity);
            amount = StorageCommon.GetQuantityLimitedByCapacity(item, amount, ctx.GetStorageData(to).capacityAvailable, ctx);
            if (amount <= 0f) return 0;
            var taken = StorageCommon.PopupItemQuantity(from, itemId, amount, ctx);
            if (taken.id == 0) return 0;
            if (StorageCommon.InsertItem(to, taken.id, ctx, 0, StorageInsertCapacityPolicy.ignoreCapacity, StorageInsertMergePolicy.tryMerge)) return amount;
            StorageCommon.InsertItem(from, taken.id, ctx, 0, StorageInsertCapacityPolicy.ignoreCapacity, StorageInsertMergePolicy.tryMerge);   // put it back
            return 0;
        }

        // Out of the network: up to `count` of a kind from its stores into one block's inventory.
        internal static double Send(LuaComputer c, string kind, double count, ICommand target)
        {
            var to = StorageOf(target);
            if (c == null || to == 0 || string.IsNullOrEmpty(kind) || count <= 0) return 0;
            var ctx = StorageCommon.CONTEXT;
            double moved = 0;
            foreach (var store in StoresOf(c))
            {
                var from = StorageOf(store);
                if (from == 0 || from == to) continue;
                foreach (var id in ItemsIn(from).ToList())
                {
                    if (moved >= count) return moved;
                    string name;
                    try { name = Clean(ctx.GetItemData(id).Name()); } catch { continue; }
                    if (!string.Equals(name, kind.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
                    moved += Transfer(from, id, count - moved, to);
                }
            }
            return moved;
        }

        // Into the network: up to `most` of whatever one block holds, into the first stores with room.
        internal static double Take(LuaComputer c, ICommand source, double most)
        {
            var from = StorageOf(source);
            if (c == null || from == 0 || most <= 0) return 0;
            double moved = 0;
            var stores = StoresOf(c).Select(StorageOf).Where(id => id != 0 && id != from).ToList();
            foreach (var id in ItemsIn(from).ToList())
                foreach (var to in stores)
                {
                    if (moved >= most) return moved;
                    var went = Transfer(from, id, most - moved, to);
                    moved += went;
                    if (went > 0 && StorageCommon.CONTEXT.GetItemData(id).id == 0) break;   // that stack is gone
                }
            return moved;
        }

        // What the network holds: kind -> amount, summed over its stores.
        internal static Dictionary<string, double> StockOf(LuaComputer c)
        {
            var stock = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            var ctx = StorageCommon.CONTEXT;
            foreach (var store in StoresOf(c))
            {
                var storage = StorageOf(store);
                if (storage == 0) continue;
                foreach (var id in ItemsIn(storage))
                {
                    var item = ctx.GetItemData(id);
                    string name;
                    try { name = Clean(item.Name()); } catch { continue; }
                    if (name == "") continue;
                    stock[name] = (stock.TryGetValue(name, out var had) ? had : 0) + item.quantity;
                }
            }
            return stock;
        }

        // Kinds for a part's dropdown: what the network holds now, then everything that can be built.
        static string[] buildable;
        internal static string[] KindNames(LuaComputer c)
        {
            if (buildable == null || buildable.Length == 0)
            {
                var names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var schematic in CraftingSchematic.Index)
                {
                    if (!schematic.IsValid) continue;
                    try { var n = Clean(schematic.ToSchematicItemData.Name()); if (n != "") names.Add(n); } catch { }
                }
                buildable = names.ToArray();
            }
            var held = c == null ? new List<string>() : StockOf(c).Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToList();
            return held.Concat(buildable.Where(b => !held.Contains(b, StringComparer.OrdinalIgnoreCase))).ToArray();
        }

        static LuaComputer RigComputer() =>
            VoxelEngine.CommandManager.commands.Datas.OfType<LuaComputer>().FirstOrDefault(c => c.brickCoord.entity != null && c.ScriptName == "rigtest");

        // For DevBridge, on the Lua test rig: the settings of the machine in that link in, and one set.
        public static string RigSettings(int link)
        {
            var c = RigComputer();
            if (c == null) return "no rig";
            if (link < 1) return string.Join("\n", c.Inputs.Select((b, i) => $"{i + 1} {Lua.Describe(b)}: {SettingsOf(b)}").ToArray());
            return link > c.Inputs.Count ? "no such link" : $"{Lua.Describe(c.Inputs[link - 1])}: {SettingsOf(c.Inputs[link - 1])}";
        }

        public static string RigSet(int link, string name, double value)
        {
            var c = RigComputer();
            if (c == null) return "no rig";
            return link < 1 || link > c.Inputs.Count ? "no such link" : SetSetting(c.Inputs[link - 1], name, value);
        }
    }

    public static partial class Lua
    {
        // The `machines` global: what a script can do with a machine linked into its computer beyond reading it.
        // `link` is which link in, as for inputs (1 is the first block linked). Only assemblers so far.
        //   machines.status(link)             "idle", "building", "waiting for parts", "stalled", "off"; nil: not an assembler
        //   machines.queued(link)             true while its build queue has anything in it
        //   machines.build(link, what, n)     adds n of a schematic (by name, as its window shows it) to the queue
        //   machines.clear(link)              empties the queue
        // The `matter` global: the digital matter network this computer runs. Its stores are the Storage Units,
        // crates and tanks linked into the computer.
        //   matter.stores          how many stores are on the network
        //   matter.stock()         everything held, as a table: kind = amount
        //   matter.count(kind)     how much of one kind
        //   matter.claim(link)     that link in is an intake or outlet, not a store (say it every tick)
        //   matter.send(kind, n, link)   up to n of a kind out of the stores into that block; returns how much went
        //   matter.take(link, n)   up to n of whatever that block holds into the stores; returns how much came
        public class MatterApi
        {
            readonly Context c;
            public MatterApi(Context context) { c = context; }
            public int stores => Machines.StoresOf(c.Host as LuaComputer).Count;
            public MoonSharp.Interpreter.Table stock()
            {
                var table = new MoonSharp.Interpreter.Table(null);   // no owner: any script may hold it
                foreach (var pair in Machines.StockOf(c.Host as LuaComputer)) table[pair.Key] = pair.Value;
                return table;
            }
            ICommand Linked(double link)
            {
                if (!(c.Host is LuaComputer host)) return null;
                var ins = host.Inputs;
                var i = (int)link - 1;
                return i >= 0 && i < ins.Count ? ins[i] : null;
            }

            // An intake or outlet connector takes a link in for itself: that block stops being a store.
            public void claim(double link) => Machines.Claim(c.Host as LuaComputer, (int)link);
            // Out of the network into the block in that link in; returns how much went.
            public double send(string kind, double count, double link) => Machines.Send(c.Host as LuaComputer, kind, count, Linked(link));
            // Into the network from the block in that link in; returns how much came.
            public double take(double link, double most) => Machines.Take(c.Host as LuaComputer, Linked(link), most);

            public double count(string kind)
            {
                if (kind == null) return 0;
                return Machines.StockOf(c.Host as LuaComputer).TryGetValue(kind.Trim(), out var held) ? held : 0;
            }
        }

        public class MachinesApi
        {
            readonly Context c;
            public MachinesApi(Context context) { c = context; }

            bool Find(double link, out AssemblerCommandData a)
            {
                a = default(AssemblerCommandData);
                if (!(c.Host is LuaComputer host)) return false;
                var ins = host.Inputs;
                var i = (int)link - 1;
                return i >= 0 && i < ins.Count && Machines.Assembler(ins[i], out a);
            }

            public string status(double link)
            {
                if (!Find(link, out var a)) return null;
                switch (a.debugState)
                {
                    case AssemblerCommandData.DebugState.crafting: return "building";
                    case AssemblerCommandData.DebugState.missingComponents: return "waiting for parts";
                    case AssemblerCommandData.DebugState.entityStalled: return "stalled";
                    case AssemblerCommandData.DebugState.turnedOff: return "off";
                    default: return "idle";
                }
            }

            public bool queued(double link) => Find(link, out var a) && StorageCommon.CONTEXT.GetStorageData(a.queueStorageId).rootItemId != 0;

            public bool build(double link, string what, double count)
            {
                if (!Find(link, out var a)) return false;
                var id = Machines.SchematicId(what);
                return id >= 0 && Machines.Enqueue(a, id, count);
            }

            public bool clear(double link)
            {
                if (!Find(link, out var a)) return false;
                for (int n = 0; n < 64; n++)
                {
                    var root = StorageCommon.CONTEXT.GetStorageData(a.queueStorageId).rootItemId;
                    if (root == 0) break;
                    StorageCommon.PopupItemQuantityAndRelease(a.queueStorageId, root, 1000000f, StorageCommon.CONTEXT);
                }
                return true;
            }
        }
    }
}
