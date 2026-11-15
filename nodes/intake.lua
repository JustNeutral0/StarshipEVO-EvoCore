-- intake.lua: a stock node (EvoCore; delete it to get the stock one back).
-- Where matter enters the network: a block linked into the computer (a box, a furnace's output) whose contents are
-- drawn into the network's stores, as fast as `rate` allows and as far as the stores have room. It mounts on the
-- board's input edge and works by itself once it is there. `link` is which link in the block is; that block stops
-- counting as a store.
return {
  title = "intake",
  help = "where matter enters the network: whatever the block in this link in holds is drawn into the network's stores, at its rate, as far as they have room",
  category = "Links",
  ins = {},
  outs = { "moving" },
  settings = { link = 1, rate = 10 },
  kinds = { moving = "onoff" },
  docs = {
    link = "which link in the block is: 1 is the first block linked into the computer",
    rate = "how many it can draw in a second",
    moving = "1 while it is drawing something in",
  },
  run = function(i, s, state)
    pcall(function() matter.claim(s.link) end)
    local dt = math.min(nodeui.dt(state), 1)
    state.budget = math.min((state.budget or 0) + (tonumber(s.rate) or 10) * dt, math.max(1, tonumber(s.rate) or 10))
    local came = 0
    if state.budget >= 1 then
      local ok, got = pcall(function() return matter.take(s.link, math.floor(state.budget)) end)
      came = ok and got or 0
      state.budget = state.budget - came
    end
    return { moving = came > 0 }
  end,
}
