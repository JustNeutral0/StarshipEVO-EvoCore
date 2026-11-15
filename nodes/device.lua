-- device.lua: a stock node (EvoCore; delete it to get the stock one back).
-- A machine plugged into the board: the helm idea for any block. Link a machine into the computer (a furnace, an
-- assembler, a store, a solar panel, a thruster...) and this connector gives everything it can report as one
-- bundle. Unbundle it to use the values: the unbundle part lists what the linked machine really has. It mounts on
-- the board's input edge. `link` is which link in it reads: 1 is the first block linked.
return {
  title = "device",
  help = "a machine plugged into the board: link one in and everything it reports arrives as one bundle. Unbundle it, and the list shows what that machine has",
  category = "Links",
  ins = {},
  outs = { "bundle" },
  settings = { link = 1 },
  kinds = { bundle = "bundle" },
  labels = { bundle = "bundle" },
  docs = {
    link = "which link in this is: 1 is the first block linked into the computer",
    bundle = "everything the machine reports, on one wire: unbundle it to use the values",
  },
  run = function(i, s, state)
    local ok, block = pcall(function() return inputs.block(s.link) end)
    if not ok or not block then return { bundle = { device = true, linked = false } } end
    local b = { device = true, linked = true, link = s.link }
    local okv, values = pcall(function() return block.values() end)
    if okv and type(values) == "table" then
      for k, v in pairs(values) do
        local name = string.gsub(string.lower(tostring(k)), "[^%w_]", "_")
        b[name] = v
      end
    end
    -- its plain state under names a control can't be mistaken for: `on` and `set` are what a bundle part sends back
    b.state = block.state
    b.running = block.on
    -- an assembler says what it is doing, for a controller's screen and for logic
    local oks, status = pcall(function() return machines.status(s.link) end)
    if oks and status then
      b.status = status
      b.building = status == "building"
      b.waiting = status == "waiting for parts"
      b.idle = status == "idle"
      b.queued = machines.queued(s.link)
    end
    return { bundle = b }
  end,
}
