-- stock.lua: a stock node (EvoCore; delete it to get the stock one back).
-- How much of one kind the matter network holds. It sits on the network's bundle; pick the kind from the list
-- (what the network holds now comes first, then everything that can be built).
return {
  help = "how much of one kind the matter network holds: pick the kind from the list. Sits on the network's bundle",
  category = "Ship",
  ins = { "bundle" },
  outs = { "out", "amount", "any" },
  settings = { item = "Plate" },
  kinds = { bundle = "bundle", out = "bundle", any = "onoff" },
  labels = { bundle = "bundle", out = "bundle" },
  docs = {
    bundle = "the matter network's bundle, from the matter connector",
    out = "the same bundle, carried on for the next part",
    amount = "how much of the picked kind is held",
    any = "1 while there is any of it",
    item = "the kind to count: pick it from the list",
  },
  run = function(i, s, state)
    local b = i.bundle
    local amount = 0
    if type(b) == "table" and type(b.items) == "table" then
      local want = string.lower(tostring(s.item))
      for name, held in pairs(b.items) do
        if string.lower(tostring(name)) == want then amount = held; break end
      end
    end
    return { out = b, amount = amount, any = amount > 0 }
  end,
}
