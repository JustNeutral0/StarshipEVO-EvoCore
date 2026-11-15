using System.Collections.Generic;
using System.Linq;
using Game;
using Manager;
using UnityEngine;
using VoxelEngine;

namespace EvoCore
{
    // Test rig for the animation core, used through DevBridge only: a construct of its own, a few metres ahead, with
    // three hulls in a row, a rotator, a piston and a hinge standing on them, and a Lua Computer labelled "animtest"
    // running scripts\animtest.lua (written by Build). Wire() tags the computer once the game has made its command.
    public static class AnimRig
    {
        const string Name = "EvoCore Anim Rig", FloorName = "EvoCore Anim Floor", Label = "animtest";
        static ParentEntity rig;

        const string Script =
@"-- EvoCore's animation test rig: two poses from the joints' ends, a looping clip between them.
local all = anim.joints()
print(#all .. ' joint(s): ' .. (all[1] and all[1].name or '-'))
for _, j in ipairs(all) do anim.set(j.name, 0) end
anim.capture('low')
for _, j in ipairs(all) do anim.set(j.name, 1) end
anim.capture('high')
anim.clip('sway', { {0, 'low'}, {1.5, 'high', 'smooth'}, {3, 'low', 'smooth'} }, true)
anim.play('sway')
";

        public static string Build(float ahead)
        {
            if (rig != null) return "a rig already exists; Remove() first";
            var player = Dependency.PlayerManager;
            var view = Dependency.RenderPipeline.playerCamera.transform;
            var flatForward = Vector3.ProjectOnPlane(view.forward, view.up).normalized;
            var origin = view.position + flatForward * ahead - view.up * 1.5f;
            rig = player.NetworkSetup.ServerCreateEntity(Hull(0), new WorldTransform(origin, Quaternion.LookRotation(-flatForward, view.up)), EntityType.spaceship);
            if (rig == null) return "the game didn't create an entity (not the server?)";
            rig.EntityName = rig.name = Name;
            Put(Hull(-1)); Put(Hull(1)); Put(Hull(-2)); Put(Hull(2));
            Put(Part(TabMechanism.ROTATOR, -64));
            Put(Part(TabMechanism.PISTON, -32));
            Put(Part(TabMechanism.HINGE, 32));
            Put(Part(Brick.BRICK_INDEX[LuaComputerBlock.BrickId], 64));
            System.IO.File.WriteAllText(System.IO.Path.Combine(Lua.ScriptsDir, Label + ".lua"), Script);
            return $"built {Name} {ahead} m ahead; call Wire() in a few seconds";

            void Put(BrickInstanceData brick) =>
                player.NetworkedBuilder.LocalVoxelAction(new VoxelActionData { type = VoxelActionType.build, brickData = brick, entityID = rig.ID });
        }

        public static string Wire()
        {
            if (rig == null) return "no rig";
            var computer = CommandManager.commands.Datas.OfType<LuaComputer>().FirstOrDefault(c => c.brickCoord.entity?.Parent == rig);
            if (computer == null) return "no computer yet";
            rig.BrickCount.SetTag(computer.brickCoord, Label);
            Lua.RescanSoon();
            return "tagged; joints: " + string.Join(", ", Anim.Joints(rig).Select(j => $"{j.Name} {j.Value:0.00}").ToArray());
        }

        // Opens the rig's computer on the Computer screen's Anim tab (finds the rig by name after a restart).
        public static string Open()
        {
            var computer = CommandManager.commands.Datas.OfType<LuaComputer>()
                .FirstOrDefault(c => c.brickCoord.entity?.Parent != null && c.brickCoord.entity.Parent.EntityName == Name);
            if (computer == null) return "no rig computer";
            rig = computer.brickCoord.entity.Parent;
            Lua.OpenComputer(computer);
            Graphs.Canvas.ShowAnim();
            return "opened";
        }

        // Puts a gait test program on the rig's computer: "sway" walked by distance, "mid" standing, "high" in the air,
        // "low" for landing.
        const string GaitScript =
@"-- EvoCore's gait test: the sway clip walked from the rig's own movement.
anim.stop()
local all = anim.joints()
for _, j in ipairs(all) do anim.set(j.name, 0) end
anim.capture('low')
for _, j in ipairs(all) do anim.set(j.name, 1) end
anim.capture('high')
for _, j in ipairs(all) do anim.set(j.name, 0.5) end
anim.capture('mid')
anim.clip('sway', { {0, 'low'}, {1.5, 'high', 'smooth'}, {3, 'low', 'smooth'} }, true)
anim.gait{ idle = 'mid', walk = 'sway', stride = 2, fall = 'high', land = 'low', land_speed = 4, reach = REACH }
print('gait on')
";

        public static string Gait(float reach)
        {
            var computer = Computer();
            if (computer == null) return "no rig computer";
            computer.SetProgram("lua", GaitScript.Replace("REACH", reach.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            Lua.RescanSoon();
            return "gait program stored";
        }

        // A deck to walk on (the test save is in orbit): 12 by 32 hulls just under the rig, reaching away behind it.
        public static string Floor()
        {
            if (Computer() == null) return "no rig";
            var player = Dependency.PlayerManager;
            var t = rig.TransformData;
            var origin = t.LocalToWorld(new Vector3(0f, -1.3f, 0f));
            var floor = player.NetworkSetup.ServerCreateEntity(Hull(0), new WorldTransform(origin, t.rotation), EntityType.spaceship);
            if (floor == null) return "the game didn't create an entity";
            floor.EntityName = floor.name = FloorName;
            for (int x = -6; x <= 6; x++)
                for (int z = -30; z <= 2; z++)
                    if (x != 0 || z != 0)
                    {
                        var brick = Hull(x);
                        brick.gridPosition = new Vector3i(32 * x, 0, 32 * z);
                        player.NetworkedBuilder.LocalVoxelAction(new VoxelActionData { type = VoxelActionType.build, brickData = brick, entityID = floor.ID });
                    }
            return "floor built";
        }

        // Pushes the rig along its front at a speed for some seconds, or throws it up (DevBridge can't drive it).
        static float pushSpeed, pushUntil, spinRate, spinUntil;
        static Vector3 lastFront;
        public static string Spin(float degreesPerSecond, float seconds) { spinRate = degreesPerSecond; spinUntil = Time.time + seconds; return "spinning"; }
        public static string Push(float speed, float seconds) { pushSpeed = speed; pushUntil = Time.time + seconds; return "pushing"; }

        public static string Hop(float upSpeed)
        {
            if (rig == null || rig.Rigidbody == null) return "no rig";
            var up = -rig.Rigidbody.rigidbody.Data.previousGravityVector.normalized;
            rig.Rigidbody.rigidbody.AddForce(rig.Rigidbody.Mass * upSpeed / Mathf.Max(Time.deltaTime, 0.005f) * up);
            return "hopped";
        }

        internal static void Tick()
        {
            if (rig == null || rig.Rigidbody == null) return;
            var body = rig.Rigidbody.rigidbody;
            var t = rig.TransformData;
            if (Time.time < spinUntil)
            {
                // A couple: equal and opposite pushes ahead of and behind the middle, steering the yaw rate.
                var facing = t.rotation * Vector3.forward;
                var rate = lastFront == Vector3.zero ? 0f : Vector3.SignedAngle(lastFront, facing, t.rotation * Vector3.up) / Mathf.Max(Time.deltaTime, 0.001f);
                lastFront = facing;
                var push = rig.Rigidbody.Mass * 2f * (spinRate - rate) * Mathf.Deg2Rad;
                var middle = rig.ParentBounds.center;
                body.AddForceAtSystemPosition(push * (t.rotation * Vector3.right), t.LocalToSystem(middle + Vector3.forward));
                body.AddForceAtSystemPosition(-push * (t.rotation * Vector3.right), t.LocalToSystem(middle - Vector3.forward));
            }
            if (Time.time > pushUntil) return;
            var up = -rig.Rigidbody.rigidbody.Data.previousGravityVector.normalized;
            var front = Vector3.ProjectOnPlane(rig.TransformData.rotation * Vector3.forward, up).normalized;
            var v = Vector3.ProjectOnPlane(rig.Rigidbody.LinearVelocity, up);
            rig.Rigidbody.rigidbody.AddForce(rig.Rigidbody.Mass * 4f * (front * pushSpeed - v));
        }

        static LuaComputer Computer()
        {
            var computer = CommandManager.commands.Datas.OfType<LuaComputer>()
                .Where(c => c.brickCoord.entity?.Parent != null && c.brickCoord.entity.Parent.EntityName == Name)
                .OrderBy(c => c.ScriptName == Label ? 0 : 1).FirstOrDefault();
            if (computer != null) rig = computer.brickCoord.entity.Parent;
            return computer;
        }

        // Ports test (Ports.cs): a second computer, "talker", in the middle of the rig. PortsPlace() puts it there;
        // PortsWire() links animtest -> talker and a joint -> talker, gives both programs that talk over a two-way
        // "nav" channel (and use input and output ports), and sets the ports; PortsReport() reads it all back.
        const string TalkerLabel = "talker";

        const string PortsA =
@"ports.declare{ channels = {'nav'}, outputs = {'poke'} }
local n = 0
rate = 1
function tick(dt)
  n = n + 1
  ports.send('nav', { n = n, text = 'hello' })
  outputs.set('poke', n % 2)
end
function on_message(port, msg) print('A got ' .. port .. ' ack ' .. tostring(msg.ack)) end
";

        const string PortsB =
@"ports.declare{ channels = {'nav'}, inputs = {'angle', 'pokein'} }
function on_message(port, msg)
  print(string.format('B got %s n=%d %s angle=%.2f poke=%d', port, msg.n, msg.text, inputs.get('angle'), inputs.get('pokein')))
  ports.send(port, { ack = msg.n })
end
";

        public static string PortsPlace()
        {
            if (Computer() == null) return "no rig";
            if (Talker() != null) return "talker already there";
            Dependency.PlayerManager.NetworkedBuilder.LocalVoxelAction(new VoxelActionData
            {
                type = VoxelActionType.build, brickData = Part(Brick.BRICK_INDEX[LuaComputerBlock.BrickId], 0), entityID = rig.ID,
            });
            return "placed; PortsWire() in a few seconds";
        }

        static LuaComputer Talker() => CommandManager.commands.Datas.OfType<LuaComputer>()
            .FirstOrDefault(c => rig != null && c.brickCoord.entity?.Parent == rig && c != Computer());

        public static string PortsWire()
        {
            var a = Computer();
            var b = Talker();
            if (a == null || b == null) return "need both computers";
            rig.BrickCount.SetTag(b.brickCoord, TalkerLabel);
            var joint = Anim.Joints(rig).Select(j => (ICommand)j.System).FirstOrDefault(j => j is ICommandLinkSource s && CommandCommon.CanLinkToCommand(s, b));
            if (!a.targets.Contains(b)) CommandCommon.LinkToCommand(a, b, onLoad: false, onInit: false);
            if (joint != null && !b.predecessors.Contains(joint)) CommandCommon.LinkToCommand((ICommandLinkSource)joint, b, onLoad: false, onInit: false);
            a.SetProgram("lua", PortsA);
            b.SetProgram("lua", PortsB);
            Lua.Pair(a, "nav", b, "nav");
            Lua.AssignOut(a, "poke", b);
            Lua.AssignIn(b, "pokein", a, "state");
            if (joint != null) Lua.AssignIn(b, "angle", joint, "state");
            Lua.RescanSoon();
            return $"wired; joint into talker: {(joint != null ? Lua.Describe(joint) : "none could link")}";
        }

        public static string PortsReport()
        {
            var a = Computer();
            var b = Talker();
            if (a == null || b == null) return "need both computers";
            string Map(LuaComputer c) => string.Join("; ", Lua.LinksOf(c).Select(l => $"{l.Kind} {l.Port} -> {Lua.Describe(Lua.TargetOf(c, l))} {l.Extra}").ToArray());
            return $"A ports: {Map(a)}\nB ports: {Map(b)}\nA declared: {Lua.DeclaredOf(a)?.Channels.Count} ch; B declared: {Lua.DeclaredOf(b)?.Inputs.Count} in";
        }

        // Puts the rig back as it was: the animtest program again, the talker removed.
        public static string PortsUndo()
        {
            var a = Computer();
            var b = Talker();
            if (a == null) return "no rig";
            a.SetPorts(null);
            a.SetProgram("lua", Script);
            // The link order test's links to the joints (linking again removes a link).
            foreach (var j in Anim.Joints(rig).Select(x => (ICommand)x.System).Where(x => a.targets.Contains(x)).ToList())
                CommandCommon.LinkToCommand(a, j, onLoad: false, onInit: false);
            if (b != null)
                Dependency.PlayerManager.NetworkedBuilder.LocalVoxelAction(new VoxelActionData { type = VoxelActionType.delete, brickData = b.brickCoord.brickData, entityID = b.brickCoord.entity.ID });
            Lua.RescanSoon();
            return "animtest restored" + (b != null ? ", talker removed" : "");
        }

        // Link order test: links the rig's computer to its joints in a known order (rotator, piston, hinge) and
        // reports what the computer then calls output 1, 2, 3; LinkOrder() reads it again (after a reload).
        public static string LinkTest()
        {
            var computer = Computer();
            if (computer == null) return "no rig computer";
            var joints = Anim.Joints(rig);
            foreach (var j in new[] { "rotator", "piston", "hinge" }.Select(k => joints.FirstOrDefault(x => x.Kind == k)).Where(x => x != null))
                if (!computer.targets.Contains(j.System) && CommandCommon.CanLinkToCommand(computer, j.System))
                    CommandCommon.LinkToCommand(computer, j.System, onLoad: false, onInit: false);
            return "linked rotator, piston, hinge in that order; " + LinkOrder();
        }

        public static string LinkOrder()
        {
            var computer = Computer();
            if (computer == null) return "no rig computer";
            var kinds = Anim.Joints(rig).ToDictionary(j => (ICommand)j.System, j => j.Kind);
            return "outputs: " + string.Join(", ", computer.Outputs.Select((o, i) => $"{i + 1}={(kinds.TryGetValue(o, out var k) ? k : o.OverTextIndirect)}").ToArray());
        }

        // ---- Angles and directions (JointAim.cs) ----

        static List<RotatorSystem> Rotators() =>
            CommandManager.commands.Datas.OfType<RotatorSystem>().Where(r => r.brickCoord.entity != null && r.brickCoord.entity.Parent == rig).ToList();

        // Puts a second hinge on the rotator's turning part, `y` grid units up it, for the rotor-carries-a-hinge case.
        public static string Stack(int y)
        {
            var rotor = Rotators().FirstOrDefault(r => r.brickCoord.brickData.brickId == TabMechanism.ROTATOR.brickID);
            if (rotor?.ChildrenEntity == null) return "no rotator with a turning part";
            var hinge = Part(TabMechanism.HINGE, 0);
            hinge.gridPosition = new Vector3i(0, y, 0);
            Dependency.PlayerManager.NetworkedBuilder.LocalVoxelAction(new VoxelActionData { type = VoxelActionType.build, brickData = hinge, entityID = rotor.ChildrenEntity.ID });
            return "asked for a hinge on the rotator; JointReport() in a few seconds";
        }

        // Each rotor and hinge: what it stands on, its angle, and which way its top (hinge) or forward mark (rotor)
        // points against the rig, as bearing / elevation.
        public static string JointReport()
        {
            if (rig == null) return "no rig";
            return string.Join("; ", Rotators().Select(r =>
            {
                var hinge = r.brickCoord.brickData.brickId == TabMechanism.HINGE.brickID;
                var on = r.brickCoord.entity is ChildrenEntity ? "on a joint" : "on the hull";
                var axis = r.brickCoord.entity.transform.rotation * r.LocalAxis;
                var points = JointAim.Against(rig, Quaternion.AngleAxis(r.CurrentAngle, axis) * (r.brickCoord.entity.transform.rotation * r.LocalUpAxis));
                var top = r.ChildrenEntity != null ? JointAim.Against(rig, r.ChildrenEntity.transform.up) : Vector2.zero;
                return $"{(hinge ? "hinge" : "rotor")} {on}: {r.CurrentAngle:0.0} deg (state {r.tmpState:0.000} -> {r.State:0.000}), points {points.x:0.0} / {points.y:0.0}, its part's up {top.x:0.0} / {top.y:0.0}";
            }).ToArray());
        }

        // Straight to JointAim, with the rig's rotors and hinges as if on one link out: "all" of them, only those on
        // the "hull", or only those on a "joint".
        public static string Aim(float bearing, float elevation, string which)
        {
            var computer = Computer();
            if (computer == null) return "no rig computer";
            var joints = Rotators().Where(r => which == "all" || (which == "hull") != (r.brickCoord.entity is ChildrenEntity)).Cast<ICommand>().ToList();
            JointAim.Aim(computer, joints, JointAim.Pack(bearing, elevation));
            return $"aimed {joints.Count} joint(s) at {bearing} / {elevation}; " + JointReport();
        }

        public static string Angle(float degrees)
        {
            JointAim.Angle(Rotators().Cast<ICommand>(), degrees);
            return JointReport();
        }

        // The rig's computer runs a circuit from the scripts folder, with the rotor and the hinge it carries on the
        // port out "tracker" and the hull's hinge on the port out "hinge".
        public static string Circuit(string file)
        {
            var computer = Computer();
            var path = System.IO.Path.Combine(Lua.ScriptsDir, file);
            if (computer == null || !System.IO.File.Exists(path)) return "no rig computer or no such file";
            var said = new List<string>();
            foreach (var r in Rotators())
            {
                if (!computer.targets.Contains(r) && CommandCommon.CanLinkToCommand(computer, r)) CommandCommon.LinkToCommand(computer, r, onLoad: false, onInit: false);
                var hullHinge = r.brickCoord.brickData.brickId == TabMechanism.HINGE.brickID && !(r.brickCoord.entity is ChildrenEntity);
                Lua.JoinOut(computer, hullHinge ? "hinge" : "tracker", r);
                said.Add((hullHinge ? "hinge" : "tracker") + (computer.targets.Contains(r) ? "" : " (not linked)"));
            }
            computer.SetProgram("graph", System.IO.File.ReadAllText(path));
            Lua.RescanSoon();
            return "running " + file + "; ports: " + string.Join(", ", said.ToArray());
        }

        // A switch and a sequencer gate on the rig, switch -> sequencer -> the hull hinge, for the converter and the
        // refit: Sequencer(0) places them, Sequencer(1) links them and sets the two values, Sequencer(2) flips the switch.
        public static string Sequencer(int step)
        {
            if (rig == null) return "no rig";
            if (step == 0)
            {
                void Put(BrickInstanceData brick) =>
                    Dependency.PlayerManager.NetworkedBuilder.LocalVoxelAction(new VoxelActionData { type = VoxelActionType.build, brickData = brick, entityID = rig.ID });
                Put(Hull(3)); Put(Hull(-3));
                Put(Part(TabLogic.SWITCH_BUTTON, 96));
                Put(Part(TabLogic.SEQUENCER, -96));
                return "asked for a switch and a sequencer; Sequencer(1) in a few seconds";
            }
            var sw = CommandManager.commands.Datas.OfType<CommandSwitch>().FirstOrDefault(c => c.brickCoord.entity?.Parent == rig);
            var seq = CommandManager.commands.Datas.OfType<CommandSequencerController>().FirstOrDefault(c => c.brickCoord.entity?.Parent == rig);
            var hinge = Rotators().FirstOrDefault(r => r.brickCoord.brickData.brickId == TabMechanism.HINGE.brickID && !(r.brickCoord.entity is ChildrenEntity));
            if (sw == null || seq == null || hinge == null) return "switch, sequencer or hinge not there yet";
            if (step == 1)
            {
                if (!sw.targets.Contains(seq) && CommandCommon.CanLinkToCommand(sw, seq)) CommandCommon.LinkToCommand(sw, seq, false, false);
                if (!seq.targets.Contains(hinge) && CommandCommon.CanLinkToCommand(seq, hinge)) CommandCommon.LinkToCommand(seq, hinge, false, false);
                seq.SetBounds(new CommandSequencerController.SequencerParams { boundA = 0.25f, boundB = 0.8f });
            }
            else sw.Activate(false, Dependency.PlayerManager, sw.State > 0.5f ? 0f : 1f);
            return $"switch {sw.State:0.##} -> sequencer {seq.State:0.###} (off {seq.sequencerParams.boundA}, on {seq.sequencerParams.boundB}) -> hinge target {hinge.State:0.###}, now {hinge.tmpState:0.###}; " +
                   $"linked {sw.targets.Contains(seq)} / {seq.targets.Contains(hinge)}";
        }

        public static string Sun() =>
            rig == null ? "no rig" : JointAim.Sun(rig, out var to) ? $"sun at {JointAim.Against(rig, to).x:0.0} / {JointAim.Against(rig, to).y:0.0} against the rig" : "no sun direction here";

        public static string Joints() => rig == null ? "no rig" : string.Join(", ", Anim.Joints(rig).Select(j => $"{j.Name} {j.Value:0.00}").ToArray());

        public static string Remove()
        {
            var found = Object.FindObjectsByType<ParentEntity>().Where(e => e.EntityName == Name || e.name == Name || e.EntityName == FloorName || e.name == FloorName).ToList();
            foreach (var e in found) BlockEntityManager.instance.RemoveAndDestroy(e, removeFromLocationMapping: true);
            rig = null;
            return $"removed {found.Count}";
        }

        static BrickInstanceData Hull(int x) => new BrickInstanceData
        {
            brickId = (ushort)TabHull.HULL_A.ItemID,
            gridPosition = new Vector3i(32 * x, 0, 0),
            color = TabHull.HULL_A.defaultPaint,
            rotation = Quaternion.identity.ToByte(),
            healthScore = byte.MaxValue,
            gridLevel = 3,
        };

        // Parts stand on the hulls' top face, 16 units (half a metre) up, as in LuaRig.
        static BrickInstanceData Part(Brick brick, int x) => new BrickInstanceData
        {
            brickId = (ushort)brick.ItemID,
            gridPosition = new Vector3i(x, 16, 0),
            color = brick.defaultPaint,
            rotation = Quaternion.identity.ToByte(),
            healthScore = byte.MaxValue,
            gridLevel = (byte)brick.gridLevel,
        };
    }
}
