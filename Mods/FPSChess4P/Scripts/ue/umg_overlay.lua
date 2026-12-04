-- Native UMG Viewport overlay for FPS Chess (UE 4.26 / RE-UE4SS v3 & v4).
-- FPS Chess uses C++ AHUD without a Blueprint ReceiveDrawHUD event, so AHUD hooks
-- alone never render. This module creates lightweight HitTestInvisible UMG widgets
-- using three progressive strategies:
--   A) Viewport-owned UMG_ChatMessage_C + Border (matches proven FPS Chess 2026 mods)
--   B) Border + TextBlock mounted inside the active in-viewport UserWidget's CanvasPanel
--      (works immediately on the 3D Main Menu even before UMG_ChatMessage_C is loaded!)
--   C) Standalone /Script/UMG.UserWidget + CanvasPanel + Border + TextBlock fallback

local Constants = require("core.constants")
local Geometry = require("core.board_geometry")
local Compat = require("ue.compat")
local Reflection = require("ue.reflection")

local UmgOverlay = {}
UmgOverlay.__index = UmgOverlay

local VIS_COLLAPSED = 1
local VIS_HIT_TEST_INVISIBLE = 3

local PIECE_CHAR = {
    pawn = "p",
    knight = "n",
    bishop = "b",
    rook = "r",
    queen = "q",
    king = "k",
}

local SEAT_TAG = {
    [1] = "W",
    [2] = "B",
    [3] = "R",
    [4] = "K",
}

function UmgOverlay.new(cfg)
    local self = setmetatable({}, UmgOverlay)
    self.cfg = cfg
    self.boxes = {}         -- name -> box descriptor
    self.last_sig = nil
    self.last_retry_clock = -10.0
    self.tried_load_asset = false
    self.available = nil    -- nil=unknown, true=working, false=no UMG API (unit tests)
    self.logged_ready = false
    self.logged_fail = false
    return self
end

local function find_local_pc()
    local pcs = Compat.find_all("PlayerController")
    local first_valid = nil
    for _, pc in ipairs(pcs) do
        if Compat.is_valid(pc) then
            if not first_valid then first_valid = pc end
            local ok, is_local = Compat.call(pc, "IsLocalController")
            if ok and is_local == true then
                return pc
            end
        end
    end
    return first_valid
end

local function get_viewport_logical_size(pc)
    local layout_lib = Compat.static_find("/Script/UMG.Default__WidgetLayoutLibrary")
    if not Compat.is_valid(layout_lib) then
        return 1920, 1080
    end
    local ok_sz, sz = Compat.call(layout_lib, "GetViewportSize", pc)
    local ok_sc, dpi = Compat.call(layout_lib, "GetViewportScale", pc)
    if ok_sz and sz and type(sz.X) == "number" and sz.X > 0 and type(sz.Y) == "number" and sz.Y > 0 then
        local scale = (ok_sc and type(dpi) == "number" and dpi > 0.1) and dpi or 1.0
        return sz.X / scale, sz.Y / scale
    end
    return 1920, 1080
end

local function copy_existing_game_font(target_text_block, font_size)
    local all_tb = Compat.find_all("TextBlock")
    for _, tb in ipairs(all_tb) do
        if Compat.is_valid(tb) and Compat.obj_key(tb) ~= Compat.obj_key(target_text_block) then
            local f = Compat.get_prop(tb, "Font")
            if f ~= nil then
                local fo = nil
                pcall(function() fo = f.FontObject end)
                if fo ~= nil and Compat.is_valid(fo) then
                    local ok_set = Compat.call(target_text_block, "SetFont", f)
                    if ok_set then
                        if font_size then
                            pcall(function()
                                local cur = target_text_block.Font
                                if cur ~= nil then
                                    cur.Size = font_size
                                    target_text_block:SetFont(cur)
                                end
                            end)
                        end
                        return true
                    end
                end
            end
        end
    end
    return false
end

local function find_host_canvas_widget()
    local widgets = Compat.find_all("UserWidget")
    local count_vp = 0
    for _, w in ipairs(widgets) do
        if Compat.is_valid(w) then
            local ok_vp, in_vp = Compat.call(w, "IsInViewport")
            if ok_vp and in_vp == true then
                count_vp = count_vp + 1
                local tree = Compat.get_prop(w, "WidgetTree")
                local root = Compat.is_valid(tree) and Compat.get_prop(tree, "RootWidget") or nil
                if Compat.is_valid(tree) and Compat.is_valid(root) then
                    local rcls = Compat.get_short_name(Compat.get_class(root))
                    if rcls == "CanvasPanel" then
                        return w, tree, root, count_vp
                    end
                end
            end
        end
    end
    return nil, nil, nil, count_vp
end

-- Strategy A: Viewport-owned UMG_ChatMessage_C + dark Border background
function UmgOverlay:_create_chat_message_box(pc, z_order)
    local widget_lib = Compat.static_find("/Script/UMG.Default__WidgetBlueprintLibrary")
    if not Compat.is_valid(widget_lib) then
        return nil, "no_WidgetBlueprintLibrary"
    end

    local msg_path = "/Game/Blueprints/UI/HUD/UMG_ChatMessage.UMG_ChatMessage_C"
    local msg_cls = Compat.static_find(msg_path)
    if not Compat.is_valid(msg_cls) then
        msg_cls = Reflection.find_class("UMG_ChatMessage_C")
    end
    if not Compat.is_valid(msg_cls) and not self.tried_load_asset and type(LoadAsset) == "function" then
        self.tried_load_asset = true
        pcall(LoadAsset, msg_path)
        msg_cls = Compat.static_find(msg_path)
    end
    if not Compat.is_valid(msg_cls) then
        return nil, "UMG_ChatMessage_C_not_loaded"
    end

    local ok_w, widget = Compat.call(widget_lib, "Create", pc, msg_cls, pc)
    if not ok_w or not Compat.is_valid(widget) then
        return nil, "Create_failed:" .. tostring(widget)
    end

    local label = Compat.get_prop(widget, "ChatMessage")
    if not Compat.is_valid(label) then
        return nil, "ChatMessage_prop_missing"
    end

    local sender = Compat.get_prop(widget, "PlayerName")
    if Compat.is_valid(sender) then
        Compat.call(sender, "SetText", Compat.make_ftext(""))
        Compat.call(sender, "SetVisibility", VIS_COLLAPSED)
    end

    local bg, bg_slot = nil, nil
    local tree = Compat.get_prop(widget, "WidgetTree")
    local root = Compat.is_valid(tree) and Compat.get_prop(tree, "RootWidget") or nil
    if Compat.is_valid(tree) and Compat.is_valid(root) and Compat.get_short_name(Compat.get_class(root)) == "CanvasPanel" then
        local border_cls = Compat.static_find("/Script/UMG.Border")
        if Compat.is_valid(border_cls) then
            local ok_b, border = pcall(StaticConstructObject, border_cls, tree)
            if ok_b and Compat.is_valid(border) then
                Compat.call(border, "SetVisibility", VIS_HIT_TEST_INVISIBLE)
                local ok_s, slot = Compat.call(root, "AddChildToCanvas", border)
                if ok_s and Compat.is_valid(slot) then
                    Compat.call(slot, "SetAutoSize", false)
                    Compat.call(slot, "SetPosition", { X = 0, Y = 0 })
                    Compat.call(slot, "SetSize", { X = 1, Y = 1 })
                    Compat.call(slot, "SetZOrder", -1)
                    bg, bg_slot = border, slot
                end
            end
        end
    end

    local ok_vp, vp_err = Compat.call(widget, "AddToViewport", z_order)
    if not ok_vp then
        return nil, "AddToViewport_failed:" .. tostring(vp_err)
    end
    Compat.call(widget, "SetVisibility", VIS_HIT_TEST_INVISIBLE)
    return {
        kind = "viewport_widget",
        strategy = "chat_message",
        widget = widget,
        label = label,
        bg = bg,
        bg_slot = bg_slot,
        last_text = nil,
        visible = true,
    }, nil
end

-- Strategy B: Mount Border + TextBlock directly into the active in-viewport UserWidget's CanvasPanel
function UmgOverlay:_create_host_canvas_box(z_order, font_size)
    local host, tree, root, count_vp = find_host_canvas_widget()
    if not Compat.is_valid(host) then
        return nil, "no_host_canvas(in_vp=" .. tostring(count_vp) .. ")"
    end

    local border_cls = Compat.static_find("/Script/UMG.Border")
    local text_cls = Compat.static_find("/Script/UMG.TextBlock")
    if not (Compat.is_valid(border_cls) and Compat.is_valid(text_cls)) then
        return nil, "missing_UMG_Border_or_TextBlock"
    end

    local ok_b, bg = pcall(StaticConstructObject, border_cls, tree)
    local ok_t, label = pcall(StaticConstructObject, text_cls, tree)
    if not (ok_b and Compat.is_valid(bg) and ok_t and Compat.is_valid(label)) then
        return nil, "StaticConstructObject_failed"
    end

    Compat.call(bg, "SetVisibility", VIS_HIT_TEST_INVISIBLE)
    local ok_bs, bg_slot = Compat.call(root, "AddChildToCanvas", bg)
    if not (ok_bs and Compat.is_valid(bg_slot)) then
        return nil, "AddChildToCanvas_bg_failed:" .. tostring(bg_slot)
    end
    Compat.call(bg_slot, "SetAutoSize", false)
    Compat.call(bg_slot, "SetZOrder", z_order)

    copy_existing_game_font(label, font_size or 16)
    Compat.call(label, "SetVisibility", VIS_HIT_TEST_INVISIBLE)
    local ok_ts, text_slot = Compat.call(root, "AddChildToCanvas", label)
    if not (ok_ts and Compat.is_valid(text_slot)) then
        Compat.call(bg, "SetVisibility", VIS_COLLAPSED)
        return nil, "AddChildToCanvas_text_failed:" .. tostring(text_slot)
    end
    Compat.call(text_slot, "SetAutoSize", true)
    Compat.call(text_slot, "SetZOrder", z_order + 1)

    return {
        kind = "canvas_child",
        strategy = "host_canvas",
        host = host,
        widget = bg,
        label = label,
        bg = bg,
        bg_slot = bg_slot,
        text_slot = text_slot,
        last_text = nil,
        visible = true,
    }, nil
end

-- Strategy C: Raw /Script/UMG.UserWidget fallback
function UmgOverlay:_create_generic_text_box(pc, z_order, font_size)
    local widget_lib = Compat.static_find("/Script/UMG.Default__WidgetBlueprintLibrary")
    local uw_cls = Compat.static_find("/Script/UMG.UserWidget")
    local canvas_cls = Compat.static_find("/Script/UMG.CanvasPanel")
    local border_cls = Compat.static_find("/Script/UMG.Border")
    local text_cls = Compat.static_find("/Script/UMG.TextBlock")
    if not (Compat.is_valid(widget_lib) and Compat.is_valid(uw_cls) and Compat.is_valid(canvas_cls) and Compat.is_valid(text_cls)) then
        return nil, "missing_generic_UMG_classes"
    end

    local ok_w, widget = Compat.call(widget_lib, "Create", pc, uw_cls, pc)
    if not ok_w or not Compat.is_valid(widget) then
        return nil, "generic_Create_failed:" .. tostring(widget)
    end

    local tree = Compat.get_prop(widget, "WidgetTree")
    if not Compat.is_valid(tree) then
        return nil, "generic_no_WidgetTree"
    end

    local ok_c, root = pcall(StaticConstructObject, canvas_cls, tree)
    local ok_t, label = pcall(StaticConstructObject, text_cls, tree)
    if not (ok_c and Compat.is_valid(root) and ok_t and Compat.is_valid(label)) then
        return nil, "generic_construct_failed"
    end
    Compat.set_prop(tree, "RootWidget", root)

    local bg, bg_slot = nil, nil
    if Compat.is_valid(border_cls) then
        local ok_b, border = pcall(StaticConstructObject, border_cls, tree)
        if ok_b and Compat.is_valid(border) then
            Compat.call(border, "SetVisibility", VIS_HIT_TEST_INVISIBLE)
            local ok_s, slot = Compat.call(root, "AddChildToCanvas", border)
            if ok_s and Compat.is_valid(slot) then
                Compat.call(slot, "SetAutoSize", false)
                Compat.call(slot, "SetPosition", { X = 0, Y = 0 })
                Compat.call(slot, "SetSize", { X = 1, Y = 1 })
                Compat.call(slot, "SetZOrder", 0)
                bg, bg_slot = border, slot
            end
        end
    end

    copy_existing_game_font(label, font_size or 16)
    Compat.call(label, "SetVisibility", VIS_HIT_TEST_INVISIBLE)
    local ok_ts, tslot = Compat.call(root, "AddChildToCanvas", label)
    if ok_ts and Compat.is_valid(tslot) then
        Compat.call(tslot, "SetAutoSize", true)
        Compat.call(tslot, "SetPosition", { X = 12, Y = 8 })
        Compat.call(tslot, "SetZOrder", 1)
    end

    local ok_vp, vp_err = Compat.call(widget, "AddToViewport", z_order)
    if not ok_vp then
        return nil, "generic_AddToViewport_failed:" .. tostring(vp_err)
    end
    Compat.call(widget, "SetVisibility", VIS_HIT_TEST_INVISIBLE)
    return {
        kind = "viewport_widget",
        strategy = "generic_userwidget",
        widget = widget,
        label = label,
        bg = bg,
        bg_slot = bg_slot,
        last_text = nil,
        visible = true,
    }, nil
end

function UmgOverlay:_is_box_alive(item)
    if not item or not Compat.is_valid(item.widget) or not Compat.is_valid(item.label) then
        return false
    end
    if item.kind == "canvas_child" then
        if not Compat.is_valid(item.host) then return false end
        local ok_vp, in_vp = Compat.call(item.host, "IsInViewport")
        return ok_vp and in_vp == true
    end
    local ok_vp, in_vp = Compat.call(item.widget, "IsInViewport")
    return ok_vp and in_vp == true
end

function UmgOverlay:_ensure_box(name, pc, z_order, font_size)
    local item = self.boxes[name]
    if self:_is_box_alive(item) then
        return item
    end
    if item and item.kind == "viewport_widget" and Compat.is_valid(item.widget) and Compat.is_valid(item.label) then
        Compat.call(item.widget, "AddToViewport", z_order)
        if self:_is_box_alive(item) then
            item.last_text = nil
            return item
        end
    end

    local box, err_a = self:_create_chat_message_box(pc, z_order)
    local err_b, err_c = nil, nil
    if not box then
        box, err_b = self:_create_host_canvas_box(z_order, font_size)
    end
    if not box then
        box, err_c = self:_create_generic_text_box(pc, z_order, font_size)
    end

    if box then
        self.boxes[name] = box
        if not self.logged_ready then
            self.logged_ready = true
            Compat.info("UMG viewport overlay initialized (%s via %s)", name, tostring(box.strategy))
        end
        return box, nil
    end

    return nil, string.format("A=%s | B=%s | C=%s", tostring(err_a), tostring(err_b), tostring(err_c))
end

function UmgOverlay:_hide_box(name)
    local item = self.boxes[name]
    if not item or item.visible == false then return end
    if Compat.is_valid(item.widget) then
        Compat.call(item.widget, "SetVisibility", VIS_COLLAPSED)
    end
    if item.kind == "canvas_child" and Compat.is_valid(item.label) then
        Compat.call(item.label, "SetVisibility", VIS_COLLAPSED)
    end
    item.visible = false
end

function UmgOverlay:_place_box(item, text_str, x, y, w, h, bg_col, text_col)
    if not item or not Compat.is_valid(item.widget) or not Compat.is_valid(item.label) then
        return
    end
    local color = bg_col or { R = 0.04, G = 0.06, B = 0.10, A = 0.90 }
    item.visible = true

    if item.kind == "canvas_child" then
        Compat.call(item.bg, "SetVisibility", VIS_HIT_TEST_INVISIBLE)
        Compat.call(item.bg, "SetBrushColor", color)
        if item.bg_slot and Compat.is_valid(item.bg_slot) then
            Compat.call(item.bg_slot, "SetPosition", { X = x, Y = y })
            Compat.call(item.bg_slot, "SetSize", { X = w, Y = h })
        end
        Compat.call(item.label, "SetVisibility", VIS_HIT_TEST_INVISIBLE)
        if item.text_slot and Compat.is_valid(item.text_slot) then
            Compat.call(item.text_slot, "SetPosition", { X = x + 14, Y = y + 10 })
        end
        if text_col then
            Compat.call(item.label, "SetColorAndOpacity", {
                SpecifiedColor = text_col,
                ColorUseRule = 0,
            })
        end
        if item.last_text ~= text_str then
            Compat.call(item.label, "SetText", Compat.make_ftext(text_str))
            item.last_text = text_str
        end
        return
    end

    -- viewport_widget (UMG_ChatMessage_C or generic UserWidget)
    Compat.call(item.widget, "SetVisibility", VIS_HIT_TEST_INVISIBLE)
    Compat.call(item.widget, "SetPositionInViewport", { X = x, Y = y }, false)
    Compat.call(item.widget, "SetDesiredSizeInViewport", { X = w, Y = h })

    if item.bg and Compat.is_valid(item.bg) then
        if item.bg_slot and Compat.is_valid(item.bg_slot) then
            Compat.call(item.bg_slot, "SetSize", { X = w, Y = h })
        end
        Compat.call(item.bg, "SetBrushColor", color)
        Compat.call(item.bg, "SetVisibility", VIS_HIT_TEST_INVISIBLE)
    end

    if text_col then
        Compat.call(item.label, "SetColorAndOpacity", {
            SpecifiedColor = text_col,
            ColorUseRule = 0,
        })
    end

    if item.last_text ~= text_str then
        Compat.call(item.label, "SetText", Compat.make_ftext(text_str))
        item.last_text = text_str
    end

    Compat.call(item.widget, "ForceLayoutPrepass")
    local ok_d, desired = Compat.call(item.widget, "GetDesiredSize")
    if ok_d and desired and type(desired.X) == "number" and type(desired.Y) == "number" and desired.X > 1 and desired.Y > 1 then
        local fit = math.min(1.0, (w - 12) / desired.X, (h - 8) / desired.Y)
        if fit < 0.35 then fit = 0.35 end
        Compat.call(item.widget, "SetRenderScale", { X = fit, Y = fit })
    end
end

local function build_ascii_minimap(game)
    local rows = { "14x14 MAP (W/B/R/K, *=King)" }
    for y = Constants.BOARD_SIZE - 1, 0, -1 do
        local line = {}
        for x = 0, Constants.BOARD_SIZE - 1 do
            if not Geometry.is_valid_square(x, y) then
                line[#line + 1] = "  "
            else
                local p = game.grid[Geometry.square_key(x, y)]
                if p then
                    if p.dead then
                        line[#line + 1] = "xx"
                    elseif p.type == "king" then
                        line[#line + 1] = SEAT_TAG[p.seat] .. "*"
                    else
                        line[#line + 1] = SEAT_TAG[p.seat] .. (PIECE_CHAR[p.type] or "?")
                    end
                else
                    line[#line + 1] = ". "
                end
            end
        end
        rows[#rows + 1] = table.concat(line)
    end
    return table.concat(rows, "\n")
end

--- Hide all viewport boxes safely without calling RemoveFromParent during level transitions.
function UmgOverlay:hide_all()
    for name in pairs(self.boxes) do
        self:_hide_box(name)
    end
    self.last_sig = nil
end

--- Synchronize UMG viewport panels with the current HudOverlay & Controller state.
function UmgOverlay:sync(hud_overlay, state, force)
    if not (self.cfg.hud and self.cfg.hud.enabled) then
        self:hide_all()
        return false
    end
    if StaticConstructObject == nil or StaticFindObject == nil then
        self.available = false
        return false
    end

    local pc = find_local_pc()
    if not Compat.is_valid(pc) then
        return false
    end

    local lang_req = (self.cfg.hud and self.cfg.hud.language) or "en"
    local S, lang = hud_overlay:get_umg_strings(lang_req)
    local game = state.game
    local session_mgr = state.session_mgr
    local combat = state.combat_bridge
    local sc = (self.cfg.hud and self.cfg.hud.scale) or 1.0

    -- Build top badge / status bar text
    local badge_text
    local badge_w, badge_h
    if game and self.cfg.enabled_by_default then
        local active_n = game.get_active_seat_count and game:get_active_seat_count() or Constants.active_seat_count(game.opts.game_mode)
        local mode_badge = (game.opts.game_mode == "teams_2v2") and S.mode_2v2
            or (game.opts.game_mode == "ffa_3p") and S.mode_3p
            or S.mode_ffa
        local parts = {}
        for s = 1, active_n do
            local st = game.seats[s]
            local sinfo = Constants.SEATS[s]
            local sname = (lang == "ru") and sinfo.name_ru or sinfo.name_en
            local mark = ((not game.game_over) and game.turn == s) and ">>" or "  "
            local val = st.alive and (tostring(st.score) .. " " .. S.pts) or S.out
            parts[#parts + 1] = string.format("%s%s:%s", mark, sname, val)
        end
        local lines = {
            string.format("FPSChess4P %s | %s | Ply %d   %s", mode_badge, self.cfg.combat_mode, game.ply, S.menu_hint),
            table.concat(parts, "   |   "),
        }
        if game.opts.game_mode == "teams_2v2" then
            local t1, t2 = game:get_team_score(1), game:get_team_score(2)
            lines[#lines + 1] = string.format("%s: %d   vs   %s: %d",
                (lang == "ru") and Constants.TEAMS[1].short_ru or Constants.TEAMS[1].short_en, t1,
                (lang == "ru") and Constants.TEAMS[2].short_ru or Constants.TEAMS[2].short_en, t2)
        end
        if combat and combat:is_in_combat() then
            local enc = combat.active_encounter
            local rumble_lbl = (#enc.combatants == 3 or game.opts.game_mode == "ffa_3p") and S.combat_rumble_3p or S.combat_rumble
            local clabel = (enc.kind == "team_2v2") and S.combat_2v2
                or (enc.kind == "royal_rumble") and rumble_lbl
                or S.combat_duel
            lines[#lines + 1] = string.format("[!] %s  |  [TAB] Cam: %s  |  %s",
                clabel, tostring(hud_overlay.spectator_label), S.f7_hint)
        elseif game.game_over then
            local CombatBridge = require("ue.combat_bridge")
            lines[#lines + 1] = "WIN: " .. CombatBridge.format_winner_banner(game, lang) .. "  |  [F9] New Match"
        elseif session_mgr and session_mgr:is_hotseat_mode() then
            local sinfo = Constants.SEATS[game.turn]
            lines[#lines + 1] = S.hotseat_hint .. ((lang == "ru") and sinfo.name_ru or sinfo.name_en)
        end
        badge_text = table.concat(lines, "\n")
        badge_w = 880 * sc
        badge_h = (28 + #lines * 24) * sc
    else
        badge_text = string.format("FPSChess4P v%s [%s]  |  %s",
            Constants.MOD_VERSION,
            self.cfg.enabled_by_default and S.on or S.off,
            S.menu_hint)
        badge_w = 590 * sc
        badge_h = 44 * sc
    end

    -- Build toast text
    local toast_text = ""
    if hud_overlay.toast_text and os.clock() < hud_overlay.toast_until then
        toast_text = ">> " .. tostring(hud_overlay.toast_text)
    end

    -- Build interactive menu text when open
    local menu_text = ""
    if hud_overlay.menu_open then
        local mlines = {
            "=== " .. S.title .. " ===",
            "",
        }
        for i, key in ipairs(hud_overlay.menu_keys) do
            local selected = (i == hud_overlay.cursor)
            local prefix = selected and ">>> " or "    "
            local label = S.items[key] or key
            local val = hud_overlay:_format_item_value(key, S, session_mgr)
            if val ~= "" then
                mlines[#mlines + 1] = string.format("%s%-30s  < %s >", prefix, label, val)
            else
                mlines[#mlines + 1] = prefix .. label
            end
        end
        mlines[#mlines + 1] = ""
        mlines[#mlines + 1] = S.nav_hint
        menu_text = table.concat(mlines, "\n")
    end

    -- Build optional compact minimap text
    local map_text = ""
    if game and self.cfg.enabled_by_default and self.cfg.hud.show_minimap and not (combat and combat:is_in_combat()) then
        map_text = build_ascii_minimap(game)
    end

    local sig = table.concat({ badge_text, toast_text, menu_text, map_text }, "\0")
    if not force and sig == self.last_sig and self:_is_box_alive(self.boxes.badge) then
        return true
    end

    -- Throttle creation retries while splash screen / map is still loading
    local now = os.clock()
    if not self:_is_box_alive(self.boxes.badge) and not force and (now - self.last_retry_clock) < 0.8 then
        return false
    end
    self.last_retry_clock = now

    local W, H = get_viewport_logical_size(pc)

    local badge_box, badge_err = self:_ensure_box("badge", pc, 11900, 15)
    if not badge_box then
        if not self.logged_fail then
            self.logged_fail = true
            Compat.warn("UMG overlay waiting for viewport UI (%s)", tostring(badge_err))
        end
        return false
    end

    self.available = true
    local bx = (game and self.cfg.enabled_by_default) and math.max(16, (W - badge_w) * 0.5) or (16 * sc)
    self:_place_box(badge_box, badge_text, bx, 14 * sc, badge_w, badge_h,
        { R = 0.04, G = 0.06, B = 0.11, A = 0.90 },
        { R = 0.96, G = 0.88, B = 0.48, A = 1.0 })

    if toast_text ~= "" then
        local tbox = self:_ensure_box("toast", pc, 11950, 15)
        if tbox then
            local tw = 660 * sc
            self:_place_box(tbox, toast_text, math.max(16, (W - tw) * 0.5), (14 + badge_h + 10), tw, 44 * sc,
                { R = 0.05, G = 0.14, B = 0.24, A = 0.94 },
                { R = 0.95, G = 0.98, B = 1.0, A = 1.0 })
        end
    else
        self:_hide_box("toast")
    end

    if menu_text ~= "" then
        local mbox = self:_ensure_box("menu", pc, 12100, 14)
        if mbox then
            local mw = math.min(W - 40, 740 * sc)
            local mh = math.min(H - 96, 620 * sc)
            self:_place_box(mbox, menu_text, 24 * sc, 68 * sc, mw, mh,
                { R = 0.03, G = 0.05, B = 0.09, A = 0.95 },
                { R = 0.94, G = 0.96, B = 0.99, A = 1.0 })
        end
    else
        self:_hide_box("menu")
    end

    if map_text ~= "" then
        local map_box = self:_ensure_box("minimap", pc, 11850, 11)
        if map_box then
            local mw, mh = 320 * sc, 290 * sc
            self:_place_box(map_box, map_text, math.max(16, W - mw - 18 * sc), math.max(80, H - mh - 18 * sc), mw, mh,
                { R = 0.03, G = 0.04, B = 0.07, A = 0.82 },
                { R = 0.88, G = 0.92, B = 0.96, A = 1.0 })
        end
    else
        self:_hide_box("minimap")
    end

    self.last_sig = sig
    return true
end

return UmgOverlay
