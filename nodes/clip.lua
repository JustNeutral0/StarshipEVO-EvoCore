-- clip.lua: a stock node (EvoCore; delete it to get the stock one back).
-- Plays one of this computer's clips (made on its Anim tab) from a wire. A clip moves the joints it has keys for and
-- wins over angle and direction wires on those joints while it plays; a clip that ends leaves them where it ended.
return {
  help = "plays a clip from this computer's Anim tab: a door opening, a landing leg folding, a turret unpacking. Wire a button or a signal into play",
  category = "Joints",
  ins = { "play" },
  outs = { "playing", "time" },
  settings = { clip = "", mode = "hold", loop = "saved", speed = 1, layer = 0, fade = 0.2 },
  choices = { mode = { "hold", "press" }, loop = { "saved", "loop", "once" } },
  kinds = { play = "onoff", playing = "onoff" },
  docs = {
    play = "on starts the clip from its beginning",
    clip = "which clip, from this computer's Anim tab",
    mode = "hold: plays while play is on and stops when it goes off. press: each press plays it through",
    loop = "saved: as the clip was made. loop: round and round. once: to its end, and the joints stay there",
    speed = "1 is the clip's own speed, 2 twice as fast, -1 backwards",
    layer = "clips on a higher layer win on the joints they key: an arm wave over a walk",
    fade = "seconds to blend in, and to blend out when stopped",
    playing = "on while the clip is playing",
    time = "seconds into the clip",
  },
  run = function(i, s, state)
    local name = s.clip
    local on = i.play > 0.5
    local was = state.on or false
    state.on = on
    if not anim or name == "" then return { playing = false, time = 0 } end
    local fade = tonumber(s.fade) or 0.2
    if on and not was then
      local opts = { restart = true, speed = tonumber(s.speed) or 1, layer = tonumber(s.layer) or 0, fade = fade }
      if s.loop == "loop" then opts.loop = true elseif s.loop == "once" then opts.loop = false end
      pcall(anim.play, name, opts)
    elseif was and not on and s.mode == "hold" then
      pcall(anim.stop, name, fade)
    end
    local t = anim.time(name)
    return { playing = anim.playing(name), time = t > 0 and t or 0 }
  end,
}
