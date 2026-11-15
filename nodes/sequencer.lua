-- sequencer.lua: a stock node (EvoCore; delete it to get the stock one back).
-- The game's Sequencer Gate: one value while its input is off, another while it is on, sent to a piston, rotor,
-- thruster or light, which takes it as 0 to 1 across its range. The converter turns a ship's sequencers into these.
return {
  help = "the game's sequencer gate: sends one value while `in` is off and another while it is on. Into a link out, a piston or rotor there glides between the two",
  category = "Logic",
  ins = { "in" },
  outs = { "out" },
  settings = { off = 0, on = 1 },
  kinds = { ["in"] = "onoff" },
  docs = {
    ["in"] = "off below 0.5, on from 0.5 up",
    off = "sent while in is off: 0 to 1 across the block's range",
    on = "sent while in is on: 0 to 1 across the block's range",
    out = "the value picked",
  },
  run = function(i, s, state)
    if i["in"] >= 0.5 then return tonumber(s.on) or 1 end
    return tonumber(s.off) or 0
  end,
}
