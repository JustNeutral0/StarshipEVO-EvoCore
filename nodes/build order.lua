-- build order.lua: a stock node (EvoCore; delete it to get the stock one back).
-- Tells an assembler what to make. It sits on the assembler's bundle (device connector in, device connector out):
-- each time `go` turns on, it puts one order on the bundle, and the device connector on the output edge adds it to
-- the assembler's queue. `item` is picked from the game's own list of what assemblers build. Wire a number into
-- count (make its setting a pin) to decide how many from the circuit. `clear` empties the queue.
return {
  title = "build",
  help = "tells an assembler what to make: each time go turns on, one order of the picked item joins its queue. Sits on the assembler's bundle, before the device connector on the output edge",
  category = "Ship",
  ins = { "bundle", "go", "clear" },
  outs = { "out" },
  settings = { item = "Plate x4", count = 1 },
  optional = { "clear" },
  kinds = { bundle = "bundle", out = "bundle", go = "onoff", clear = "onoff" },
  labels = { bundle = "bundle", out = "bundle" },
  docs = {
    bundle = "the assembler's bundle, from a device connector",
    go = "each time this turns on, one order is sent", clear = "on: the assembler's queue is emptied",
    out = "the bundle with the order on it: wire it on to the device connector on the output edge",
    item = "what to build: pick it from the list (the same things the assembler's own window offers)",
    count = "how many of it one order asks for",
  },
  run = function(i, s, state)
    local b = {}
    if type(i.bundle) == "table" then for k, v in pairs(i.bundle) do b[k] = v end end
    local go = i.go > 0.5
    if go and state.was == false then
      state.serial = (state.serial or 0) + 1
      state.fresh = true
    end
    state.was = go
    if state.serial then
      b.order = { serial = state.serial, item = tostring(s.item), count = s.count, fresh = state.fresh }
    end
    if i.clear > 0.5 then b.clear_queue = true end
    return { out = b }
  end,
}
