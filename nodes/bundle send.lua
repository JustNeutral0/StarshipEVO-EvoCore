-- bundle send.lua: a stock node (EvoCore; delete it to get the stock one back).
-- A bundle leaving the board for another computer: wire a bundle in and the linked computer's "from computer"
-- connector gives it back whole. Link the two computers, then pick the channel in the window that comes up (or in
-- the Links tab). It mounts on the board's output edge.
return {
  title = "to pc",
  help = "sends a bundle to another linked computer; its from-computer connector gives the same bundle back",
  category = "Bus",
  ins = { "bundle" },
  outs = {},
  settings = { channel = "bus" },
  kinds = { bundle = "bundle" },
  declares = { channels = "channel" },
  docs = {
    channel = "the channel's name; both computers use the same one",
    bundle = "the bundle to send",
  },
  run = function(i, s, state)
    if type(i.bundle) ~= "table" then return end
    -- sent when something changes, and every second anyway (the other computer may have just started)
    local b = {}
    for k, v in pairs(i.bundle) do if type(v) == "boolean" then b[k] = v and 1 or 0 elseif type(v) == "number" then b[k] = v end end
    local changed = state.last == nil
    if not changed then
      for k, v in pairs(b) do if state.last[k] ~= v then changed = true; break end end
    end
    local now = time()
    if changed or now - (state.at or 0) >= 1 then
      ports.send(s.channel, b)
      state.last, state.at = b, now
    end
  end,
}
