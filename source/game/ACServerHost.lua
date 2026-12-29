-- AC Server Host, inside the game: who is talking, and a drop-down menu.
-- Installed and refreshed by the AC Server Host program. Changes made here are overwritten.
-- It only talks to that program on this PC. The address and secret are in link.txt.

local base, state, waiting, nextAsk, silent = nil, nil, false, 0, 0
local clock = 0
web.timeouts(1000, 1000, 2000, 2000, 2)

local RED, DARK = rgbm(0.784, 0.063, 0.18, 1), rgbm(0.067, 0.047, 0.051, 0.96)
local FIELD, TEXT, SOFT = rgbm(0.165, 0.125, 0.137, 1), rgbm(0.957, 0.945, 0.945, 1), rgbm(0.66, 0.61, 0.62, 1)
local GREEN, HOT = rgbm(0.357, 0.816, 0.541, 1), rgbm(1, 0.17, 0.27, 1)
local function fade(c, a) return rgbm(c.r, c.g, c.b, c.mult * a) end

-- ---------- talking to the program ----------

local function readLink()
  local t = io.load(ac.dirname() .. '/link.txt')
  base = t and t:match('^(http://127%.0%.0%.1:%d+/%x+/)%s*$') or nil
end

local function take(err, response)
  waiting = false
  if err or not response or response.status ~= 200 then
    silent = silent + 1
    if silent > 8 then state = nil end -- the program was closed
    if silent % 10 == 9 then readLink() end -- or restarted with a new secret
    return
  end
  local ok, data = pcall(JSON.parse, response.body)
  if ok and type(data) == 'table' then state, silent = data, 0 end
end

local function ask()
  if waiting or clock < nextAsk then return end
  if not base then readLink() end
  nextAsk = clock + (not base and 3 or silent > 8 and 2 or 0.1)
  if not base then return end
  waiting = true
  web.get(base .. 'state', take)
end

local function send(what, value)
  if not base then return end
  web.get(base .. 'do/' .. what .. (value and '/' .. math.floor(value + 0.5) or ''), function(err, r) if not err and r and r.status == 200 then take(err, r) end end)
end

-- ---------- pictures ----------

local faces = {}
local function face(id)
  if id == '' or not base then return nil end
  if faces[id] == nil then
    faces[id] = false
    web.get(base .. 'face/' .. id, function(err, r)
      if not err and r and r.status == 200 and #r.body > 100 then faces[id] = ui.decodeImage(r.body) or false end
    end)
  end
  return faces[id] or nil
end

local palette = { rgbm(0.78, 0.25, 0.3, 1), rgbm(0.27, 0.5, 0.78, 1), rgbm(0.8, 0.42, 0.6, 1), rgbm(0.72, 0.5, 0.2, 1), rgbm(0.52, 0.36, 0.72, 1), rgbm(0.45, 0.45, 0.52, 1) } -- no greens: green means talking
local function paint(name)
  local n = 0
  for i = 1, #name do n = (n * 31 + name:byte(i)) % 100003 end
  return palette[n % #palette + 1]
end

local function write(text, size, x, y, color, bold)
  ui.pushDWriteFont(bold and 'Segoe UI;Weight=SemiBold' or 'Segoe UI')
  ui.dwriteDrawText(text, size, vec2(x, y), color)
  ui.popDWriteFont()
end

local function measure(text, size, bold)
  ui.pushDWriteFont(bold and 'Segoe UI;Weight=SemiBold' or 'Segoe UI')
  local w = ui.measureDWriteText(text, size)
  ui.popDWriteFont()
  return w
end

local function box(text, size, p1, p2, color, bold, align)
  ui.pushDWriteFont(bold and 'Segoe UI;Weight=SemiBold' or 'Segoe UI')
  ui.dwriteDrawTextClipped(text, size, p1, p2, align or ui.Alignment.Center, ui.Alignment.Center, false, color)
  ui.popDWriteFont()
end

-- ---------- who is talking ----------

local shown = {} -- by key: how visible each person is, so they fade in and out
local moving = {} -- what is being dragged: place while dragging, and the grab point
local editing = false -- the menu's Overlay page is open: show examples that can be dragged

-- Places are stored in thousandths of the screen, so they fit every screen size. -1 means the usual place.
local function place(what, x, y, usual)
  local m, screen = moving[what], ac.getUI().windowSize
  if m then return m.at end
  if x < 0 then return usual end
  return vec2(x / 1000 * screen.x, y / 1000 * screen.y)
end

-- Parts of the game's own screen can sit underneath and take a click. While the mouse is over ours, it's ours.
local function claim(pos, size)
  local m = ui.mousePos()
  if m.x >= pos.x and m.y >= pos.y and m.x < pos.x + size.x and m.y < pos.y + size.y then ui.captureMouse(true) end
end

-- Call right after an invisible button. Follows the mouse while it is held, and saves the place when let go.
local function dragged(what, at, low, high)
  local m = moving[what]
  if ui.itemActive() then
    local mouse = ui.mousePos()
    if not m then m = { grab = mouse - at, from = at:clone() }; moving[what] = m end
    m.held, m.left = true, 1
    m.at = vec2(math.clamp(mouse.x - m.grab.x, low.x, high.x), math.clamp(mouse.y - m.grab.y, low.y, high.y))
    if m.at:distance(m.from) > 3 then m.moved = true end
  elseif m then
    local screen = ac.getUI().windowSize
    if m.held then
      m.held = false
      if m.moved then send(what, math.floor(m.at.x / screen.x * 1000 + 0.5) * 2000 + math.floor(m.at.y / screen.y * 1000 + 0.5)) end
    end
    m.left = m.left - ui.deltaTime() -- keep the new place until the program has it
    if m.left < 0 or not m.moved then moving[what] = nil end
  end
end

local function speakers(dt)
  local now = {}
  if state then
    if state.showMe and (state.me.talking or editing) then now['me'] = { name = 'You', id = state.me.id, talking = state.me.talking or editing } end
    for _, p in ipairs(state.people or {}) do
      if p.talking or (state.showAll and not p.muted) then now['c' .. p.car] = { name = p.name, id = p.id, talking = p.talking } end
    end
    if editing and not next(now) then now['x1'] = { name = 'Example', id = '', talking = true } end
    if editing and not next(now, next(now)) then now['x2'] = { name = 'Friend', id = '', talking = not state.showAll } end
  end
  for key, p in pairs(now) do
    local s = shown[key] or { a = 0, lit = 1 }
    s.name, s.id, s.talking, s.last = p.name, p.id, p.talking, clock
    shown[key] = s
  end
  local list = {}
  for key, s in pairs(shown) do
    local stay = now[key] or (state and not key:match('^x') and clock - s.last < state.linger / 10)
    s.a = math.applyLag(s.a, stay and 1 or 0, stay and 0.7 or 0.9, dt)
    s.lit = math.applyLag(s.lit, now[key] and s.talking and 1 or 0, 0.8, dt)
    if s.a < 0.02 and not stay then shown[key] = nil else list[#list + 1] = { key = key, s = s } end
  end
  if not state or not (state.overlay or editing) or #list == 0 then return end
  table.sort(list, function(a, b) if (a.key == 'me') ~= (b.key == 'me') then return a.key == 'me' end return a.s.name < b.s.name end)

  local screen = ac.getUI().windowSize
  local k = math.max(0.8, screen.y / 1080) * state.size / 100
  local r, row, see = 24 * k, 62 * k, state.opacity / 100
  local cr, cb = state.corner % 2 == 1, state.corner >= 2
  -- the place is the middle of the first picture; people line up towards the middle of the screen
  local at = place('talkpos', state.talkX, state.talkY, vec2(cr and screen.x - 50 * k or 50 * k, cb and screen.y - 110 * k or 92 * k))
  at = vec2(math.clamp(at.x, r + 4 * k, screen.x - r - 4 * k), math.clamp(at.y, r + 4 * k, screen.y - r - 4 * k))
  local right, up = at.x > screen.x / 2, at.y > screen.y * 0.6
  local side, width, height = r + 12 * k, 380 * k, row * #list + 14 * k
  local pos = vec2(right and at.x + side - width or at.x - side, up and at.y + r + 12 * k - height or at.y - r - 12 * k)
  ui.transparentWindow('acshSpeakers', pos, vec2(width, height), true, editing, function()
    if editing then
      claim(pos, vec2(width, height))
      ui.setCursor(vec2(0, 0))
      ui.invisibleButton('dragspeakers', vec2(width, height))
      local on = ui.itemHovered() or ui.itemActive()
      if on then ui.setMouseCursor(ui.MouseCursor.ResizeAll) end
      dragged('talkpos', at, vec2(r + 4 * k, r + 4 * k), vec2(screen.x - r - 4 * k, screen.y - r - 4 * k))
      ui.drawRectFilled(vec2(1, 1), vec2(width - 1, height - 1), rgbm(1, 0.17, 0.27, on and 0.16 or 0.08), 10 * k)
      ui.drawRect(vec2(1, 1), vec2(width - 1, height - 1), fade(HOT, on and 1 or 0.6), 10 * k, 15, 2 * k)
      box('Drag me', 14 * k, vec2(right and 14 * k or width - 90 * k, 4 * k), vec2(right and 90 * k or width - 14 * k, 26 * k), HOT, true)
    end
    for i, e in ipairs(list) do
      local s, line = e.s, up and #list - i or i - 1
      local goal = line * row + r + 12 * k
      s.y = s.y and math.applyLag(s.y, goal, 0.8, dt) or goal
      local a = s.a * see * (0.5 + 0.5 * s.lit)
      local c = vec2((right and width - side or side) + (right and 1 or -1) * (1 - s.a) * 30 * k, s.y)
      local f = face(s.id)
      ui.drawCircleFilled(c, r + 3 * k, fade(rgbm(0, 0, 0, 0.45), a), 40)
      if f and ui.isImageReady(f) then
        ui.drawImageRounded(f, c - r, c + r, rgbm(1, 1, 1, a), vec2(0, 0), vec2(1, 1), r)
      else
        ui.drawCircleFilled(c, r, fade(paint(s.name), a), 40)
        box(s.name:sub(1, 1):upper(), 22 * k, c - r, c + r, fade(TEXT, a), true)
      end
      ui.drawCircle(c, r + 1.5 * k, fade(GREEN, s.a * see * s.lit), 48, 3 * k)
      if state.names then
        local w = math.min(measure(s.name, 17 * k, true).x, 250 * k)
        local x1 = right and c.x - r - 32 * k - w or c.x + r + 12 * k
        ui.drawRectFilled(vec2(x1, c.y - 15 * k), vec2(x1 + w + 20 * k, c.y + 15 * k), rgbm(0.08, 0.08, 0.09, 0.78 * a), 5 * k)
        box(s.name, 17 * k, vec2(x1 + 10 * k, c.y - 15 * k), vec2(x1 + w + 12 * k, c.y + 14 * k), fade(TEXT, a), true, ui.Alignment.Start)
      end
    end
  end)
end

-- ---------- menu parts ----------

local k, hover, drag, tab, sure, sureUntil = 1, {}, nil, 1, nil, 0

-- Two red lines chasing each other around a button, like in the program.
local function ring(p1, p2, a)
  if a < 0.02 then return end
  local w, h = p2.x - p1.x, p2.y - p1.y
  local len = 2 * (w + h)
  local function at(d)
    d = d % len
    if d < w then return vec2(p1.x + d, p1.y) elseif d < w + h then return vec2(p2.x, p1.y + d - w)
    elseif d < 2 * w + h then return vec2(p2.x - (d - w - h), p2.y) else return vec2(p1.x, p2.y - (d - 2 * w - h)) end
  end
  for n = 0, 1 do
    local start, last = clock / 1.8 * len + n * len / 2, nil
    for i = 0, 12 do
      local p = at(start + i / 12 * len * 0.17)
      if last then ui.drawLine(last, p, fade(HOT, a), 2 * k) end
      last = p
    end
  end
end

local function area(id, x, y, w, h)
  ui.setCursor(vec2(x, y))
  local hit = ui.invisibleButton(id, vec2(w, h))
  local on = ui.itemHovered()
  hover[id] = math.applyLag(hover[id] or 0, on and 1 or 0, 0.82, ui.deltaTime())
  return hit, hover[id]
end

local function button(id, label, x, y, w, h, red)
  local hit, a = area(id, x, y, w, h)
  local up = -3 * k * a
  local p1, p2 = vec2(x, y + up), vec2(x + w, y + h + up)
  if a > 0.02 then ui.drawRectFilled(vec2(x + 3 * k, y + 4 * k), vec2(x + w - 3 * k, y + h + 3 * k), rgbm(0, 0, 0, 0.5 * a), 7 * k) end
  ui.drawRectFilled(p1, p2, red and RED or FIELD, 7 * k)
  ui.drawRectFilled(p1, p2, rgbm(1, 1, 1, 0.07 * a), 7 * k)
  box(label, 15 * k, p1 + vec2(6 * k, 0), p2 - vec2(6 * k, 0), TEXT, true)
  ring(p1 - 3 * k, p2 + 3 * k, a)
  return hit
end

local function switch(id, label, on, x, y, w)
  local hit, a = area(id, x, y, w, 30 * k)
  hover[id .. 's'] = math.applyLag(hover[id .. 's'] or (on and 1 or 0), on and 1 or 0, 0.8, ui.deltaTime())
  local t = hover[id .. 's']
  local p = vec2(x, y + 4 * k)
  ui.drawRectFilled(p, p + vec2(42, 22) * k, FIELD, 11 * k)
  ui.drawRectFilled(p, p + vec2(42, 22) * k, fade(RED, t), 11 * k)
  ui.drawCircleFilled(p + vec2(11 + 20 * t, 11) * k, (8 + a) * k, TEXT, 24)
  write(label, 15 * k, x + 54 * k, y + 4 * k, TEXT)
  return hit
end

local function slider(id, label, value, from, to, step, x, y, w, format)
  local _, a = area(id, x, y + 22 * k, w, 24 * k)
  if ui.itemActive() then
    local part = math.saturateN((ui.mouseLocalPos().x - x - 8 * k) / (w - 16 * k))
    local v = math.floor((from + part * (to - from)) / step + 0.5) * step
    if not drag or drag.id ~= id then drag = { id = id, sent = value, at = 0 } end
    drag.value = v
    if v ~= drag.sent and clock > drag.at then drag.sent, drag.at = v, clock + 0.12; send(id, v) end
  elseif drag and drag.id == id then
    if drag.value ~= drag.sent then send(id, drag.value); drag.sent = drag.value end
    drag.left = (drag.left or 0.5) - ui.deltaTime() -- keep showing the new value until the program has it
    if drag.left < 0 then drag = nil end
  end
  local v = drag and drag.id == id and drag.value or value
  hover[id .. 'v'] = math.applyLag(hover[id .. 'v'] or v, v, 0.75, ui.deltaTime())
  write(label .. ': ' .. format(v), 14 * k, x, y, SOFT)
  local yy, xx = y + 34 * k, x + 8 * k + math.saturateN((hover[id .. 'v'] - from) / (to - from)) * (w - 16 * k)
  ui.drawRectFilled(vec2(x, yy - 2 * k), vec2(x + w, yy + 2 * k), rgbm(0.23, 0.176, 0.19, 1), 2 * k)
  ui.drawRectFilled(vec2(x, yy - 2 * k), vec2(xx, yy + 2 * k), RED, 2 * k)
  if a > 0.02 then ui.drawCircleFilled(vec2(xx, yy), (8 + 5 * a) * k, rgbm(1, 0.17, 0.27, 0.25 * a), 24) end
  ui.drawCircleFilled(vec2(xx, yy), (7.5 + a) * k, RED, 24)
end

-- Kick and ban need a second press within three seconds.
local function careful(id, label, x, y, w, h, red, act)
  local armed = sure == id and clock < sureUntil
  if button(id, armed and 'Sure?' or label, x, y, w, h, red or armed) then
    if armed then sure = nil; act() else sure, sureUntil = id, clock + 3 end
  end
end

-- ---------- menu pages ----------

local function percent(v) return v .. '%' end

local function pageVoice(x, y, w)
  local v = state.voice
  local half = (w - 12 * k) / 2
  ui.drawCircleFilled(vec2(x + 6 * k, y + 11 * k), 5 * k, v.on and (state.me.talking and HOT or GREEN) or SOFT, 20)
  write(v.text, 15 * k, x + 20 * k, y, TEXT, true)
  y = y + 34 * k
  if switch('voice', 'Voice chat', v.use, x, y, half) then send('voice', v.use and 0 or 1) end
  if button('muteme', state.me.muted and 'Unmute me' or 'Mute me', x + half + 12 * k, y - 2 * k, half, 34 * k, state.me.muted) then send('muteme') end
  y = y + 48 * k
  if button('hold', 'Push to talk', x, y, half, 34 * k, not v.openMic) then send('openmic', 0) end
  if button('open', 'Open mic', x + half + 12 * k, y, half, 34 * k, v.openMic) then send('openmic', 1) end
  y = y + 48 * k
  if v.openMic then
    slider('gate', 'Mic starts at', v.gate, 0, 100, 5, x, y, w, function(n) return n < 30 and 'a whisper' or n < 65 and 'normal talking' or 'loud talking' end)
    ui.drawRectFilled(vec2(x + 8 * k, y + 47 * k), vec2(x + 8 * k + (w - 16 * k) * math.saturateN(v.level), y + 50 * k), GREEN, 1.5 * k)
  elseif button('bindtalk', state.binding == 'talk' and 'Press a key or wheel button... (Esc to cancel)' or 'Talk button: ' .. v.key .. '  (change)', x, y, w, 34 * k) then send('bindtalk') end
  y = y + 58 * k
  slider('volume', "Friends' volume", v.volume, 0, 200, 10, x, y, w, percent)
  y = y + 60 * k
  if button('mic', 'Microphone: ' .. v.mic, x, y, w, 34 * k) then send('mic') end
  y = y + 42 * k
  if button('speaker', 'Speakers: ' .. v.speaker, x, y, w, 34 * k) then send('speaker') end
  y = y + 42 * k
  if button('test', v.test ~= '' and v.test or 'Test my microphone', x, y, w, 34 * k) then send('test') end
end

local function pagePlayers(x, y, w)
  local h, any = state.host, state.host ~= nil
  if #(state.people or {}) > 0 then
    write('Voice chat', 14 * k, x, y, SOFT)
    y = y + 26 * k
    for i, p in ipairs(state.people) do
      if i > 5 then break end
      any = true
      ui.drawCircleFilled(vec2(x + 6 * k, y + 15 * k), 5 * k, p.talking and GREEN or FIELD, 20)
      box(p.name, 15 * k, vec2(x + 20 * k, y), vec2(x + w - 110 * k, y + 30 * k), TEXT, true, ui.Alignment.Start)
      if button('mute' .. p.car, p.muted and 'Unmute' or 'Mute', x + w - 96 * k, y, 96 * k, 30 * k, p.muted) then send('mute', p.car) end
      y = y + 40 * k
    end
    y = y + 8 * k
  end
  if h then
    write('On your server' .. (#h.players == 0 and ': only you' or ''), 14 * k, x, y, SOFT)
    y = y + 26 * k
    for i, p in ipairs(h.players) do
      if i > 6 then write('and ' .. (#h.players - 6) .. ' more in AC Server Host', 14 * k, x, y, SOFT) break end
      any = true
      box(p.name, 15 * k, vec2(x, y - 4 * k), vec2(x + w - 200 * k, y + 18 * k), TEXT, true, ui.Alignment.Start)
      box(p.model, 12 * k, vec2(x, y + 15 * k), vec2(x + w - 200 * k, y + 32 * k), SOFT, false, ui.Alignment.Start)
      careful('kick' .. p.car, 'Kick', x + w - 188 * k, y, 88 * k, 30 * k, false, function() send('kick', p.car) end)
      careful('ban' .. p.car, 'Ban', x + w - 92 * k, y, 92 * k, 30 * k, true, function() send('ban', p.car) end)
      y = y + 42 * k
    end
  end
  if not any then write('Nobody else is here yet.', 15 * k, x, y, SOFT) end
end

local function pageOverlay(x, y, w)
  local half = (w - 12 * k) / 2
  if switch('overlay', 'Show who is talking', state.overlay, x, y, half) then send('overlay', state.overlay and 0 or 1) end
  if switch('names', 'Show names', state.names, x + half + 12 * k, y, half) then send('names', state.names and 0 or 1) end
  y = y + 38 * k
  if switch('showme', 'Show me too', state.showMe, x, y, half) then send('showme', state.showMe and 0 or 1) end
  if switch('showall', 'Always show everyone', state.showAll, x + half + 12 * k, y, half) then send('showall', state.showAll and 0 or 1) end
  y = y + 46 * k
  slider('size', 'Size', state.size, 60, 200, 10, x, y, half, percent)
  slider('opacity', 'Visibility', state.opacity, 20, 100, 10, x + half + 12 * k, y, half, percent)
  y = y + 60 * k
  slider('linger', 'Stays after talking', state.linger, 0, 50, 5, x, y, w, function(n) return string.format('%.1f seconds', n / 10) end)
  y = y + 62 * k
  write('Drag the red box anywhere on the screen, or pick a corner:', 14 * k, x, y, SOFT)
  y = y + 26 * k
  local corners, q = { 'Top left', 'Top right', 'Bottom left', 'Bottom right' }, (w - 24 * k) / 4
  for i, n in ipairs(corners) do if button('corner' .. i, n, x + (i - 1) * (q + 8 * k), y, q, 34 * k, state.talkX < 0 and state.corner == i - 1) then moving.talkpos = nil; send('corner', i - 1) end end
end

local function pageMore(x, y, w)
  if button('bindmenu', state.binding == 'menu' and 'Press a key or wheel button... (Esc to cancel)' or 'Button for this menu: ' .. state.menuKey .. '  (change)', x, y, w, 34 * k) then send('bindmenu') end
  y = y + 52 * k
  slider('menusize', 'Menu size', state.menuSize, 70, 150, 10, x, y, w, percent)
  y = y + 62 * k
  local half = (w - 12 * k) / 2
  if button('menuhome', 'Put the menu back on top', x, y, half, 34 * k) then moving.menupos = nil; send('menuhome') end
  if button('lookreset', 'Reset overlay and menu', x + half + 12 * k, y, half, 34 * k) then moving = {}; send('lookreset') end
  y = y + 42 * k
  write('To move this menu, drag it by its title.', 14 * k, x, y, SOFT)
  y = y + 40 * k
  if state.host then
    write('Your server: ' .. state.host.name, 14 * k, x, y, SOFT)
    y = y + 26 * k
    if switch('hostvoice', 'Voice chat on my server', state.host.voice, x, y, w) then send('hostvoice', state.host.voice and 0 or 1) end
    y = y + 40 * k
    slider('range', 'Voices carry', state.host.range, 30, 300, 10, x, y, w, function(n) return n .. ' meters' end)
  end
end

-- ---------- the drop-down ----------

local open, menuScale = 0, nil
local function menu(dt)
  local want = state and state.menu
  open = math.applyLag(open, want and 1 or 0, want and 0.84 or 0.8, dt)
  editing = want and tab == 3 or false
  if open < 0.01 or not state then return end
  local screen = ac.getUI().windowSize
  if not (drag and drag.id == 'menusize') then menuScale = state.menuSize / 100 end -- resizing while the slider moves would pull it out of your hand
  k = math.min(math.max(0.8, screen.y / 1080) * (menuScale or 1), screen.y / 520)
  local size = vec2(580, 500) * k
  local low, high = vec2(0, 0), vec2(math.max(0, screen.x - size.x), math.max(0, screen.y - size.y))
  local at = place('menupos', state.menuX, state.menuY, vec2((screen.x - size.x) / 2, 0))
  at = vec2(math.clamp(at.x, low.x, high.x), math.clamp(at.y, low.y, high.y))
  local docked = at.y < 6 * k
  local pos = vec2(at.x, at.y - (at.y + size.y) * (1 - open)) -- always drops down from the top, to wherever it lives
  ui.transparentWindow('acshMenu', pos, size, true, true, function()
    local top = vec2(0, docked and -12 * k or 0)
    ui.drawRectFilled(top, size - vec2(0, 4 * k), DARK, 14 * k)
    ui.drawRect(top, size - vec2(0, 4 * k), rgbm(0.2, 0.153, 0.165, 1), 14 * k, 15, 1.5 * k)
    ui.drawRectFilled(vec2(24 * k, size.y - 7 * k), vec2(size.x - 24 * k, size.y - 4 * k), RED, 1.5 * k)

    claim(pos, size)
    ui.setCursor(vec2(0, 0))
    ui.invisibleButton('dragmenu', vec2(size.x - 108 * k, 54 * k))
    local grip = ui.itemHovered() or ui.itemActive()
    if grip then ui.setMouseCursor(ui.MouseCursor.ResizeAll) end
    if open > 0.97 then dragged('menupos', at, low, high) end
    hover.grip = math.applyLag(hover.grip or 0, grip and 1 or 0, 0.82, dt)
    write('AC Server Host', 19 * k, 24 * k, 16 * k, TEXT, true)
    write('v' .. state.version, 13 * k, 24 * k + measure('AC Server Host', 19 * k, true).x + 10 * k, 22 * k, SOFT)
    for i = 0, 5 do ui.drawCircleFilled(vec2(size.x / 2 + 60 * k + (i % 3) * 8 * k, 26 * k + math.floor(i / 3) * 8 * k), 2 * k, fade(TEXT, 0.25 + 0.75 * hover.grip), 10) end
    if button('close', 'Close', size.x - 100 * k, 16 * k, 76 * k, 30 * k) then state.menu = false; send('menu', 0) end

    local pages = { 'Voice', 'Players', 'Overlay', 'More' }
    local w = (size.x - 48 * k - 24 * k) / 4
    for i, n in ipairs(pages) do
      local x, y = 24 * k + (i - 1) * (w + 8 * k), 58 * k
      local hit, a = area('tab' .. i, x, y, w, 32 * k)
      if hit then tab, sure = i, nil end
      box(n, 15 * k, vec2(x, y), vec2(x + w, y + 28 * k), tab == i and TEXT or SOFT, true)
      ui.drawRectFilled(vec2(x, y + 30 * k), vec2(x + w, y + 32 * k), FIELD)
      hover['line' .. i] = math.applyLag(hover['line' .. i] or 0, tab == i and 1 or a * 0.35, 0.8, dt)
      local l = hover['line' .. i] * w / 2
      ui.drawRectFilled(vec2(x + w / 2 - l, y + 30 * k), vec2(x + w / 2 + l, y + 32 * k), RED)
    end
    local x, y, inner = 24 * k, 108 * k, size.x - 48 * k
    if tab == 1 then pageVoice(x, y, inner) elseif tab == 2 then pagePlayers(x, y, inner) elseif tab == 3 then pageOverlay(x, y, inner) else pageMore(x, y, inner) end
    if state.note ~= '' then box(state.note, 14 * k, vec2(x, size.y - 34 * k), vec2(x + inner, size.y - 12 * k), GREEN, true) end
  end)
end

-- ---------- called by the game ----------

function script.update(dt)
  clock = clock + dt
  ask()
end

function script.fullscreenUI(dt)
  local d = ui.deltaTime()
  speakers(d)
  menu(d)
end

-- The small window in the game's own app list, for when the menu button is forgotten.
function script.windowMain(dt)
  if not state then ui.textWrapped('Open the AC Server Host program to use this.') return end
  ui.text('Menu button: ' .. state.menuKey)
  if ui.button('Open the menu', vec2(-0.1, 30)) then state.menu = true; send('menu', 1) end
end
