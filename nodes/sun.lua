-- sun.lua: a stock node (EvoCore; delete it to get the stock one back).
-- Where the system's star is, against the ship. The direction goes into a link out with a rotor and a hinge on it
-- and they turn to face it; the two angles are for your own sums and for screens.
return {
  help = "where the sun is from the ship. Wire its direction into a link out with a rotor and a hinge on it, and they keep facing the sun as the ship turns",
  category = "Joints",
  ins = {},
  outs = { "direction", "bearing", "elevation" },
  kinds = { direction = "direction" },
  docs = {
    direction = "towards the sun, for a link out: the rotors and hinges there turn to face it",
    bearing = "degrees round from the ship's nose, clockwise seen from above, 0 to 360",
    elevation = "degrees up from the ship's deck: 90 is straight overhead, below 0 is under the ship",
  },
  run = function(i, s, state)
    return { direction = ship.sun_direction, bearing = ship.sun_bearing, elevation = ship.sun_elevation }
  end,
}
