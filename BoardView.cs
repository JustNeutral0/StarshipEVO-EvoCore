using System;
using System.Collections.Generic;
using System.Linq;
using MoonSharp.Interpreter;
using UnityEngine;

namespace EvoCore
{
    // A computer's own program as a small picture, for a monitor in the world (Computer rules, 2026-11-14: "have it
    // show a picture of the editor and let you open its interface"). No editor is drawn or worked on the monitor: the
    // `terminal` part draws this picture and a touch opens the normal editor screen.
    //   board.view()   the picture: { kind, cols, rows, parts = { { x, y, w, h, color, edge } }, wires = { { x1, y1, x2, y2 } },
    //                  lines } in board squares (0,0 is the board's top left; edge parts sit one square outside it).
    //                  Sizes are a plain estimate from each part's pins, not the editor's exact tiles.
    //   board.open()   opens the editor on this computer, as using the computer block does (on the next frame).
    public static class BoardView
    {
        static readonly Dictionary<LuaComputer, (string program, Dictionary<string, object> view)> views = new Dictionary<LuaComputer, (string, Dictionary<string, object>)>();
        static LuaComputer opening;

        internal static void Init() => Lua.Expose("board", c => c.Host is LuaComputer computer ? new BoardApi(computer) : null);

        // Every frame, after the scripts ran: the editor a touch asked for.
        internal static void Update()
        {
            if (opening == null) return;
            var c = opening;
            opening = null;
            try { if (c.brickCoord.entity != null && !Graphs.Canvas.IsOpen) Lua.OpenComputer(c); }
            catch (Exception e) { Core.Log.Error("Opening the editor from a monitor failed: " + e); }
        }

        public class BoardApi
        {
            readonly LuaComputer computer;
            public BoardApi(LuaComputer host) { computer = host; }

            public void open() => opening = computer;

            // As a Lua table (a C# dictionary would reach the script as an object it can't read fields of). Made
            // again only when the program or the script asking has changed.
            Table table;
            string tableFor;
            Script tableScript;

            public Table view(ScriptExecutionContext context)
            {
                var script = context.GetScript();
                var program = computer.Program ?? "";
                if (table != null && ReferenceEquals(tableFor, program) && tableScript == script) return table;
                if (!views.TryGetValue(computer, out var kept) || !ReferenceEquals(kept.program, program))
                    views[computer] = kept = (program, Make(computer, program));
                tableFor = program;
                tableScript = script;
                return table = ToTable(script, kept.view);
            }

            static Table ToTable(Script script, Dictionary<string, object> from)
            {
                var t = new Table(script);
                foreach (var pair in from)
                {
                    if (pair.Value is List<object> list)
                    {
                        var rows = new Table(script);
                        foreach (var item in list) rows.Append(DynValue.NewTable(ToTable(script, (Dictionary<string, object>)item)));
                        t[pair.Key] = rows;
                    }
                    else if (pair.Value is double d) t[pair.Key] = d;
                    else if (pair.Value is bool b) t[pair.Key] = b;
                    else t[pair.Key] = pair.Value?.ToString();
                }
                return t;
            }
        }

        static string Hex(Color c) => $"#{(int)(Mathf.Clamp01(c.r) * 255):X2}{(int)(Mathf.Clamp01(c.g) * 255):X2}{(int)(Mathf.Clamp01(c.b) * 255):X2}";

        static Dictionary<string, object> Make(LuaComputer computer, string program)
        {
            var (cols, rows) = Parts.BoardRoom(computer, out _, true);
            var view = new Dictionary<string, object>
            {
                ["kind"] = computer.ProgramKind ?? "lua", ["cols"] = (double)cols, ["rows"] = (double)rows,
                ["lines"] = (double)program.Count(ch => ch == '\n'),
            };
            var parts = new List<object>();
            var wires = new List<object>();
            view["parts"] = parts;
            view["wires"] = wires;
            if (computer.ProgramKind != "graph" || program == "") return view;
            Graphs.Graph g;
            try { g = Graphs.Parse(program); }
            catch (Exception) { return view; }
            float cw = Graphs.Canvas.CellW, ch = Graphs.Canvas.CellH;
            var spots = new Dictionary<int, (float x, float y, float w, float h)>();
            foreach (var n in g.Nodes.Values)
            {
                var edge = Graphs.Canvas.EdgeSide(n);
                var pins = Math.Max(n.Ins.Length, n.Outs.Length);
                float h = Math.Max(1, Mathf.CeilToInt(pins / 2f));
                float w = edge != 0 || pins <= 2 ? 1 : 2;
                float x = edge < 0 ? -1 : edge > 0 ? cols : Mathf.Round(n.X / cw);
                float y = Mathf.Round(n.Y / ch);
                spots[n.Id] = (x, y, w, h);
                parts.Add(new Dictionary<string, object>
                {
                    ["x"] = (double)x, ["y"] = (double)y, ["w"] = (double)w, ["h"] = (double)h,
                    ["color"] = Hex(Graphs.Canvas.Header(n.Type)), ["edge"] = edge != 0,
                });
            }
            foreach (var w in g.Wires)
            {
                if (!spots.TryGetValue(w.fromNode, out var a) || !spots.TryGetValue(w.toNode, out var b)) continue;
                wires.Add(new Dictionary<string, object>
                {
                    ["x1"] = (double)(a.x + a.w), ["y1"] = (double)(a.y + a.h / 2f), ["x2"] = (double)b.x, ["y2"] = (double)(b.y + b.h / 2f),
                });
            }
            return view;
        }
    }
}
