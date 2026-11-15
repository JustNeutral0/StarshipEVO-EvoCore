-- outlet.lua: a stock node (EvoCore; delete it to get the stock one back).
-- Where matter leaves the network: a block linked into the computer (a box, an assembler, a furnace) that requests
-- are delivered to. Wire the matter bundle here, through a request part or a matter terminal: each request on it is
-- taken out of the network's stores and put in this block, as fast as `rate` allows and as far as there is room.
-- A request that can't be filled yet waits. It mounts on the board's output edge. `link` is which link in the
-- block is (1 is the first block linked); that block stops counting as a store.
return {
  title = "outlet",
  help = "where matter leaves the network: requests on the bundle (from a request part or a matter terminal) are delivered to the block in this link in, at its rate, as far as there is room",
  category = "Links",
  ins = { "bundle" },
  outs = {},
  settings = { link = 1, rate = 10 },
  kinds = { bundle = "bundle" },
  labels = { bundle = "bundle" },
  docs = {
    link = "which link in the block is: 1 is the first block linked into the computer",
    rate = "how many it can deliver a second",
    bundle = "the matter bundle, with a request on it from a request part or a matter terminal",
  },
  run = function(i, s, state)
    pcall(function() matter.claim(s.link) end)
    local b = i.bundle
    state.waiting = state.waiting or {}
    if type(b) == "table" and type(b.request) == "table" and b.request.serial ~= state.serial then
      state.serial = b.request.serial
      local n = tonumber(b.request.count) or 0
      if n > 0 then state.waiting[#state.waiting + 1] = { item = tostring(b.request.item), left = n } end
    end
    -- so many a second: what isn't used this tick isn't saved up for long
    local dt = math.min(nodeui.dt(state), 1)
    state.budget = math.min((state.budget or 0) + (tonumber(s.rate) or 10) * dt, math.max(1, tonumber(s.rate) or 10))
    local first = state.waiting[1]
    if first and state.budget >= 1 then
      local ask = math.min(first.left, math.floor(state.budget))
      local ok, went = pcall(function() return matter.send(first.item, ask, s.link) end)
      went = ok and went or 0
      state.budget = state.budget - went
      first.left = first.left - went
      if first.left <= 0 then table.remove(state.waiting, 1) end
    end
  end,
}
