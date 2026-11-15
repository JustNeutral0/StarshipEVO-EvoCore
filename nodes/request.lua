-- request.lua: a stock node (EvoCore; delete it to get the stock one back).
-- Asks the matter network for something. It sits on the network's bundle, before an outlet: each time `go` turns
-- on it puts one request on the bundle, and the outlet the bundle ends at delivers it. Pick the kind from the
-- list; make count a pin to decide how many from the circuit.
return {
  help = "asks the matter network for something: each time go turns on, one request for the picked kind goes to the outlet the bundle ends at",
  category = "Ship",
  ins = { "bundle", "go" },
  outs = { "out" },
  settings = { item = "Plate", count = 1 },
  kinds = { bundle = "bundle", out = "bundle", go = "onoff" },
  labels = { bundle = "bundle", out = "bundle" },
  docs = {
    bundle = "the matter network's bundle", go = "each time this turns on, one request is sent",
    out = "the bundle with the request on it: wire it on to an outlet",
    item = "the kind to ask for: pick it from the list", count = "how many one request asks for",
  },
  run = function(i, s, state)
    if not state.id then
      nodeui.buttons = (nodeui.buttons or 0) + 1
      state.id = "request " .. nodeui.buttons
    end
    local b = {}
    if type(i.bundle) == "table" then for k, v in pairs(i.bundle) do b[k] = v end end
    local go = i.go > 0.5
    if go and state.was == false then state.n = (state.n or 0) + 1 end
    state.was = go
    if state.n then b.request = { serial = state.id .. ":" .. state.n, item = tostring(s.item), count = s.count } end
    return { out = b }
  end,
}
