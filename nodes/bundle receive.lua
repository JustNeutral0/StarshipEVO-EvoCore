-- bundle receive.lua: a stock node (EvoCore; delete it to get the stock one back).
-- A bundle arriving from another computer: what its "to computer" connector was given comes out here on one wire.
-- Unbundle it to use the values. It mounts on the board's input edge.
return {
  title = "from pc",
  help = "a bundle from another linked computer's to-computer connector; unbundle it to use the values",
  category = "Bus",
  ins = {},
  outs = { "bundle", "linked" },
  settings = { channel = "bus" },
  kinds = { bundle = "bundle", linked = "onoff" },
  declares = { channels = "channel" },
  docs = {
    channel = "the channel's name; both computers use the same one",
    bundle = "the bundle the other computer sent",
    linked = "1 while the channel is connected to the other computer",
  },
  run = function(i, s, state)
    local msg = ports.last(s.channel)
    return { bundle = type(msg) == "table" and msg or {}, linked = ports.linked(s.channel) ~= nil }
  end,
}
