-- colour sequence.lua: a stock node (EvoCore; delete it to get the stock one back).
-- Steps through the colours wired into it, as the game's RGB gate does with its own: all of them in `seconds`,
-- round and round (loop) or there and back (ping-pong), fading from one to the next or stepping. While `run` is
-- off it sends "no colour", and the lights show their own paint.
local function parts(c)
  c = math.max(0, math.floor(c or 0))
  return math.floor(c / 65536) % 256, math.floor(c / 256) % 256, c % 256
end
return {
  help = "steps through the colours wired into it, like the game's RGB gate: wire colour parts in, and its colour out into a link out with lights on it",
  category = "Lights",
  ins = { "c1", "c2", "c3", "c4", "run" },
  outs = { "colour" },
  settings = { colours = 2, seconds = 5, mode = "loop", blend = "fade" },
  choices = { colours = { 1, 2, 3, 4 }, mode = { "loop", "ping-pong" }, blend = { "fade", "step" } },
  kinds = { c1 = "colour", c2 = "colour", c3 = "colour", c4 = "colour", run = "onoff", colour = "colour" },
  optional = { "c3", "c4", "run" },
  defaults = { run = 1 },
  docs = {
    c1 = "the first colour", c2 = "the second colour", c3 = "the third colour", c4 = "the fourth colour",
    run = "on: the colours cycle. Off: no colour is sent and the lights show their own paint. On when unwired",
    colours = "how many of the colours to use, from c1 up",
    seconds = "how long one whole round takes (there and back, for ping-pong)",
    mode = "loop goes round and round; ping-pong goes to the last colour and back",
    blend = "fade glides from one colour to the next; step jumps",
    colour = "the colour right now, or no colour while run is off",
  },
  run = function(i, s, state)
    if i.run <= 0.5 then return -1 end
    local list = { i.c1, i.c2, i.c3, i.c4 }
    local n = math.max(1, math.min(4, math.floor(tonumber(s.colours) or 2)))
    if n == 1 then return math.max(0, list[1]) end
    local loop = tostring(s.mode) ~= "ping-pong"
    local t = (time() / math.max(0.1, tonumber(s.seconds) or 5)) % 1
    if not loop then
      if t > 0.5 then t = 1 - t end
      t = t * 2
    end
    local steps = loop and n or (n - 1)
    local k = math.min(steps - 1, math.floor(t * steps))
    local x = t * steps - k
    local from, to = list[k + 1], list[(k + 1) % n + 1]
    if tostring(s.blend) == "step" then return math.max(0, from) end
    x = x * x * (3 - 2 * x)
    local r1, g1, b1 = parts(from)
    local r2, g2, b2 = parts(to)
    local function mix(a, b) return math.floor(a + (b - a) * x + 0.5) end
    return mix(r1, r2) * 65536 + mix(g1, g2) * 256 + mix(b1, b2)
  end,
}
