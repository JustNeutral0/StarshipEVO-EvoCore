-- matter.lua: a stock node (EvoCore; delete it to get the stock one back).
-- The digital matter network, on the board's input edge. Link Storage Units (crates, tanks) into the computer and
-- they join the network as they are: nothing is moved, but everything they hold counts as the network's stock.
-- The connector gives that stock as one bundle, for the matter terminal and the stock part. Without a computer
-- there is no network.
return {
  title = "matter",
  help = "the digital matter network: link Storage Units into the computer and what they hold counts as the network's stock, on one bundle. Wire it to a matter terminal or a stock part",
  category = "Links",
  ins = {},
  outs = { "bundle" },
  settings = {},
  kinds = { bundle = "bundle" },
  labels = { bundle = "bundle" },
  docs = { bundle = "the network: how many stores, how many kinds, how much in all, and every kind's amount" },
  run = function(i, s, state)
    local items = matter.stock()
    local kinds, total = 0, 0
    for _, amount in pairs(items) do kinds = kinds + 1; total = total + amount end
    return { bundle = { matter = true, linked = matter.stores > 0, stores = matter.stores, kinds = kinds, total = total, items = items } }
  end,
}
