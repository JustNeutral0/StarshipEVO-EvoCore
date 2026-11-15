-- aim.lua: a stock node (EvoCore; delete it to get the stock one back).
-- Makes a direction from two angles against the ship. Into a link out, each rotor and hinge linked there turns as
-- far towards it as its one axis lets it: a rotor carrying a hinge, both on that link out, point the hinge's top at it.
return {
  help = "a direction from a bearing and an elevation. Wire it into a link out with a rotor and a hinge on it, and they turn to face that way",
  category = "Joints",
  ins = { "bearing", "elevation", "hold" },
  outs = { "direction" },
  optional = { "hold" },
  kinds = { direction = "direction", hold = "onoff" },
  docs = {
    bearing = "degrees round from the ship's nose, clockwise seen from above",
    elevation = "degrees up from the ship's deck, -90 to 90",
    hold = "on: no direction is sent and the joints stay where they are",
    direction = "the direction, for a link out: the rotors and hinges there turn to face it",
  },
  run = function(i, s, state)
    if i.hold > 0.5 then return -1 end
    local b = math.floor((i.bearing % 360) * 100 + 0.5) % 36000
    local e = math.floor((math.max(-90, math.min(90, i.elevation)) + 90) * 100 + 0.5)
    return b * 100000 + e
  end,
}
