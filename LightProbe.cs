using System.Collections.Generic;
using System.Linq;
using Game;
using Manager;
using UnityEngine;
using VoxelEngine;

namespace EvoCore
{
    // A probe (2026-11-14), used through DevBridge only: can EvoCore drive a light's colour itself, as the game's RGB
    // gate does? The gate takes a slot in the game's table of colours (MaterialDynamicData.RegisterVector), writes its
    // colour there, and points each linked light at the slot (LightCommandData.ReassignPixelDataPointer). All of that
    // is ordinary code, so this does the same by hand on a rig of its own: five hulls with three glow tiles.
    //   Build(ahead), then Colour(tile, r, g, b) or Fade(tile, r, g, b, speed) with tile 0..2 and colours 0..255;
    //   Report() says where each tile points; Reset(tile) gives it back its own colour; Remove() takes the rig away.
    public static class LightProbe
    {
        const string Name = "EvoCore Light Probe";
        static readonly Dictionary<int, int> slots = new Dictionary<int, int>();   // tile -> our colour slot

        static ParentEntity Ship() => Object.FindObjectsByType<ParentEntity>().FirstOrDefault(e => e.EntityName == Name);

        public static string Build(float ahead)
        {
            if (Ship() != null) return "a light probe already exists";
            var player = Dependency.PlayerManager;
            var view = Dependency.RenderPipeline.playerCamera.transform;
            // Straight ahead of the camera with its top turned to it, so the tiles are in view wherever the player looks.
            var origin = view.position + view.forward * ahead;
            var rig = player.NetworkSetup.ServerCreateEntity(Hull(0), new WorldTransform(origin, Quaternion.LookRotation(view.up, -view.forward)), EntityType.spaceship);
            if (rig == null) return "the game didn't create an entity";
            rig.EntityName = rig.name = Name;
            void Put(BrickInstanceData b) => player.NetworkedBuilder.LocalVoxelAction(new VoxelActionData { type = VoxelActionType.build, brickData = b, entityID = rig.ID });
            Put(Hull(-1)); Put(Hull(1)); Put(Hull(-2)); Put(Hull(2));
            Put(Tile(-32)); Put(Tile(0)); Put(Tile(32));
            // For the colour wire: a Lua Computer, and a switch -> logic gate -> RGB gate chain for the converter.
            Put(Part(Brick.BRICK_INDEX[LuaComputerBlock.BrickId], 64, 0));
            Put(Part(TabLogic.SWITCH_BUTTON, -64, -10)); Put(Part(TabLogic.LOGIC_GATE, -64, 0)); Put(Part(TabLogic.RGB_GATE, -64, 10));
            // A second, plain chain for the refit to compare: switch -> logic gate -> indicator light.
            Put(Part(TabLogic.SWITCH_BUTTON, 64, -30)); Put(Part(TabLogic.LOGIC_GATE, 64, -20)); Put(Part(TabLogic.COMMAND_INDICATOR, 64, -10));
            return $"built {Name} {ahead} m ahead: three glow tiles, a computer and an RGB gate chain; Wire() in a few seconds";
        }

        // The rig's glow tiles, left to right. A light's command is a copy of its data, made afresh on each ask.
        static List<LightCommandData> Tiles()
        {
            var list = new List<(int x, LightCommandData light)>();
            var rig = Ship();
            if (rig == null) return new List<LightCommandData>();
            foreach (var entity in rig.GetComponentsInChildren<VoxelEntity>())
                for (int i = 0; i < entity.Bricks.brickIds.Length; i++)
                {
                    ICommand c = null;
                    try
                    {
                        var data = entity.Bricks.GetBrickData(i);
                        if (data.brickId == TabConstructionBrick.GLOW_TILE.ItemID) c = new BrickCoord(entity.ID, data).Command;
                    }
                    catch { }
                    if (c is LightCommandData light) list.Add((light.brickCoord.brickData.gridPosition.x, light));
                }
            return list.OrderBy(t => t.x).Select(t => t.light).ToList();
        }

        // The rig's block of a kind: the one on the RGB chain's side (x below 0), or with `plain` the plain chain's.
        static T On<T>(bool plain = false) where T : class, ICommand =>
            CommandManager.commands.Datas.OfType<T>().Where(c => c.brickCoord.entity?.Parent?.EntityName == Name)
                .OrderBy(c => plain ? -c.brickCoord.brickData.gridPosition.x : c.brickCoord.brickData.gridPosition.x).FirstOrDefault();

        static ICommand RgbGate()
        {
            var rig = Ship();
            if (rig == null) return null;
            foreach (var entity in rig.GetComponentsInChildren<VoxelEntity>())
                for (int i = 0; i < entity.Bricks.brickIds.Length; i++)
                    try
                    {
                        var data = entity.Bricks.GetBrickData(i);
                        if (data.brickId == TabLogic.RGB_GATE.ItemID && new BrickCoord(entity.ID, data).Command is RGBControllerCommandData gate) return gate;
                    }
                    catch { }
            return null;
        }

        static string Link(ICommand from, ICommand to)
        {
            from = from.brickCoord.Command ?? from; to = to.brickCoord.Command ?? to;
            if (!(from is ICommandLinkSource s)) return "not a link source";
            if (s.targets.Contains(to)) return "linked already";
            if (!CommandCommon.CanLinkToCommand(s, to)) return "the game refuses";
            CommandCommon.LinkToCommand(s, to, false, false);
            return "linked";
        }

        // The computer to tiles 1 and 2 (links out 1 and 2); the switch through the logic gate and the RGB gate
        // (red to green, 4 s) to tile 0.
        public static string Wire()
        {
            var tiles = Tiles();
            var pc = On<LuaComputer>(); var sw = On<CommandSwitch>(); var gate = On<CommandLogic>(); var rgb = RgbGate();
            if (tiles.Count < 3 || pc == null || sw == null || gate == null || rgb == null)
                return $"not all there yet: {tiles.Count} tile(s), computer {pc != null}, switch {sw != null}, gate {gate != null}, rgb {rgb != null}";
            var field = HarmonyLib.AccessTools.Field(typeof(RGBControllerCommandData), "gateData");
            object boxed = rgb;
            field.SetValue(boxed, new RGBControllerCommandData.RGBGateData
            {
                colorsNb = 2, duration = 4f, gain = 1f, IsLoop = true,
                color1 = new Color32(255, 0, 0, 0), color2 = new Color32(0, 255, 0, 0),
            });
            ((ICommandData)boxed).PushItself();
            var sw2 = On<CommandSwitch>(true); var gate2 = On<CommandLogic>(true); var light = On<CommandIndicator>();
            var plain = sw2 == null || gate2 == null || light == null || sw2 == sw || gate2 == gate ? "plain chain not there"
                : $"switch 2 -> gate 2: {Link(sw2, gate2)}; gate 2 -> light: {Link(gate2, light)}";
            return $"computer -> tile 1: {Link(pc, tiles[1])}; computer -> tile 2: {Link(pc, tiles[2])}; switch -> gate: {Link(sw, gate)}; " +
                   $"gate -> rgb: {Link(gate, rgb)}; rgb -> tile 0: {Link(rgb, tiles[0])}; {plain}";
        }

        // Puts a circuit from the scripts folder on the rig's computer.
        public static string Program(string file)
        {
            var pc = On<LuaComputer>();
            var path = System.IO.Path.Combine(Lua.ScriptsDir, file);
            if (pc == null || !System.IO.File.Exists(path)) return "no computer or no such file";
            pc.SetProgram("graph", System.IO.File.ReadAllText(path).Replace("\r\n", "\n"));
            Lua.RescanSoon();
            return "put " + file + " on the rig's computer";
        }

        public static string Press(float value)
        {
            var sw = On<CommandSwitch>();
            if (sw == null) return "no switch";
            sw.Activate(false, Dependency.PlayerManager, value);
            return $"switch {sw.State}, gate {On<CommandLogic>()?.State}, rgb {RgbGate()?.State}";
        }

        static int Slot(int tile)
        {
            if (!slots.TryGetValue(tile, out var id)) slots[tile] = id = MaterialDynamicData.RegisterVector().id;
            return id;
        }

        public static string Colour(int tile, int r, int g, int b)
        {
            var tiles = Tiles();
            if (tile < 0 || tile >= tiles.Count) return $"no tile {tile} ({tiles.Count} found)";
            var id = Slot(tile);
            MaterialDynamicData.RemoveTargetVector(id);
            MaterialDynamicData.VectorDynDatas[id] = new Color32((byte)r, (byte)g, (byte)b, 0).ToVector4();
            tiles[tile].ReassignPixelDataPointer(true, id);
            return $"tile {tile} points at slot {id}, set to {MaterialDynamicData.VectorDynDatas[id]}";
        }

        public static string Fade(int tile, int r, int g, int b, float speed)
        {
            var tiles = Tiles();
            if (tile < 0 || tile >= tiles.Count) return $"no tile {tile} ({tiles.Count} found)";
            var id = Slot(tile);
            tiles[tile].ReassignPixelDataPointer(true, id);
            MaterialDynamicData.AddTargetVector(id, new Color32((byte)r, (byte)g, (byte)b, 0).ToVector4(), speed);
            return $"tile {tile} fading in slot {id}, now {MaterialDynamicData.VectorDynDatas[id]}";
        }

        public static string Reset(int tile)
        {
            var tiles = Tiles();
            if (tile < 0 || tile >= tiles.Count) return $"no tile {tile} ({tiles.Count} found)";
            tiles[tile].ReassignPixelDataPointer(false, 0);
            if (slots.TryGetValue(tile, out var id))
            {
                MaterialDynamicData.RemoveTargetVector(id);
                MaterialDynamicData.VectorDynDatas.ReleaseId(id);
                slots.Remove(tile);
            }
            return $"tile {tile} has its own colour again";
        }

        public static string Report() =>
            Ship() == null ? "no rig" : string.Join("; ", Tiles().Select((t, i) =>
                $"tile {i}: state {t.State:0.##}, own slot {t.PixelDataPointer.id} = {MaterialDynamicData.VectorDynDatas[t.PixelDataPointer.id]}" +
                (slots.TryGetValue(i, out var id) ? $", our slot {id} = {MaterialDynamicData.VectorDynDatas[id]}" : "")).ToArray());

        public static string Remove()
        {
            var rig = Ship();
            if (rig == null) return "no rig";
            foreach (var id in slots.Values) { MaterialDynamicData.RemoveTargetVector(id); MaterialDynamicData.VectorDynDatas.ReleaseId(id); }
            slots.Clear();
            BlockEntityManager.instance.RemoveAndDestroy(rig, removeFromLocationMapping: true);
            return "removed";
        }

        static BrickInstanceData Hull(int x) => new BrickInstanceData
        {
            brickId = (ushort)TabHull.HULL_A.ItemID, gridPosition = new Vector3i(32 * x, 0, 0), color = TabHull.HULL_A.defaultPaint,
            rotation = Quaternion.identity.ToByte(), healthScore = byte.MaxValue, gridLevel = 3,
        };

        static BrickInstanceData Part(Brick brick, int x, int z) => new BrickInstanceData
        {
            brickId = (ushort)brick.ItemID, gridPosition = new Vector3i(x, 32, z), color = brick.defaultPaint,
            rotation = Quaternion.identity.ToByte(), healthScore = byte.MaxValue, gridLevel = (byte)brick.gridLevel,
        };

        static BrickInstanceData Tile(int x) => new BrickInstanceData
        {
            brickId = (ushort)TabConstructionBrick.GLOW_TILE.ItemID, gridPosition = new Vector3i(x, 32, 0), color = TabConstructionBrick.GLOW_TILE.defaultPaint,
            rotation = Quaternion.identity.ToByte(), healthScore = byte.MaxValue, gridLevel = 3,   // a metre across, on the hull's top (origins are bottom centres)
        };
    }
}
