-- Hybrid UE4 HUD overlay: native UMG Viewport widgets (primary in FPS Chess, which has
-- no Blueprint AHUD ReceiveDrawHUD) + AHUD:ReceiveDrawHUD Canvas fallback.
-- Zero external DLL / ImGui dependency.

local Constants = require("core.constants")
local Geometry = require("core.board_geometry")
local CombatBridge = require("ue.combat_bridge")
local Compat = require("ue.compat")
local UmgOverlay = require("ue.umg_overlay")

local HudOverlay = {}
HudOverlay.__index = HudOverlay

local STRINGS = {
    en = {
        title = "FPS CHESS 4P MOD v" .. Constants.MOD_VERSION,
        menu_hint = "[INS/F8] Menu  [M] Map  [F9] Rebuild",
        spectator = "SPECTATING DUEL - Press [TAB] to switch camera: ",
        hotseat_hint = "HOT-SEAT: Pass controls to ",
        combat_duel = "1v1 DUEL",
        combat_2v2 = "2v2 TEAM SKIRMISH",
        combat_rumble = "4P ROYAL RUMBLE",
        combat_rumble_3p = "3P ROYAL RUMBLE",
        mode_ffa = "4P FFA",
        mode_2v2 = "2v2 TEAMS",
        mode_3p = "3P FFA",
        seat_inactive = "OFF (3P)",
        out = "OUT",
        pts = "pts",
        turn = "TURN",
        check = "CHECK!",
        f7_hint = "[F7] Quick Resolve",
        nav_hint = "UP/DOWN: Select  LEFT/RIGHT: Change  ENTER: Action  INS/F8: Close",
        items = {
            enabled = "3P / 4P Mode",
            game_mode = "Format (4P / 2v2 / 3P)",
            combat_mode = "FPS Combat Mode",
            arena_casualties = "Arena Casualties",
            tie_rule = "Double-KO Tie Rule",
            board_layout = "Board Layout (14x14)",
            elim_policy = "Eliminated Armies",
            strict_check = "Strict Check Rules",
            bside = "B-Side (Shiny) Pieces",
            seat1 = "Seat 1 - White (South)",
            seat2 = "Seat 2 - Blue (West)",
            seat3 = "Seat 3 - Red (North)",
            seat4 = "Seat 4 - Black (East)",
            language = "HUD Language",
            minimap = "Show 14x14 Minimap",
            action_rebuild = ">> Apply & Start / Rebuild Match",
            action_resign = ">> Resign Active Seat",
            action_diag = ">> Dump Runtime Diagnostics (F10)",
        },
        on = "ON",
        off = "OFF",
    },
    ru = {
        title = "FPS CHESS 4P МОД v" .. Constants.MOD_VERSION,
        menu_hint = "[INS/F8] Меню  [M] Карта  [F9] Пересоздать",
        spectator = "НАБЛЮДЕНИЕ ЗА ДУЭЛЬЮ - [TAB] сменить камеру: ",
        hotseat_hint = "HOT-SEAT: Ход игрока ",
        combat_duel = "ДУЭЛЬ 1v1",
        combat_2v2 = "БОЙ 2v2",
        combat_rumble = "КОРОЛЕВСКАЯ БИТВА 4P",
        combat_rumble_3p = "КОРОЛЕВСКАЯ БИТВА 3P",
        mode_ffa = "4P FFA",
        mode_2v2 = "2v2 КОМАНДЫ",
        mode_3p = "3P FFA (3 игрока)",
        seat_inactive = "ВЫКЛ (3P)",
        out = "ВЫБЫЛ",
        pts = "очк",
        turn = "ХОД",
        check = "ШАХ!",
        f7_hint = "[F7] Быстрый исход",
        nav_hint = "ВВЕРХ/ВНИЗ: Выбор  ВЛЕВО/ВПРАВО: Сменить  ENTER: Действие  INS/F8: Закрыть",
        items = {
            enabled = "Режим на 4 игроков (и 3P)",
            game_mode = "Формат (4P / 2v2 / 3P)",
            combat_mode = "Формат FPS-боя",
            arena_casualties = "Потери помощников",
            tie_rule = "Правило ничьей (KO)",
            board_layout = "Раскладка доски 14x14",
            elim_policy = "Фигуры выбывших",
            strict_check = "Строгие правила шаха",
            bside = "Фигуры B-Side (Shiny)",
            seat1 = "Место 1 - Белые (Юг)",
            seat2 = "Место 2 - Синие (Запад)",
            seat3 = "Место 3 - Красные (Север)",
            seat4 = "Место 4 - Чёрные (Восток)",
            language = "Язык интерфейса",
            minimap = "Мини-карта 14x14",
            action_rebuild = ">> Применить и запустить матч",
            action_resign = ">> Сдаться текущим игроком",
            action_diag = ">> Дамп диагностики (F10)",
        },
        on = "ВКЛ",
        off = "ВЫКЛ",
    },
}

local function cycle_value(list, cur, dir)
    local idx = 1
    for i, v in ipairs(list) do
        if v == cur then idx = i; break end
    end
    local next_idx = ((idx - 1 + dir) % #list) + 1
    return list[next_idx]
end

function HudOverlay.new(cfg, actions)
    local self = setmetatable({}, HudOverlay)
    self.cfg = cfg
    self.actions = actions or {}
    self.menu_open = false
    self.cursor = 1
    self.font = nil
    self.font_has_cyrillic = false
    self.font_probed = false
    self.toast_text = nil
    self.toast_until = 0
    self.spectator_label = "Overview"
    self._ahud_last_clock = -999
    self.umg = UmgOverlay.new(cfg)
    self.menu_keys = {
        "enabled", "game_mode", "combat_mode", "arena_casualties", "tie_rule",
        "board_layout", "elim_policy", "strict_check", "bside",
        "seat1", "seat2", "seat3", "seat4",
        "language", "minimap",
        "action_rebuild", "action_resign", "action_diag",
    }
    return self
end

--- Return localization table for UMG (UMG renders full UTF-8 / Cyrillic natively via FText).
function HudOverlay:get_umg_strings(requested_lang)
    local lang = (requested_lang == "ru") and "ru" or "en"
    return STRINGS[lang] or STRINGS.en, lang
end

--- Sync native UMG viewport widgets whenever AHUD:ReceiveDrawHUD is not actively firing.
function HudOverlay:sync_umg(state, force)
    if not self.umg then return false end
    -- Avoid duplicating UI if AHUD:ReceiveDrawHUD actually fired within the last second
    if (os.clock() - self._ahud_last_clock) < 1.0 then
        self.umg:hide_all()
        return false
    end
    return self.umg:sync(self, state, force)
end

function HudOverlay:hide_umg()
    if self.umg then
        self.umg:hide_all()
    end
end

function HudOverlay:show_toast(text, duration)
    self.toast_text = tostring(text)
    local dur = duration or (self.cfg.hud and self.cfg.hud.toast_duration_sec) or 4.5
    self.toast_until = os.clock() + dur
    Compat.info("TOAST: %s", self.toast_text)
end

function HudOverlay:toggle_menu()
    self.menu_open = not self.menu_open
    return self.menu_open
end

function HudOverlay:move_cursor(delta)
    if not self.menu_open then return end
    local n = #self.menu_keys
    self.cursor = ((self.cursor - 1 + delta) % n) + 1
end

function HudOverlay:adjust_current(dir)
    if not self.menu_open then return end
    local key = self.menu_keys[self.cursor]
    local a = self.actions

    if key == "enabled" then
        self.cfg.enabled_by_default = not self.cfg.enabled_by_default
        if a.on_config_changed then a.on_config_changed("enabled") end
    elseif key == "game_mode" then
        self.cfg.game_mode = cycle_value(Constants.GAME_MODES, self.cfg.game_mode, dir)
        if a.on_config_changed then a.on_config_changed("game_mode") end
    elseif key == "combat_mode" then
        self.cfg.combat_mode = cycle_value(Constants.COMBAT_MODES, self.cfg.combat_mode, dir)
        if a.on_config_changed then a.on_config_changed("combat_mode") end
    elseif key == "arena_casualties" then
        self.cfg.arena_casualties = cycle_value(Constants.CASUALTY_MODES, self.cfg.arena_casualties, dir)
        if a.on_config_changed then a.on_config_changed("arena_casualties") end
    elseif key == "tie_rule" then
        self.cfg.tie_rule = cycle_value(Constants.TIE_RULES, self.cfg.tie_rule, dir)
        if a.on_config_changed then a.on_config_changed("tie_rule") end
    elseif key == "board_layout" then
        self.cfg.board_layout = cycle_value(Constants.BOARD_LAYOUTS, self.cfg.board_layout, dir)
        if a.on_config_changed then a.on_config_changed("board_layout") end
    elseif key == "elim_policy" then
        self.cfg.rules.elimination_policy = cycle_value(Constants.ELIMINATION_POLICIES, self.cfg.rules.elimination_policy, dir)
        if a.on_config_changed then a.on_config_changed("elim_policy") end
    elseif key == "strict_check" then
        self.cfg.rules.strict_check_rules = not self.cfg.rules.strict_check_rules
        if a.on_config_changed then a.on_config_changed("strict_check") end
    elseif key == "bside" then
        self.cfg.use_bside_pieces = not self.cfg.use_bside_pieces
        if a.on_config_changed then a.on_config_changed("bside") end
    elseif key == "seat1" or key == "seat2" or key == "seat3" or key == "seat4" then
        local sid = tonumber(key:sub(5))
        if a.on_toggle_seat then a.on_toggle_seat(sid) end
    elseif key == "language" then
        self.cfg.hud.language = (self.cfg.hud.language == "ru") and "en" or "ru"
    elseif key == "minimap" then
        self.cfg.hud.show_minimap = not self.cfg.hud.show_minimap
    end
end

function HudOverlay:confirm_current()
    if not self.menu_open then return end
    local key = self.menu_keys[self.cursor]
    local a = self.actions
    if key == "action_rebuild" then
        self.menu_open = false
        if a.on_rebuild then a.on_rebuild() end
    elseif key == "action_resign" then
        self.menu_open = false
        if a.on_resign then a.on_resign() end
    elseif key == "action_diag" then
        if a.on_diagnostics then a.on_diagnostics() end
    else
        self:adjust_current(1)
    end
end

function HudOverlay:_resolve_font()
    if self.font_probed then return self.font end
    self.font_probed = true
    local roboto = Compat.static_find("/Engine/EngineFonts/Roboto.Roboto")
    if Compat.is_valid(roboto) then
        self.font = roboto
        self.font_has_cyrillic = true
        return self.font
    end
    local small = Compat.static_find("/Engine/EngineFonts/SmallFont.SmallFont")
    if Compat.is_valid(small) then
        self.font = small
        self.font_has_cyrillic = false
    end
    return self.font
end

function HudOverlay:_lang_table()
    local req = (self.cfg.hud and self.cfg.hud.language) or "en"
    if req == "ru" and self.font_has_cyrillic then
        return STRINGS.ru, "ru"
    end
    return STRINGS.en, "en"
end

function HudOverlay:_format_item_value(key, S, session_mgr)
    if key == "enabled" then return self.cfg.enabled_by_default and S.on or S.off
    elseif key == "game_mode" then
        if self.cfg.game_mode == "teams_2v2" then return S.mode_2v2
        elseif self.cfg.game_mode == "ffa_3p" then return S.mode_3p
        end
        return S.mode_ffa
    elseif key == "combat_mode" then return self.cfg.combat_mode
    elseif key == "arena_casualties" then return self.cfg.arena_casualties
    elseif key == "tie_rule" then return self.cfg.tie_rule
    elseif key == "board_layout" then return self.cfg.board_layout
    elseif key == "elim_policy" then return self.cfg.rules.elimination_policy
    elseif key == "strict_check" then return self.cfg.rules.strict_check_rules and S.on or S.off
    elseif key == "bside" then return self.cfg.use_bside_pieces and S.on or S.off
    elseif key == "seat1" or key == "seat2" or key == "seat3" or key == "seat4" then
        local sid = tonumber(key:sub(5))
        if not Constants.is_seat_active(self.cfg.game_mode, sid) then
            return S.seat_inactive
        end
        local sl = session_mgr and session_mgr.seats[sid]
        if sl then
            return string.format("%s (%s)", sl.control:upper(), sl.label)
        end
        return (self.cfg.seat_types[sid] or "bot"):upper()
    elseif key == "language" then return (self.cfg.hud.language or "en"):upper()
    elseif key == "minimap" then return self.cfg.hud.show_minimap and S.on or S.off
    end
    return ""
end

local function rect(hud, r, g, b, a, x, y, w, h)
    Compat.call(hud, "DrawRect", { R = r, G = g, B = b, A = a }, x, y, w, h)
end

local function text(hud, str, r, g, b, a, x, y, font, scale)
    Compat.call(hud, "DrawText", tostring(str), { R = r, G = g, B = b, A = a }, x, y, font, scale or 1.0, false)
end

--- Render HUD inside `/Script/Engine.HUD:ReceiveDrawHUD(SizeX, SizeY)`.
function HudOverlay:draw(hud, size_x, size_y, state)
    if not (self.cfg.hud and self.cfg.hud.enabled) then return end
    if not Compat.is_valid(hud) then return end
    self._ahud_last_clock = os.clock()
    if self.umg then self.umg:hide_all() end

    local font = self:_resolve_font()
    local S, lang = self:_lang_table()
    local sc = (self.cfg.hud and self.cfg.hud.scale) or 1.0
    local W = (type(size_x) == "number" and size_x > 0) and size_x or 1920
    local H = (type(size_y) == "number" and size_y > 0) and size_y or 1080
    local game = state.game
    local session_mgr = state.session_mgr
    local combat = state.combat_bridge
    local board_bridge = state.board_bridge

    -- 1. Top status bar (when 4P match active)
    if game and self.cfg.enabled_by_default then
        local bar_w = 780 * sc
        local bar_h = 62 * sc
        local bx = (W - bar_w) * 0.5
        local by = 12 * sc

        rect(hud, 0.05, 0.06, 0.09, 0.84, bx, by, bar_w, bar_h)
        rect(hud, 0.90, 0.72, 0.28, 0.90, bx, by, bar_w, 2.5 * sc)

        local active_n = game.get_active_seat_count and game:get_active_seat_count() or Constants.active_seat_count(game.opts.game_mode)
        local mode_badge = (game.opts.game_mode == "teams_2v2") and S.mode_2v2
            or (game.opts.game_mode == "ffa_3p") and S.mode_3p
            or S.mode_ffa
        text(hud, string.format("%s | %s | Ply %d", mode_badge, self.cfg.combat_mode, game.ply),
            0.94, 0.82, 0.42, 1.0, bx + 12 * sc, by + 6 * sc, font, 0.95 * sc)
        text(hud, S.menu_hint, 0.68, 0.72, 0.78, 0.9, bx + bar_w - 295 * sc, by + 6 * sc, font, 0.85 * sc)

        -- Active seat chips (3 for ffa_3p, 4 for ffa / teams_2v2)
        local gap = 3 * sc
        local chip_w = (bar_w - 20 * sc - (active_n - 1) * gap) / active_n
        local chip_y = by + 26 * sc
        local chip_h = 28 * sc
        for s = 1, active_n do
            local cx = bx + 10 * sc + (s - 1) * (chip_w + gap)
            local st = game.seats[s]
            local sinfo = Constants.SEATS[s]
            local col = sinfo.hud_color
            local is_turn = (not game.game_over) and (game.turn == s)

            if is_turn then
                rect(hud, col.R * 0.35, col.G * 0.35, col.B * 0.35, 0.95, cx, chip_y, chip_w, chip_h)
                rect(hud, col.R, col.G, col.B, 1.0, cx, chip_y + chip_h - 3 * sc, chip_w, 3 * sc)
            else
                rect(hud, 0.11, 0.12, 0.16, 0.78, cx, chip_y, chip_w, chip_h)
            end

            -- Color swatch
            rect(hud, col.R, col.G, col.B, st.alive and 1.0 or 0.3, cx + 5 * sc, chip_y + 6 * sc, 10 * sc, 16 * sc)

            local sname = (lang == "ru") and sinfo.name_ru or sinfo.name_en
            local status_txt = st.alive and (tostring(st.score) .. " " .. S.pts) or S.out
            if is_turn and game.opts.strict_check_rules and game:is_in_check(s) then
                status_txt = S.check
            end
            local tr, tg, tb = st.alive and 0.96 or 0.50, st.alive and 0.96 or 0.50, st.alive and 0.96 or 0.52
            text(hud, string.format("%s: %s", sname, status_txt),
                tr, tg, tb, 1.0, cx + 20 * sc, chip_y + 5 * sc, font, 0.92 * sc)
        end

        -- Team score strip in 2v2 mode
        if game.opts.game_mode == "teams_2v2" then
            local t1, t2 = game:get_team_score(1), game:get_team_score(2)
            local ty = by + bar_h + 4 * sc
            rect(hud, 0.06, 0.07, 0.10, 0.75, bx + 190 * sc, ty, bar_w - 380 * sc, 22 * sc)
            text(hud, string.format("%s: %d   vs   %s: %d",
                (lang == "ru") and Constants.TEAMS[1].short_ru or Constants.TEAMS[1].short_en, t1,
                (lang == "ru") and Constants.TEAMS[2].short_ru or Constants.TEAMS[2].short_en, t2),
                0.92, 0.92, 0.96, 1.0, bx + 275 * sc, ty + 3 * sc, font, 0.88 * sc)
        end

        -- Active FPS combat / spectator banner
        if combat and combat:is_in_combat() then
            local enc = combat.active_encounter
            local rumble_lbl = (#enc.combatants == 3 or game.opts.game_mode == "ffa_3p") and S.combat_rumble_3p or S.combat_rumble
            local clabel = (enc.kind == "team_2v2") and S.combat_2v2
                or (enc.kind == "royal_rumble") and rumble_lbl
                or S.combat_duel
            local cy = H - 84 * sc
            rect(hud, 0.09, 0.04, 0.05, 0.84, (W - 520 * sc) * 0.5, cy, 520 * sc, 48 * sc)
            text(hud, clabel .. "  |  " .. S.f7_hint, 1.0, 0.82, 0.32, 1.0,
                (W - 520 * sc) * 0.5 + 16 * sc, cy + 6 * sc, font, 1.05 * sc)

            local is_spec = false
            local local_s = session_mgr and session_mgr.local_seat or 1
            for _, sp in ipairs(enc.spectators) do
                if sp == local_s then is_spec = true; break end
            end
            if is_spec then
                text(hud, S.spectator .. tostring(self.spectator_label), 0.88, 0.92, 1.0, 1.0,
                    (W - 520 * sc) * 0.5 + 16 * sc, cy + 26 * sc, font, 0.88 * sc)
            end
        elseif session_mgr and session_mgr:is_hotseat_mode() and not game.game_over then
            local sinfo = Constants.SEATS[game.turn]
            local sname = (lang == "ru") and sinfo.name_ru or sinfo.name_en
            rect(hud, 0.05, 0.07, 0.11, 0.75, (W - 360 * sc) * 0.5, H - 56 * sc, 360 * sc, 30 * sc)
            text(hud, S.hotseat_hint .. sname, sinfo.hud_color.R, sinfo.hud_color.G, sinfo.hud_color.B, 1.0,
                (W - 360 * sc) * 0.5 + 16 * sc, H - 49 * sc, font, 0.98 * sc)
        end

        -- 2. Optional 14x14 cross minimap (bottom-right)
        if self.cfg.hud.show_minimap and not (combat and combat:is_in_combat()) then
            self:_draw_minimap(hud, W, H, sc, game, board_bridge)
        end

        -- 3. Victory banner
        if game.game_over then
            local banner = CombatBridge.format_winner_banner(game, lang)
            local vw, vh = 560 * sc, 72 * sc
            local vx, vy = (W - vw) * 0.5, (H - vh) * 0.5 - 120 * sc
            rect(hud, 0.04, 0.05, 0.08, 0.92, vx, vy, vw, vh)
            rect(hud, 0.95, 0.78, 0.25, 1.0, vx, vy, vw, 4 * sc)
            text(hud, banner, 1.0, 0.88, 0.36, 1.0, vx + 26 * sc, vy + 18 * sc, font, 1.35 * sc)
            text(hud, "[F9] New 4P Match", 0.84, 0.86, 0.90, 1.0, vx + 26 * sc, vy + 46 * sc, font, 0.92 * sc)
        end
    else
        -- Subtle corner pill when in main menu or 4P disabled
        rect(hud, 0.05, 0.06, 0.09, 0.72, 16 * sc, 16 * sc, 310 * sc, 28 * sc)
        text(hud, string.format("FPSChess4P [%s] - [INS/F8]", self.cfg.enabled_by_default and "ON" or "OFF"),
            0.90, 0.82, 0.45, 1.0, 26 * sc, 22 * sc, font, 0.92 * sc)
    end

    -- 4. Toast notification
    if self.toast_text and os.clock() < self.toast_until then
        local tw, th = 500 * sc, 32 * sc
        local tx, ty = (W - tw) * 0.5, 108 * sc
        rect(hud, 0.06, 0.09, 0.14, 0.90, tx, ty, tw, th)
        rect(hud, 0.32, 0.74, 1.0, 1.0, tx, ty, 4 * sc, th)
        text(hud, self.toast_text, 0.96, 0.98, 1.0, 1.0, tx + 14 * sc, ty + 8 * sc, font, 0.95 * sc)
    end

    -- 5. Interactive Settings Menu (Insert / F8)
    if self.menu_open then
        local mw = 520 * sc
        local row_h = 26 * sc
        local mh = (66 + #self.menu_keys * 26 + 34) * sc
        local mx = 28 * sc
        local my = 60 * sc

        rect(hud, 0.04, 0.05, 0.08, 0.93, mx, my, mw, mh)
        rect(hud, 0.92, 0.72, 0.25, 1.0, mx, my, mw, 3 * sc)
        text(hud, S.title, 0.98, 0.85, 0.38, 1.0, mx + 16 * sc, my + 14 * sc, font, 1.15 * sc)
        rect(hud, 0.25, 0.28, 0.34, 0.8, mx + 12 * sc, my + 44 * sc, mw - 24 * sc, 1.5 * sc)

        for i, key in ipairs(self.menu_keys) do
            local ry = my + (52 + (i - 1) * 26) * sc
            local selected = (i == self.cursor)
            if selected then
                rect(hud, 0.20, 0.34, 0.56, 0.85, mx + 10 * sc, ry, mw - 20 * sc, row_h - 2 * sc)
            end
            local label = S.items[key] or key
            local val = self:_format_item_value(key, S, session_mgr)
            local is_action = (key:sub(1, 7) == "action_")
            local lr, lg, lb = is_action and 0.98 or 0.92, is_action and 0.86 or 0.94, is_action and 0.42 or 0.96
            text(hud, (selected and "> " or "  ") .. label, lr, lg, lb, 1.0, mx + 16 * sc, ry + 4 * sc, font, 0.92 * sc)
            if val ~= "" then
                text(hud, "< " .. val .. " >", 0.58, 0.88, 1.0, 1.0, mx + mw - 205 * sc, ry + 4 * sc, font, 0.90 * sc)
            end
        end

        text(hud, S.nav_hint, 0.64, 0.68, 0.74, 1.0, mx + 14 * sc, my + mh - 24 * sc, font, 0.78 * sc)
    end
end

function HudOverlay:_draw_minimap(hud, W, H, sc, game, board_bridge)
    local cell = 12 * sc
    local pad = 10 * sc
    local total = Constants.BOARD_SIZE * cell
    local ox = W - total - pad - 18 * sc
    local oy = H - total - pad - 18 * sc

    rect(hud, 0.04, 0.05, 0.07, 0.76, ox - 6 * sc, oy - 6 * sc, total + 12 * sc, total + 12 * sc)

    local legal_set = {}
    if board_bridge and board_bridge.selected_legal then
        for _, m in ipairs(board_bridge.selected_legal) do
            legal_set[Geometry.square_key(m.to_x, m.to_y)] = true
        end
    end

    for _, sq in ipairs(Geometry.all_squares()) do
        local sx = ox + sq.x * cell
        -- Flip Y so North (Seat 3 Red) is at top, South (Seat 1 White) at bottom
        local sy = oy + (Constants.BOARD_SIZE - 1 - sq.y) * cell
        if legal_set[sq.key] then
            rect(hud, 0.28, 0.82, 0.42, 0.92, sx, sy, cell - 1, cell - 1)
        elseif sq.is_light then
            rect(hud, 0.68, 0.64, 0.58, 0.82, sx, sy, cell - 1, cell - 1)
        else
            rect(hud, 0.24, 0.23, 0.22, 0.82, sx, sy, cell - 1, cell - 1)
        end

        local p = game.grid[sq.key]
        if p then
            local col = p.dead and { R = 0.45, G = 0.45, B = 0.48 } or Constants.SEATS[p.seat].hud_color
            local m = (p.type == "king") and 1.5 * sc or 2.8 * sc
            rect(hud, col.R, col.G, col.B, 1.0, sx + m, sy + m, cell - 1 - m * 2, cell - 1 - m * 2)
            if p.type == "king" and not p.dead then
                rect(hud, 1.0, 0.88, 0.2, 1.0, sx + cell * 0.34, sy + cell * 0.34, cell * 0.28, cell * 0.28)
            end
        end
    end
end

return HudOverlay
