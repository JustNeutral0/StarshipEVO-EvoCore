-- bundle.lua: a stock node (EvoCore; delete it to get the stock one back).
-- Puts values on a bundle: tick the controls to set and each becomes a pin; `fields` adds names of your own. Wire
-- a bundle in as well (the helm's) and everything else on it passes through untouched. The bundle that comes out
-- carries on to the next part: the ctrl connector, or a link to another computer.
return {
  help = "puts values on a bundle: tick the controls to set, or name values of your own, and wire into them. Wire a bundle in too and the rest of it passes through",
  category = "Ship",
  ins = { "bundle", "$values", "$fields" },
  outs = { "out" },
  settings = { values = "forward", fields = "none" },
  optional = { "bundle" },
  kinds = { bundle = "bundle", out = "bundle", boost = "onoff", cruise = "onoff" },
  labels = { bundle = "bundle", out = "bundle" },
  pick = { values = { "forward", "right", "up", "pitch", "yaw", "roll", "boost", "cruise" } },
  docs = {
    bundle = "a bundle to start from (the helm's): what you don't set passes through",
    out = "the bundle with your values on it",
    fields = "names of your own to put on (commas between), or none: each becomes a pin, and an unbundle part takes them off by the same names",
    values = "which controls this sets: tick them in the list (right-click the part to open it). Each becomes a pin",
    forward = "forward and back, -1 to 1", right = "strafe right and left, -1 to 1", up = "up and down, -1 to 1",
    pitch = "nose up and down, -1 to 1", yaw = "turn right and left, -1 to 1", roll = "roll, -1 to 1",
    boost = "on: the drive boosts; off: back to standard", cruise = "on: the drive goes to light cruise; off: it drops out",
  },
  run = function(i, s, state)
    local b = {}
    if type(i.bundle) == "table" then for k, v in pairs(i.bundle) do b[k] = v end end
    for k, v in pairs(i) do
      if k ~= "bundle" then
        if k == "boost" or k == "cruise" then b[k] = v > 0.5 else b[k] = v end
      end
    end
    return { out = b }
  end,
}
