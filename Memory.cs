using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace EvoCore
{
    // Program size, for a board's memory (the "Computer boards" note): one ruler for circuits and code. A program is
    // measured in words: every name, number, text, keyword and symbol of its Lua is one, and comments, spacing and
    // the length of a name are nothing. A library (lib\*.lua) counts, once, when the program uses it.
    public static partial class Lua
    {
        static readonly Regex word = new Regex(
            @"--\[(=*)\[.*?\]\1\]|--[^\n]*|\[(=*)\[.*?\]\2\]|""(?:\\.|[^""\\\n])*""|'(?:\\.|[^'\\\n])*'" +
            @"|0[xX][0-9a-fA-F.]+|\d+\.?\d*(?:[eE][+-]?\d+)?|\.\d+|[A-Za-z_][A-Za-z0-9_]*" +
            @"|\.\.\.|\.\.|==|~=|<=|>=|::|<<|>>|//|\S", RegexOptions.Singleline | RegexOptions.Compiled);

        public static int Words(string source)
        {
            if (string.IsNullOrEmpty(source)) return 0;
            var count = 0;
            foreach (Match m in word.Matches(source))
                if (!(m.Length >= 2 && m.Value[0] == '-' && m.Value[1] == '-')) count++;
            return count;
        }

        static readonly Dictionary<string, (DateTime time, string text, int words)> libSizes = new Dictionary<string, (DateTime, string, int)>(StringComparer.OrdinalIgnoreCase);

        // The words of every library `text` uses (by its global's name: shipos., ui:...), and of the libraries those
        // use; `counted` keeps each to once per program.
        internal static int LibraryWords(string text, HashSet<string> counted)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            var total = 0;
            foreach (var path in libFiles)
            {
                var name = Path.GetFileNameWithoutExtension(path);
                if (counted.Contains(name) || !Regex.IsMatch(text, @"\b" + Regex.Escape(name) + @"\s*[.:\[(]")) continue;
                counted.Add(name);
                try
                {
                    var time = System.IO.File.GetLastWriteTimeUtc(path);
                    if (!libSizes.TryGetValue(path, out var known) || known.time != time)
                    {
                        var body = System.IO.File.ReadAllText(path);
                        libSizes[path] = known = (time, body, Words(body));
                    }
                    total += known.words + LibraryWords(known.text, counted);
                }
                catch { }
            }
            return total;
        }

        // A plain Lua program's size: its own words and its libraries'.
        public static int Memory(string script) => Words(script) + LibraryWords(script, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
    }

    public static partial class Graphs
    {
        // What a node and a wire come to in the program a circuit turns into, about.
        public static int NodeWords = 10, WireWords = 2;
        // The area test (GraphEditor.cs, "Board room"): how many words of code take one cell of a board, and how
        // much of its insides' room a chip takes (packing into a chip is worth half the board).
        public static int WordsPerCell = 100;
        public static float ChipPacking = 0.5f;

        // Memory units (the user's memory storage, 2026-11-13): a part of fixed size on the board that holds a
        // program up to so many words, whatever is inside it. Sizes and limits are a first guess, to tune.
        public static (string name, int words, int w, int h)[] MemoryUnits =
        {
            ("small", 800, 2, 1), ("medium", 2500, 2, 2), ("large", 8000, 3, 2),
        };

        static readonly Dictionary<string, int> runSizes = new Dictionary<string, int>();
        static readonly Dictionary<string, (DateTime time, Graph graph)> chipGraphs = new Dictionary<string, (DateTime, Graph)>(StringComparer.OrdinalIgnoreCase);

        // A circuit's size: each node and wire, the code of each kind of Lua-written node it uses (once), the code
        // typed into its lua nodes, what's inside its chips (each time one is used), and the libraries all of that uses.
        public static int Memory(Graph g) =>
            g == null ? 0 : Count(g, new HashSet<NodeType>(), new HashSet<string>(StringComparer.OrdinalIgnoreCase), 0);

        static int Count(Graph g, HashSet<NodeType> kinds, HashSet<string> libs, int depth)
        {
            var total = g.Wires.Count * WireWords;
            foreach (var n in g.Nodes.Values)
            {
                total += NodeWords;
                if (!string.IsNullOrEmpty(n.Script)) total += Lua.Words(n.Script) + Lua.LibraryWords(n.Script, libs);
                var t = n.Type;
                if (t.File != null && IsChipFile(t.File))
                {
                    if (depth < 8 && Inside(t.File) is Graph inner) total += Count(inner, kinds, libs, depth + 1);
                }
                else if (t.Source != null && kinds.Add(t)) total += RunWords(t.Source) + Lua.LibraryWords(t.Source, libs);
            }
            return total;
        }

        // A Lua-written node's working code: what stands before its table, and its run function. Its help, docs and
        // settings are a label on the part, not program.
        static int RunWords(string source)
        {
            if (runSizes.TryGetValue(source, out var known)) return known;
            var table = source.StartsWith("return {") ? 0 : source.IndexOf("\nreturn {", StringComparison.Ordinal);
            var run = source.IndexOf("run = function", StringComparison.Ordinal);
            var words = table < 0 || run < table ? Lua.Words(source) : Lua.Words(source.Substring(0, table)) + Lua.Words(source.Substring(run));
            runSizes[source] = words;
            return words;
        }

        static Graph Inside(string chipFile)
        {
            try
            {
                var time = File.GetLastWriteTimeUtc(chipFile);
                if (chipGraphs.TryGetValue(chipFile, out var known) && known.time == time) return known.graph;
                var graph = Parse(File.ReadAllText(chipFile));
                chipGraphs[chipFile] = (time, graph);
                return graph;
            }
            catch { return null; }
        }
    }
}
