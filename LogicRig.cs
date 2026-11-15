using System.Linq;
using Game;
using Manager;
using UnityEngine;
using VoxelEngine;

namespace EvoCore
{
    // Test rig for the logic converter and refit, used through DevBridge only: a construct a way ahead with five hulls
    // and on them a Switch -> Logic Gate (OR) -> Timer Gate (0.1 s) -> Indicator Light chain, plus a Lua Computer.
    // Build(ahead), then Wire() once the blocks exist; Press() flips the switch, State() reads the chain.
    public static class LogicRig
    {
        const string Name = "EvoCore Logic Rig";

        public static string Build(float ahead)
        {
            if (Ship() != null) return "a logic rig already exists";
            var player = Dependency.PlayerManager;
            var view = Dependency.RenderPipeline.playerCamera.transform;
            var flat = Vector3.ProjectOnPlane(view.forward, view.up).normalized;
            var origin = view.position + flat * ahead - view.up * 1.5f;
            var rig = player.NetworkSetup.ServerCreateEntity(Hull(0), new WorldTransform(origin, Quaternion.LookRotation(-flat, view.up)), EntityType.spaceship);
            if (rig == null) return "the game didn't create an entity";
            rig.EntityName = rig.name = Name;
            void Put(BrickInstanceData b) => player.NetworkedBuilder.LocalVoxelAction(new VoxelActionData { type = VoxelActionType.build, brickData = b, entityID = rig.ID });
            Put(Hull(-1)); Put(Hull(1)); Put(Hull(-2)); Put(Hull(2));
            Put(Part(TabLogic.SWITCH_BUTTON, -64));
            Put(Part(TabLogic.LOGIC_GATE, -32));
            Put(Part(TabLogic.TIMER_GATE, 0));
            Put(Part(TabLogic.COMMAND_INDICATOR, 32));
            Put(Part(Brick.BRICK_INDEX[LuaComputerBlock.BrickId], 64));
            return $"built {Name} {ahead} m ahead; Wire() in a few seconds";
        }

        static ParentEntity Ship() => Object.FindObjectsByType<ParentEntity>().FirstOrDefault(e => e.EntityName == Name);

        static T On<T>() where T : class, ICommand =>
            CommandManager.commands.Datas.OfType<T>().FirstOrDefault(c => c.brickCoord.entity?.Parent?.EntityName == Name);

        public static string Wire()
        {
            var sw = On<CommandSwitch>(); var gate = On<CommandLogic>(); var timer = On<CommandDelay>(); var light = On<CommandIndicator>();
            if (sw == null || gate == null || timer == null || light == null) return "blocks not all there yet";
            void L(ICommand a, ICommand b) { if (a is ICommandLinkSource s && !s.targets.Contains(b) && CommandCommon.CanLinkToCommand(s, b)) CommandCommon.LinkToCommand(s, b, false, false); }
            L(sw, gate); L(gate, timer); L(timer, light);
            return "wired: switch -> gate -> timer -> light";
        }

        // A second switch that the timer sets and the gate reads (a latch, as on CX-036 Hyperion): the refit's case
        // of a block the logic both reads and drives. Latch(0) places it, Latch(1) links it, Latch(2) flips the
        // first switch, Latch(3) the second; any step reports.
        public static string Latch(int step)
        {
            var rig = Ship();
            if (rig == null) return "no rig";
            if (step == 0)
            {
                void Put(BrickInstanceData b) => Dependency.PlayerManager.NetworkedBuilder.LocalVoxelAction(new VoxelActionData { type = VoxelActionType.build, brickData = b, entityID = rig.ID });
                Put(Hull(-3));
                Put(Part(TabLogic.SWITCH_BUTTON, -96));
                return "asked for a second switch; Latch(1) in a few seconds";
            }
            var switches = CommandManager.commands.Datas.OfType<CommandSwitch>().Where(c => c.brickCoord.entity?.Parent == rig)
                .OrderByDescending(c => c.brickCoord.brickData.gridPosition.x).ToList();
            var gate = On<CommandLogic>(); var timer = On<CommandDelay>(); var light = On<CommandIndicator>(); var pc = On<LuaComputer>();
            if (switches.Count < 2 || gate == null || timer == null) return "blocks not all there yet";
            ICommand first = switches[0], second = switches[1];
            void L(ICommand a, ICommand b) { if (a is ICommandLinkSource s && !s.targets.Contains(b) && CommandCommon.CanLinkToCommand(s, b)) CommandCommon.LinkToCommand(s, b, false, false); }
            if (step == 1) { L(timer, second); L(second, gate); }
            if (step == 2) first.Activate(false, Dependency.PlayerManager, first.State > 0.5f ? 0f : 1f);
            if (step == 3) second.Activate(false, Dependency.PlayerManager, second.State > 0.5f ? 0f : 1f);
            return $"first {first.State:0.##} second {second.State:0.##} gate {gate.State:0.##} timer {timer.State:0.##} light {light?.State:0.##} | " +
                   $"second {Lua.KeyOf(second)} " + (pc == null ? "no computer" : $"into computer {pc.predecessors.Contains(second)}, computer into it {pc.targets.Contains(second)}");
        }

        public static string Press()
        {
            var sw = On<CommandSwitch>();
            if (sw == null) return "no switch";
            sw.Activate(false, Dependency.PlayerManager, 1f);
            return "switch now " + sw.State;
        }

        public static string State()
        {
            var sw = On<CommandSwitch>(); var gate = On<CommandLogic>(); var timer = On<CommandDelay>(); var light = On<CommandIndicator>(); var pc = On<LuaComputer>();
            return $"switch {sw?.State} gate {gate?.State} timer {timer?.State} light {light?.State} | computer {(pc == null ? "none" : pc.HasProgram ? pc.ProgramKind : "no program")}";
        }

        public static string Remove()
        {
            var rig = Ship();
            if (rig == null) return "no rig";
            BlockEntityManager.instance.RemoveAndDestroy(rig, removeFromLocationMapping: true);
            return "removed";
        }

        static BrickInstanceData Hull(int x) => new BrickInstanceData
        {
            brickId = (ushort)TabHull.HULL_A.ItemID, gridPosition = new Vector3i(32 * x, 0, 0), color = TabHull.HULL_A.defaultPaint,
            rotation = Quaternion.identity.ToByte(), healthScore = byte.MaxValue, gridLevel = 3,
        };

        static BrickInstanceData Part(Brick brick, int x) => new BrickInstanceData
        {
            brickId = (ushort)brick.ItemID, gridPosition = new Vector3i(x, 16, 0), color = brick.defaultPaint,
            rotation = Quaternion.identity.ToByte(), healthScore = byte.MaxValue, gridLevel = (byte)brick.gridLevel,
        };
    }
}
