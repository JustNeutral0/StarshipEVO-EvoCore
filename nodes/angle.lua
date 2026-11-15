-- angle.lua: a stock node (EvoCore; delete it to get the stock one back).
-- A rotor or hinge takes 0 to 1 across its range on a plain wire. This turns a real angle into an angle wire: into a
-- link out, each rotor and hinge linked there works out its own 0 to 1 from its own range and glides there.
return {
  help = "a real angle for rotors and hinges: wire a number in, and its angle out into a link out with the joints on it. They glide to it, to any angle, not in steps",
  category = "Joints",
  ins = { "in" },
  outs = { "angle" },
  settings = { unit = "degrees", offset = 0, direction = "same" },
  choices = { unit = { "degrees", "radians", "turns" }, direction = { "same", "reversed" } },
  kinds = { angle = "angle" },
  docs = {
    ["in"] = "the angle, in the unit picked",
    unit = "what the number wired in is: degrees, radians, or turns (1 is once round)",
    offset = "degrees added on, for a joint whose zero isn't where you want it",
    direction = "reversed turns the other way",
    angle = "the joint's own angle in degrees, as its settings window shows it",
  },
  run = function(i, s, state)
    local a = i["in"]
    if s.unit == "radians" then a = math.deg(a) elseif s.unit == "turns" then a = a * 360 end
    if s.direction == "reversed" then a = -a end
    return a + (tonumber(s.offset) or 0)
  end,
}
