using System.Collections.Generic;
using System.Linq;
using Manager;
using UnityEngine;
using VoxelEngine;

namespace EvoCore
{
    // Rotors and hinges in real angles and directions (Computer rules, 2026-11-14). A link carries 0 to 1 across a
    // joint's range, and the joint glides to the latest value at its own speed, so nothing here moves a joint: it
    // only works out which 0-to-1 value an angle or a direction means for each joint on a link out.
    //  - An angle (degrees) is the joint's own angle, as its settings window shows it; a joint set to reversed goes
    //    the other way, so a mirrored pair on one link out stays mirrored.
    //  - A direction is one number, as a colour is: a bearing and an elevation against the ship (Pack). Each joint on
    //    the link out turns as far towards it as its one axis lets it. A hinge tips its top to face it; a rotor that
    //    carries a hinge on the same link out turns that hinge square to it, so the two together point at it; a
    //    rotor alone turns its forward mark to it.
    public static class JointAim
    {
        // bearing 0 is the ship's nose, clockwise seen from above, 0 to 360; elevation is up from the deck, -90 to 90.
        // Both to a hundredth of a degree. Below zero is "no direction": the joints stay where they are.
        public static double Pack(double bearing, double elevation)
        {
            var b = System.Math.Round(Mathf.Repeat((float)bearing, 360f) * 100.0) % 36000;
            var e = System.Math.Round((Mathf.Clamp((float)elevation, -90f, 90f) + 90.0) * 100.0);
            return b * 100000.0 + e;
        }

        public static Vector3 Unpack(double packed)
        {
            var b = (float)(System.Math.Floor(packed / 100000.0) / 100.0) * Mathf.Deg2Rad;
            var e = (float)(packed % 100000.0 / 100.0 - 90.0) * Mathf.Deg2Rad;
            return new Vector3(Mathf.Sin(b) * Mathf.Cos(e), Mathf.Sin(e), Mathf.Cos(b) * Mathf.Cos(e));
        }

        // A direction in the world, against the ship: bearing and elevation in degrees.
        public static Vector2 Against(ParentEntity ship, Vector3 world)
        {
            var d = ship.transform.InverseTransformDirection(world.normalized);
            var bearing = Mathf.Atan2(d.x, d.z) * Mathf.Rad2Deg;
            return new Vector2(bearing < 0f ? bearing + 360f : bearing, Mathf.Asin(Mathf.Clamp(d.y, -1f, 1f)) * Mathf.Rad2Deg);
        }

        // Towards the system's star, which sits at the system's origin (as the game's solar panels take it).
        public static bool Sun(ParentEntity ship, out Vector3 world)
        {
            world = Vector3.zero;
            if (ship == null) return false;
            var p = ship.SkyTransform.SystemPosition;
            var to = new Vector3(-(float)p.x, -(float)p.y, -(float)p.z);
            if (to.sqrMagnitude < 1f) return false;
            world = to.normalized;
            return true;
        }

        static void Send(RotatorSystem joint, float state)
        {
            if (float.IsNaN(state) || Mathf.Abs(joint.State - state) < 1e-4f) return;
            if (Anim.Holding(joint)) return;   // a playing clip has it
            LuaComputer.Send(joint, state);
        }

        // The joint's own angle, in degrees: clamped to its range, or wrapped on a full circle.
        public static void Angle(IEnumerable<ICommand> targets, double degrees)
        {
            foreach (var joint in targets.OfType<RotatorSystem>()) Send(joint, joint.ComputeStateFromAngle((float)degrees));
        }

        public static void Aim(LuaComputer computer, List<ICommand> targets, double packed)
        {
            var ship = computer.brickCoord.entity?.Parent;
            if (packed < 0 || ship == null) return;
            var world = ship.transform.TransformDirection(Unpack(packed));
            var joints = targets.OfType<RotatorSystem>().Where(j => j.brickCoord.entity != null && j.ChildrenEntity != null).ToList();
            foreach (var joint in joints)
            {
                var axis = joint.brickCoord.entity.transform.rotation * joint.LocalAxis;
                var flat = Vector3.ProjectOnPlane(world, axis);
                if (flat.sqrMagnitude < 1e-4f) continue;   // straight along its axis: no turn brings it closer
                var now = joint.CurrentAngle;
                float turn;
                var carried = joints.FirstOrDefault(h => h != joint && h.brickCoord.entity.transform.IsChildOf(joint.ChildrenEntity.transform));
                if (carried != null)
                {
                    // The way the carried joint tips. Either side will do (it tips both ways): the nearer one.
                    var tips = Vector3.Cross(carried.brickCoord.entity.transform.rotation * carried.LocalAxis, axis);
                    if (tips.sqrMagnitude < 1e-4f) continue;   // the two axes are in line
                    turn = Vector3.SignedAngle(tips, flat, axis);
                    if (turn > 90f) turn -= 180f; else if (turn < -90f) turn += 180f;
                }
                else
                {
                    var mark = Quaternion.AngleAxis(now, axis) * (joint.brickCoord.entity.transform.rotation * joint.LocalUpAxis);
                    turn = Vector3.SignedAngle(mark, flat, axis);
                }
                // A joint with ends takes the angle nearest the middle of its range, so a way it can't reach stops at the
                // end on that side, not at the far end by going round the back.
                var to = now + turn;
                float low = joint.saveData.minimumAngle, high = joint.saveData.maximumAngle, middle = (low + high) / 2f;
                if (Mathf.Abs(high - low) <= 350f) to = middle + Mathf.DeltaAngle(middle, to);
                var state = joint.ComputeStateFromAngle(to);
                // ComputeStateFromAngle reads the angle unreversed; the joint's state runs the other way when reversed.
                Send(joint, joint.saveData.isReversed ? 1f - state : state);
            }
        }
    }
}
