using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace EvoCore
{
    public static partial class Graphs
    {
        // Memory storage (2026-11-13): a whole circuit packed into one program. Everything on it that isn't a link
        // in or out goes into a program file (a chip, in the nodes folder) with a pin for each wire that crossed
        // to a link; the circuit is left with its links and one part, the program, mounted in the smallest memory
        // unit that holds it. The same packing as the editor's "Make chip" (GraphEditor.cs), without the editor.
        // Used by the ship logic converter: a ship's gates and timers don't fit a board as parts, but they do as a
        // program. False (and why): nothing was changed.
        internal static bool PackProgram(Graph g, string name, string help, out string error)
        {
            error = null;
            name = Regex.Replace(name ?? "", @"[^\w\- ]+", "_").Trim();
            if (name == "") { error = "the program needs a name"; return false; }
            if (Types.TryGetValue(name, out var existing) && !(existing.File != null && IsChipFile(existing.File)))
            { error = $"a part is already called \"{name}\""; return false; }

            bool Link(Node n)
            {
                var t = n.Type.Name;
                return t == "input" || t == "output" || t == "port in" || t == "port out" || t == "video out";
            }
            var sel = g.Nodes.Values.Where(n => !Link(n)).Select(n => n.Id).ToList();
            if (sel.Count == 0) { error = "there is nothing between its links to pack"; return false; }
            if (sel.Any(id => g.Nodes[id].Type.Name == "lua")) { error = "a program can't hold a lua part yet"; return false; }
            if (sel.Any(id => string.Equals(g.Nodes[id].Type.Name, name, StringComparison.OrdinalIgnoreCase))) { error = "it already holds this program"; return false; }

            var inSel = new HashSet<int>(sel);
            var program = new Graph { Rate = g.Rate };
            foreach (var id in sel) program.Nodes[id] = g.Nodes[id];
            foreach (var w in g.Wires) if (inSel.Contains(w.fromNode) && inSel.Contains(w.toNode)) program.Wires.Add(w);
            var next = g.Nodes.Keys.Max() + 1;
            float minX = sel.Min(id => g.Nodes[id].X), maxX = sel.Max(id => g.Nodes[id].X), minY = sel.Min(id => g.Nodes[id].Y);
            var taken = new HashSet<string>();
            string Unique(string n) { var u = n; for (int k = 2; !taken.Add(u); k++) u = n + "_" + k; return u; }
            // A pin is named for the link it goes to, where that link has a name.
            string PinFor(Node link, string port)
            {
                var named = link.Settings.TryGetValue("port", out var p) ? p : null;
                named = Regex.Replace(named ?? "", @"\W", "_");   // a port name may hold a hyphen, a pin can't
                return Unique(Regex.IsMatch(named, @"^[A-Za-z_]\w*$") ? named.ToLowerInvariant() : PortName(port));
            }

            // An input pin for each link's output that feeds the program (one pin may feed several parts inside).
            var outerIn = g.Wires.Where(w => !inSel.Contains(w.fromNode) && inSel.Contains(w.toNode)).ToList();
            var inPins = new Dictionary<(int, string), (int id, string pin)>();
            var row = 0;
            foreach (var w in outerIn)
            {
                var key = (w.fromNode, w.fromPort);
                if (!inPins.TryGetValue(key, out var pin))
                {
                    pin = (next++, PinFor(g.Nodes[w.fromNode], w.fromPort));
                    var node = new Node { Id = pin.id, Type = Types["chip in"], X = minX - 320, Y = minY + row++ * 80, Placed = true };
                    node.Settings["name"] = pin.pin;
                    node.Settings["kind"] = PortKind(g.Nodes[w.fromNode], w.fromPort);
                    program.Nodes[pin.id] = node;
                    inPins[key] = pin;
                }
                program.Wires.Add((pin.id, pin.pin, w.toNode, w.toPort, 0));
            }
            // An output pin for each of the program's outputs that goes to a link (one pin may feed several links).
            var outerOut = g.Wires.Where(w => inSel.Contains(w.fromNode) && !inSel.Contains(w.toNode)).ToList();
            var outPins = new Dictionary<(int, string), string>();
            row = 0;
            foreach (var w in outerOut)
            {
                var key = (w.fromNode, w.fromPort);
                if (outPins.ContainsKey(key)) continue;
                var pinName = PinFor(g.Nodes[w.toNode], w.fromPort);
                var node = new Node { Id = next++, Type = Types["chip out"], X = maxX + 320, Y = minY + row++ * 80, Placed = true };
                node.Settings["name"] = pinName;
                node.Settings["kind"] = PortKind(g.Nodes[w.fromNode], w.fromPort);
                program.Nodes[node.Id] = node;
                program.Wires.Add((w.fromNode, w.fromPort, node.Id, pinName, 0));
                outPins[key] = pinName;
            }

            var path = Path.Combine(NodesDir, name + ".circuit");
            NodeType type;
            try
            {
                Directory.CreateDirectory(NodesDir);
                var text = $"# help: {help ?? "a packed circuit"}\n" + Write(program, name);
                File.WriteAllText(path, text.Replace("\n", Environment.NewLine));
                type = LoadChip(path, out var why);
                if (type == null) { error = $"the program was saved but won't load: {why}"; return false; }
            }
            catch (Exception e) { error = "couldn't save the program: " + e.Message; return false; }
            Types[name] = type;
            ScanNodesSoon();

            // On the board: the links down each side, the program between them, in the smallest unit that holds it.
            var part = new Node { Id = next++, Type = type, X = 64, Y = 0, Placed = true };
            var size = Memory(program);
            var unit = MemoryUnits.FirstOrDefault(u => size <= u.words);
            part.Settings["unit"] = unit.name ?? MemoryUnits.Last().name;
            g.Wires.RemoveAll(w => inSel.Contains(w.fromNode) || inSel.Contains(w.toNode));
            foreach (var id in sel) g.Nodes.Remove(id);
            g.Nodes[part.Id] = part;
            foreach (var pin in inPins) g.Wires.Add((pin.Key.Item1, pin.Key.Item2, part.Id, pin.Value.pin, 0));
            foreach (var w in outerOut) g.Wires.Add((part.Id, outPins[(w.fromNode, w.fromPort)], w.toNode, w.toPort, 0));
            int left = 0, right = 0;
            foreach (var n in g.Nodes.Values)
            {
                if (n == part) continue;
                var into = n.Type.Name == "input" || n.Type.Name == "port in";
                n.X = into ? -64 : 448;
                n.Y = (into ? left++ : right++) * 64;
                n.Placed = true;
            }
            return true;
        }
    }
}
