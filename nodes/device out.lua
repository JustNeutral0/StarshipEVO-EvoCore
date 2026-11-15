-- device out.lua: a stock node (EvoCore; delete it to get the stock one back).
-- Where a machine's bundle ends: its controls. Wire the device's bundle through a bundle part that sets `on` (or
-- `set`, a level from 0 to 1) and it reaches the machine here. With nothing set on the way, nothing is sent, so
-- the machine keeps doing what it was doing. It mounts on the board's output edge.
return {
  title = "device",
  help = "where a machine's bundle ends: `on` or `set`, put on the bundle by a bundle part, is sent to the machine. Nothing set, nothing sent",
  category = "Links",
  ins = { "bundle" },
  outs = {},
  settings = { link = 0 },
  kinds = { bundle = "bundle" },
  labels = { bundle = "bundle" },
  docs = {
    link = "which link in the machine is; 0: the one the bundle came from",
    bundle = "the machine's bundle, with `on` or `set` put on it by a bundle part",
  },
  run = function(i, s, state)
    local b = i.bundle
    if type(b) ~= "table" then return end
    local link = s.link ~= 0 and s.link or b.link
    if not link then return end
    -- a build order put on the bundle (the build order part): each new one is queued once
    if type(b.order) == "table" and b.order.serial ~= state.order then
      if state.order ~= nil or b.order.fresh then
        pcall(function() machines.build(link, b.order.item, b.order.count) end)
      end
      state.order = b.order.serial
    end
    if b.clear_queue == true and not state.cleared then pcall(function() machines.clear(link) end) end
    state.cleared = b.clear_queue == true
    local want = b.set
    if want == nil and b.on ~= nil then want = (b.on == true or b.on == 1 or (type(b.on) == "number" and b.on > 0.5)) and 1 or 0 end
    if want == nil or want == state.sent then return end
    local ok, block = pcall(function() return inputs.block(link) end)
    if ok and block then
      pcall(function() block.set(want) end)
      state.sent = want
    end
  end,
}
