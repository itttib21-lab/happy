-- Central orchestrator connecting pure 4-player chess/combat rules with UE4SS bridges.
-- Instantiable (`Controller.new(cfg)`) for clean mod reloads and automated integration testing.

local Constants = require("core.constants")
local Geometry = require("core.board_geometry")
local ChessRules = require("core.chess_rules")
local CombatRules = require("core.combat_rules")
local BotAI = require("core.bot_ai")
local NetProtocol = require("core.net_protocol")

local Compat = require("ue.compat")
local Reflection = require("ue.reflection")
local SessionManager = require("ue.session_manager")
local NetTransport = require("ue.net_transport")
local BoardBridge = require("ue.board_bridge")
local CombatBridge = require("ue.combat_bridge")
local HudOverlay = require("ue.hud_overlay")
local Diagnostics = require("ue.diagnostics")

local Controller = {}
Controller.__index = Controller

function Controller.new(cfg)
    local self = setmetatable({}, Controller)
    self.cfg = cfg
    self.game = nil
    self.board = nil
    self.active = false
    self._bot_scheduled = false
    self._internal_move_guard = false
    self._stop_loops = {}
    self._last_board_key = nil
    self._last_rebuild_clock = -10.0

    Compat.set_debug(cfg.debug_log == true)

    self.board_bridge = BoardBridge.new(cfg)

    self.session_mgr = SessionManager.new(cfg, {
        is_4p_enabled = function()
            return self.cfg.enabled_by_default == true
        end,
        on_seats_changed = function(summary)
            if self.session_mgr.is_host and self.session_mgr.is_online then
                self.net:send("SEATS", NetProtocol.pack_seats(summary), true, self.session_mgr, self.board)
            end
            if self.active and self.game then
                self.board_bridge:update_cameras(self.session_mgr, self.game.turn)
                self:maybe_schedule_bot_turn()
            end
        end,
        on_client_joined = function(_pc, seat_id)
            self.hud:show_toast(string.format("Player joined Seat %d (%s)", seat_id, Constants.SEATS[seat_id].name_en))
            if self.active and self.game and self.session_mgr.is_host then
                Compat.delay_ms(400, function()
                    self:broadcast_full_state()
                end)
            end
        end,
    })

    self.net = NetTransport.new(cfg, function(pkt, sender)
        self:on_network_packet(pkt, sender)
    end)

    self.combat_bridge = CombatBridge.new(cfg, {
        on_combat_finished = function(enc, res)
            self:on_combat_finished(enc, res)
        end,
        on_toast = function(msg)
            self.hud:show_toast(msg)
        end,
    })

    self.hud = HudOverlay.new(cfg, {
        on_config_changed = function(field)
            local prev_active_n = self.game and self.game:get_active_seat_count() or nil
            if self.game then
                self.game.opts.game_mode = self.cfg.game_mode
                self.game.opts.elimination_policy = self.cfg.rules.elimination_policy
                self.game.opts.strict_check_rules = self.cfg.rules.strict_check_rules
                self.game.opts.promotion_mode = self.cfg.rules.promotion_mode
                self.game.opts.use_bside_pieces = self.cfg.use_bside_pieces
            end
            if field == "enabled" then
                if not self.cfg.enabled_by_default and self.active then
                    self:teardown_match()
                    self.hud:show_toast("4P/3P Mode OFF (next/current match returns to vanilla)")
                elseif self.cfg.enabled_by_default and Compat.is_valid(self.board) then
                    self:start_or_rebuild_match(self.board)
                end
            elseif field == "game_mode" and self.active and Compat.is_valid(self.board) then
                local new_active_n = Constants.active_seat_count(self.cfg.game_mode)
                if prev_active_n ~= new_active_n then
                    -- Switching between 3P (48 pieces) and 4P (64 pieces) rebuilds the board cleanly
                    self:start_or_rebuild_match(self.board)
                    return
                end
            elseif field == "board_layout" and self.active and self.game and Compat.is_valid(self.board) then
                self.board_bridge:build_from_game(self.board, self.game)
                self.board_bridge:update_cameras(self.session_mgr, self.game.turn)
            end
            if self.session_mgr.is_host and self.session_mgr.is_online then
                self.net:send("CFG", NetProtocol.pack_config(self.cfg), true, self.session_mgr, self.board)
            end
        end,
        on_toggle_seat = function(seat_id)
            self.session_mgr:toggle_seat_control(seat_id)
        end,
        on_rebuild = function()
            if Compat.is_valid(self.board) then
                self:start_or_rebuild_match(self.board)
            else
                local b = Compat.find_first((self.cfg.overrides and self.cfg.overrides.board_class_short) or "BP_ChessBoard_C")
                if Compat.is_valid(b) then
                    self:attach_to_board(b)
                    self:start_or_rebuild_match(b)
                else
                    self.hud:show_toast("No active chessboard found — start a Local or Online match first!")
                end
            end
        end,
        on_resign = function()
            self:request_resign()
        end,
        on_diagnostics = function()
            local path = Diagnostics.dump_to_file(self)
            self.hud:show_toast(path and ("Diagnostics saved: " .. path) or "Diagnostics printed to UE4SS.log")
        end,
    })

    return self
end

--- Build fresh ChessRules options table from current `self.cfg`.
function Controller:_build_rules_opts()
    local r = self.cfg.rules or {}
    return {
        game_mode = self.cfg.game_mode,
        strict_check_rules = r.strict_check_rules,
        promotion_mode = r.promotion_mode,
        auto_promote_to = r.auto_promote_to,
        allow_castling = r.allow_castling,
        allow_en_passant = r.allow_en_passant,
        elimination_policy = r.elimination_policy,
        ffa_win_condition = r.ffa_win_condition,
        max_plies = r.max_plies,
        use_bside_pieces = self.cfg.use_bside_pieces,
    }
end

--- Initialize native UE4 hooks, keybinds, console commands, and periodic watcher.
function Controller:boot()
    Compat.info("Booting %s v%s (mode=%s, combat=%s, layout=%s)",
        Constants.MOD_NAME, Constants.MOD_VERSION,
        self.cfg.game_mode, self.cfg.combat_mode, self.cfg.board_layout)

    self.session_mgr:install_native_hooks()
    self.session_mgr:install_game_instance_hooks()

    -- Draw overlay inside AHUD:ReceiveDrawHUD
    Compat.register_hook_once("/Script/Engine.HUD:ReceiveDrawHUD", function(ctx, sx_p, sy_p)
        local hud = Compat.unwrap(ctx)
        local sx = Compat.unwrap(sx_p)
        local sy = Compat.unwrap(sy_p)
        self.hud:draw(hud, sx, sy, self)
    end)

    -- Watch for new map / player restarts to discover BP_ChessBoard_C & Blueprint hooks
    Compat.register_hook_once("/Script/Engine.PlayerController:ClientRestart", function()
        Compat.delay_ms(500, function()
            self:scan_world_objects()
            self.hud:sync_umg(self, true)
        end)
    end)

    self:register_keybinds()
    self:register_console_commands()

    -- Show startup toast and initial scan once the viewport is ready
    self.hud:show_toast(string.format("FPSChess4P v%s loaded! Press [INS] or [F8] for menu.", Constants.MOD_VERSION), 6.0)
    Compat.delay_ms(500, function()
        self:scan_world_objects()
        self.hud:sync_umg(self, true)
    end)

    -- Native UMG overlay refresh loop (FPS Chess has no Blueprint AHUD ReceiveDrawHUD)
    local stop_umg = Compat.loop_ms(200, function()
        self.hud:sync_umg(self, false)
        return false
    end)
    self._stop_loops[#self._stop_loops + 1] = stop_umg

    -- Periodic lightweight watcher: detects new boards, late-populated squares, chat widgets, and host resync
    local resync_accum = 0
    local stop_watch = Compat.loop_ms(800, function()
        self:scan_world_objects()
        local resync_ms = (self.cfg.network and self.cfg.network.resync_interval_ms) or 0
        if resync_ms > 0 and self.active and self.game and self.session_mgr.is_host and self.session_mgr.is_online then
            resync_accum = resync_accum + 800
            if resync_accum >= resync_ms and not self.combat_bridge:is_in_combat() then
                resync_accum = 0
                self.net:send("SYNC", self.game:serialize(), true, self.session_mgr, self.board)
            end
        end
        return false
    end)
    self._stop_loops[#self._stop_loops + 1] = stop_watch
end

--- Clean shutdown (unregisters hooks & cancels timers).
function Controller:shutdown()
    for _, stop in ipairs(self._stop_loops) do
        pcall(stop)
    end
    self._stop_loops = {}
    self.hud:hide_umg()
    self:teardown_match()
    Compat.unregister_all_hooks()
end

function Controller:teardown_match()
    self.combat_bridge:cleanup_reinforcements(self.board, self.session_mgr)
    self.board_bridge:cleanup_spawned()
    self.net:reset()
    self.game = nil
    self.active = false
    self._bot_scheduled = false
end

--- Scan currently loaded objects and install any missing Blueprint hooks.
function Controller:scan_world_objects()
    local ov = self.cfg.overrides or {}
    self.session_mgr:install_game_instance_hooks()

    local board = Compat.find_first(ov.board_class_short or "BP_ChessBoard_C")
    if Compat.is_valid(board) then
        local bkey = Compat.obj_key(board)
        if bkey ~= self._last_board_key then
            self._last_board_key = bkey
            self._last_retry_build_clock = os.clock()
            self:attach_to_board(board)
        elseif self.cfg.enabled_by_default and not self.active and not self.board_bridge.rebuilding then
            -- Retry auto-build if BP_ChessBoard_C spawned before vanilla Populate() created BP_Square_C actors
            local now = os.clock()
            if (now - (self._last_retry_build_clock or -99)) >= 2.0 then
                self._last_retry_build_clock = now
                local is_host = self.session_mgr:detect_authority(board)
                if is_host then
                    self:start_or_rebuild_match(board)
                else
                    self.game = ChessRules.new(self:_build_rules_opts())
                    if self.board_bridge:build_from_game(board, self.game) then
                        self.active = true
                        self.net:send("HELLO", Constants.MOD_VERSION, false, self.session_mgr, board)
                        self.hud:show_toast("4P Client synced — requesting host board state...")
                    else
                        self.game = nil
                    end
                end
            end
        end
    else
        if self.active then
            Compat.log("ChessBoard unloaded (returned to menu); resetting 4P state")
            self.game = nil
            self.active = false
            self.board = nil
            self._last_board_key = nil
            self.board_bridge.is_built = false
            self.board_bridge.frame = nil
            Reflection.clear_cache()
        end
    end

    local players = Compat.find_all(ov.player_class_short or "BP_Player_C")
    for _, p in ipairs(players) do
        self:hook_player_pawn(p)
    end

    local chat_log = Compat.find_first(ov.chat_log_short or "UMG_ChatLog_C")
    if Compat.is_valid(chat_log) then
        self.net:install_hooks(nil, nil, chat_log, nil)
    end
end

--- Attach hooks to a newly spawned BP_ChessBoard_C and auto-initialize 4P if enabled.
function Controller:attach_to_board(board)
    if not Compat.is_valid(board) then return end
    self.board = board
    local is_host, is_online = self.session_mgr:detect_authority(board)
    Compat.info("Attached to BP_ChessBoard_C (is_host=%s, is_online=%s)", tostring(is_host), tostring(is_online))

    self.net:install_hooks(board, nil, nil, nil)

    Reflection.hook_bp_func(board, "Populate", function(ctx)
        if not self.cfg.enabled_by_default then return end
        local b = Compat.unwrap(ctx)
        Compat.delay_ms(300, function()
            if Compat.is_valid(b) and not self.board_bridge.rebuilding and (os.clock() - self._last_rebuild_clock) > 0.6 then
                self:start_or_rebuild_match(b)
            end
        end)
    end)

    Reflection.hook_bp_func(board, "ResetBoard", function(ctx)
        if not self.cfg.enabled_by_default then return end
        local b = Compat.unwrap(ctx)
        Compat.delay_ms(350, function()
            if Compat.is_valid(b) and not self.board_bridge.rebuilding and (os.clock() - self._last_rebuild_clock) > 0.6 then
                self:start_or_rebuild_match(b)
            end
        end)
    end)

    Reflection.hook_bp_func(board, "JudgePiece", function(ctx, pc_param)
        if not self.active then return end
        local b = Compat.unwrap(ctx)
        local piece_char = Compat.unwrap(pc_param)
        if Compat.is_valid(piece_char) then
            self.combat_bridge:handle_piece_char_death(piece_char, b, self.session_mgr, self.board_bridge)
        end
    end)

    Reflection.hook_bp_func(board, "EndCombat", function(ctx)
        if not self.active then return end
        self.combat_bridge:handle_native_end_combat(Compat.unwrap(ctx), self.session_mgr)
    end)

    -- Guard against vanilla 2-player premature king-count game over
    local function guard_end(ctx)
        if not self.active or not self.game then return end
        if not self.game.game_over then
            Compat.set_prop(Compat.unwrap(ctx), "GameOverFlag", false)
        else
            Compat.delay_ms(120, function()
                CombatBridge.patch_end_screen(self.game, self.cfg)
            end)
        end
    end
    Reflection.hook_bp_func(board, "EndGameIfOver", guard_end)
    Reflection.hook_bp_func(board, "EndGameIfNoKings", guard_end)
    Reflection.hook_bp_func(board, "EndGame", guard_end)

    -- Keep vanilla MovePieceToSquare from silently desyncing our 14x14 state
    Reflection.hook_bp_func(board, "MovePieceToSquare", function()
        if not self.active or not self.game or self._internal_move_guard then return end
        if not self.combat_bridge:is_in_combat() then
            Compat.delay_ms(50, function()
                if self.active and self.game and not self.combat_bridge:is_in_combat() then
                    self.board_bridge:full_resync(self.game)
                end
            end)
        end
    end)

    if self.cfg.enabled_by_default then
        if is_host then
            self:start_or_rebuild_match(board)
        else
            -- Online client: build local 14x14 visual shell and request authoritative snapshot from Host
            self.game = ChessRules.new(self:_build_rules_opts())
            if self.board_bridge:build_from_game(board, self.game) then
                self.active = true
                self.net:send("HELLO", Constants.MOD_VERSION, false, self.session_mgr, board)
                self.hud:show_toast("4P Client synced — requesting host board state...")
            end
        end
    end
end

--- Hook BP_Player_C input selection so clicks drive the 14x14 cross engine.
function Controller:hook_player_pawn(player_pawn)
    if not Compat.is_valid(player_pawn) then return end
    self.net:install_hooks(nil, player_pawn, nil, nil)

    Reflection.hook_bp_func(player_pawn, "Select Piece", function(ctx)
        if not self.active or not self.game then return end
        if self.combat_bridge:is_in_combat() then return end
        local pawn = Compat.unwrap(ctx)
        if not Compat.is_valid(pawn) then return end

        local hovered = Compat.get_prop(pawn, "MousedOverSquare")
        -- Clear vanilla selection state so vanilla 8x8 highlights don't fight our 14x14 highlights
        Compat.set_prop(pawn, "SelectedPiece", nil)

        local seat_id = self.session_mgr:seat_for_pawn(pawn, self.game.turn)
        if not seat_id then return end
        self:on_player_click_square(seat_id, hovered)
    end)
end

--- Start or restart a full 4-player match on `board`.
function Controller:start_or_rebuild_match(board)
    if not Compat.is_valid(board) then return false end
    self.board = board
    self.session_mgr:detect_authority(board)
    if self.session_mgr.is_host then
        self.session_mgr:refresh_players_on_host(nil, board)
    end

    self.game = ChessRules.new(self:_build_rules_opts())
    local ok = self.board_bridge:build_from_game(board, self.game)
    if not ok then
        self.hud:show_toast("Failed to build 14x14 board (press F10 for diagnostics)")
        return false
    end

    self.active = true
    self._bot_scheduled = false
    self._last_rebuild_clock = os.clock()
    self.board_bridge:sync_board_turn_flags(self.game)
    self.board_bridge:update_cameras(self.session_mgr, self.game.turn)

    local active_n = self.game:get_active_seat_count()
    local piece_count = active_n * 16
    local mode_lbl = (self.cfg.game_mode == "teams_2v2") and "4P 2v2 Teams"
        or (self.cfg.game_mode == "ffa_3p") and "3P FFA"
        or "4P FFA"
    self.hud:show_toast(string.format("%s ready! 160 squares, %d pieces. %s's turn.",
        mode_lbl, piece_count, Constants.SEATS[self.game.turn].name_en))

    if self.session_mgr.is_host and self.session_mgr.is_online then
        self.net:send("RESET", "1", true, self.session_mgr, self.board)
        self:broadcast_full_state()
    end

    self:maybe_schedule_bot_turn()
    return true
end

function Controller:broadcast_full_state()
    if not self.game or not self.session_mgr.is_host then return end
    self.net:send("CFG", NetProtocol.pack_config(self.cfg), true, self.session_mgr, self.board)
    self.net:send("SEATS", NetProtocol.pack_seats(self.session_mgr:export_seat_summary()), true, self.session_mgr, self.board)
    self.net:send("SYNC", self.game:serialize(), true, self.session_mgr, self.board)
end

--- Process a click on a BP_Square_C by `seat_id`.
function Controller:on_player_click_square(seat_id, square_actor)
    if not self.active or not self.game or self.game.game_over then return end
    if self.combat_bridge:is_in_combat() then return end

    local action, payload = self.board_bridge:handle_square_click(self.game, seat_id, square_actor)
    if action == "move" and payload then
        self:submit_move(seat_id, payload.from_x, payload.from_y, payload.to_x, payload.to_y, nil)
    end
end

--- Submit a move either locally (host/hot-seat) or over the network (online client).
function Controller:submit_move(seat_id, fx, fy, tx, ty, promo)
    if not self.active or not self.game or self.game.game_over then
        return false, "inactive"
    end
    if self.combat_bridge:is_in_combat() then
        return false, "in_combat"
    end

    local move, err = self.game:find_legal_move(seat_id, fx, fy, tx, ty)
    if not move then
        return false, err
    end

    if not self.session_mgr.is_host and self.session_mgr.is_online then
        self.net:send("MOV", NetProtocol.pack_move(seat_id, fx, fy, tx, ty, promo), false, self.session_mgr, self.board)
        return true, "sent_to_host"
    end

    -- Authoritative host execution
    if move.is_capture then
        -- Live enemy piece -> launch FPS combat! (1v1 / 2v2 / Royal Rumble)
        local defender = self.game:get_piece_by_id(move.target_id)
        local kind = CombatRules.resolve_encounter_kind(self.game, move, self.cfg.combat_mode)
        self.hud:show_toast(string.format("%s attacks %s's %s -> %s!",
            Constants.SEATS[seat_id].name_en,
            Constants.SEATS[defender.seat].name_en,
            defender.type,
            kind:upper()))

        if self.session_mgr.is_online then
            self.net:send("CMB", string.format("%s,%d,%d,%d,%d,%d",
                kind, seat_id, fx, fy, tx, ty), true, self.session_mgr, self.board)
        end
        self._internal_move_guard = true
        self.combat_bridge:start_encounter(self.board, self.game, move, self.session_mgr, self.board_bridge)
        self._internal_move_guard = false
        return true, "combat_started"
    else
        -- Quiet move or dead-blocker capture (0 points, no FPS duel)
        local res = self.game:apply_move(move, "attacker_win", nil, promo)
        self:_after_move_applied(res, promo)
        return true, "applied"
    end
end

function Controller:on_combat_finished(enc, resolution)
    if not self.game then return end
    local res = enc:commit_to_game(self.game, self.cfg.rules.auto_promote_to)

    local msg
    if resolution.outcome == "attacker_win" then
        msg = string.format("%s won %s and captured the square!",
            Constants.SEATS[enc.attacker_seat].name_en, enc.kind)
    elseif resolution.outcome == "defender_win" then
        if resolution.bounty_seat then
            msg = string.format("%s swept the Royal Rumble (+%d pts)! Defender holds!",
                Constants.SEATS[resolution.bounty_seat].name_en, resolution.bounty_points)
        else
            msg = string.format("%s defended successfully!", Constants.SEATS[enc.defender_seat].name_en)
        end
    elseif resolution.outcome == "tie_both_die" then
        msg = "Double KO! Both pieces destroyed!"
    else
        msg = "Draw! Both pieces return to their squares."
    end
    self.hud:show_toast(msg)
    self:_after_move_applied(res, res.promoted and res.promoted.new_type or nil)
end

function Controller:_after_move_applied(res, promo)
    self._internal_move_guard = true
    self.board_bridge:sync_move_result(self.game, res)
    self.board_bridge:update_cameras(self.session_mgr, self.game.turn)
    self._internal_move_guard = false

    for _, elim in ipairs(res.eliminations or {}) do
        self.hud:show_toast(string.format("%s eliminated (%s)!",
            Constants.SEATS[elim.seat].name_en, elim.reason))
    end

    if self.session_mgr.is_host and self.session_mgr.is_online then
        local m = res.move
        self.net:send("APPLY", NetProtocol.pack_apply(
            m.seat, m.from_x, m.from_y, m.to_x, m.to_y,
            res.outcome, promo, res.bounty_seat, res.bounty_points
        ), true, self.session_mgr, self.board)
        -- If extra casualties or eliminations occurred, push authoritative snapshot for zero drift
        if #(res.eliminations or {}) > 0 or (res.combat_resolution and #(res.combat_resolution.extra_casualties or {}) > 0) then
            self.net:send("SYNC", self.game:serialize(), true, self.session_mgr, self.board)
        end
    end

    if self.game.game_over then
        local banner = CombatBridge.format_winner_banner(self.game, self.cfg.hud.language)
        self.hud:show_toast(banner, 10.0)
        CombatBridge.patch_end_screen(self.game, self.cfg)
        return
    end

    self:maybe_schedule_bot_turn()
end

function Controller:request_resign(seat_override)
    if not self.active or not self.game or self.game.game_over then return end
    local seat_id = seat_override or (self.session_mgr.is_online and self.session_mgr.local_seat or self.game.turn)
    if not self.session_mgr.is_host and self.session_mgr.is_online then
        self.net:send("RESIGN", tostring(seat_id), false, self.session_mgr, self.board)
        return
    end
    local delta, lazy = self.game:resign(seat_id)
    if delta then
        self.board_bridge:sync_elimination(self.game, delta)
        for _, ld in ipairs(lazy) do
            self.board_bridge:sync_elimination(self.game, ld)
        end
        self.board_bridge:sync_board_turn_flags(self.game)
        self.board_bridge:update_cameras(self.session_mgr, self.game.turn)
        self.hud:show_toast(string.format("%s resigned!", Constants.SEATS[seat_id].name_en))
        if self.session_mgr.is_online then
            self.net:send("SYNC", self.game:serialize(), true, self.session_mgr, self.board)
        end
        if self.game.game_over then
            CombatBridge.patch_end_screen(self.game, self.cfg)
        else
            self:maybe_schedule_bot_turn()
        end
    end
end

--- If current turn belongs to a bot on the host, schedule its move.
function Controller:maybe_schedule_bot_turn()
    if not self.active or not self.game or self.game.game_over then return end
    if not self.session_mgr.is_host then return end
    if self.combat_bridge:is_in_combat() then return end
    if self._bot_scheduled then return end

    local seat_id = self.game.turn
    if not self.session_mgr:is_seat_bot(seat_id) then return end

    self._bot_scheduled = true
    local delay = self.cfg.bot_move_delay_ms or 900
    Compat.delay_ms(delay, function()
        self._bot_scheduled = false
        if not self.active or not self.game or self.game.game_over then return end
        if self.combat_bridge:is_in_combat() then return end
        if self.game.turn ~= seat_id or not self.session_mgr:is_seat_bot(seat_id) then return end

        local move = BotAI.choose_move(self.game, seat_id, self.cfg.bot_difficulty)
        if move then
            self:submit_move(seat_id, move.from_x, move.from_y, move.to_x, move.to_y, self.cfg.rules.auto_promote_to)
        else
            local lazy = self.game:advance_turn()
            for _, ld in ipairs(lazy) do
                self.board_bridge:sync_elimination(self.game, ld)
            end
            self.board_bridge:sync_board_turn_flags(self.game)
            self:maybe_schedule_bot_turn()
        end
    end)
end

--- Handle decoded `[4P:...]` network packet.
function Controller:on_network_packet(pkt, _sender)
    local cmd = pkt.cmd
    local payload = pkt.payload

    if cmd == "HELLO" and self.session_mgr.is_host then
        self.session_mgr:refresh_players_on_host(nil, self.board)
        if self.active and self.game then
            self:broadcast_full_state()
        end
    elseif cmd == "CFG" and not self.session_mgr.is_host then
        local c = NetProtocol.unpack_config(payload)
        if c then
            local layout_changed = (c.board_layout ~= self.cfg.board_layout)
            self.cfg.game_mode = c.game_mode
            self.cfg.combat_mode = c.combat_mode
            self.cfg.board_layout = c.board_layout
            self.cfg.rules.elimination_policy = c.elimination_policy
            self.cfg.rules.strict_check_rules = c.strict_check_rules
            self.cfg.arena_casualties = c.arena_casualties
            self.cfg.use_bside_pieces = c.use_bside_pieces
            self.cfg.rules.promotion_mode = c.promotion_mode
            self.cfg.tie_rule = c.tie_rule
            self.cfg.friendly_fire_2v2 = c.friendly_fire_2v2
            if layout_changed and self.active and self.game and Compat.is_valid(self.board) then
                self.board_bridge:build_from_game(self.board, self.game)
            end
        end
    elseif cmd == "SEATS" and not self.session_mgr.is_host then
        local summary = NetProtocol.unpack_seats(payload)
        self.session_mgr:apply_remote_seat_summary(summary)
        if self.active and self.game then
            self.board_bridge:update_cameras(self.session_mgr, self.game.turn)
        end
    elseif cmd == "SYNC" and not self.session_mgr.is_host then
        local g, err = ChessRules.deserialize(payload, self:_build_rules_opts())
        if g then
            self.game = g
            if not self.board_bridge.is_built and Compat.is_valid(self.board) then
                self.board_bridge:build_from_game(self.board, self.game)
                self.active = true
            else
                self.board_bridge:full_resync(self.game)
            end
            self.board_bridge:update_cameras(self.session_mgr, self.game.turn)
            if self.game.game_over then
                CombatBridge.patch_end_screen(self.game, self.cfg)
            end
        else
            Compat.warn("Failed to deserialize SYNC snapshot: %s", tostring(err))
        end
    elseif cmd == "MOV" and self.session_mgr.is_host then
        local mv = NetProtocol.unpack_move(payload)
        if mv then
            local ok, why = self:submit_move(mv.seat, mv.fx, mv.fy, mv.tx, mv.ty, mv.promo)
            if not ok then
                Compat.log("Rejected client MOV from seat %d: %s", mv.seat, tostring(why))
                -- Send fresh snapshot so client corrects any stale state
                if self.game then
                    self.net:send("SYNC", self.game:serialize(), true, self.session_mgr, self.board)
                end
            end
        end
    elseif cmd == "APPLY" and not self.session_mgr.is_host then
        local ap = NetProtocol.unpack_apply(payload)
        if ap and self.game then
            local move = self.game:find_legal_move(ap.seat, ap.fx, ap.fy, ap.tx, ap.ty)
            if move then
                local res = self.game:apply_move(move, ap.outcome, nil, ap.promo)
                if ap.bounty_seat and ap.bounty_pts > 0 then
                    self.game.seats[ap.bounty_seat].score = self.game.seats[ap.bounty_seat].score + ap.bounty_pts
                end
                self.board_bridge:sync_move_result(self.game, res)
                self.board_bridge:update_cameras(self.session_mgr, self.game.turn)
                if self.game.game_over then
                    CombatBridge.patch_end_screen(self.game, self.cfg)
                end
            else
                -- Out of sync -> ask host for full snapshot
                self.net:send("HELLO", Constants.MOD_VERSION, false, self.session_mgr, self.board)
            end
        end
    elseif cmd == "CMB" and not self.session_mgr.is_host then
        local kind, s_str = payload:match("^([%a0-9_]+),(%d+)")
        if kind and s_str then
            self.hud:show_toast(string.format("%s triggered %s!", Constants.SEATS[tonumber(s_str)].name_en, kind:upper()))
        end
    elseif cmd == "RESIGN" and self.session_mgr.is_host then
        local sid = tonumber(payload)
        if sid and sid >= 1 and sid <= 4 then
            self:request_resign(sid)
        end
    elseif cmd == "RESET" and not self.session_mgr.is_host then
        self.board_bridge:clear_highlights()
        self.hud:show_toast("Host restarted the 4-Player match!")
    end
end

function Controller:register_keybinds()
    local k = self.cfg.keys or {}
    local bound = 0
    local function add(key_name, fn)
        if Compat.bind_key(key_name, function()
            fn()
            self.hud:sync_umg(self, true)
        end) then
            bound = bound + 1
        end
    end

    add(k.toggle_menu, function()
        local is_open = self.hud:toggle_menu()
        Compat.info("Menu toggled: %s", is_open and "OPEN" or "CLOSED")
    end)
    add(k.toggle_menu_alt, function()
        local is_open = self.hud:toggle_menu()
        Compat.info("Menu toggled (alt): %s", is_open and "OPEN" or "CLOSED")
    end)
    add(k.menu_up, function() self.hud:move_cursor(-1) end)
    add(k.menu_down, function() self.hud:move_cursor(1) end)
    add(k.menu_left, function() self.hud:adjust_current(-1) end)
    add(k.menu_right, function() self.hud:adjust_current(1) end)
    add(k.menu_confirm, function() self.hud:confirm_current() end)

    add(k.toggle_minimap, function()
        self.cfg.hud.show_minimap = not self.cfg.hud.show_minimap
        self.hud:show_toast("Minimap: " .. (self.cfg.hud.show_minimap and "ON" or "OFF"), 2.0)
    end)
    add(k.cycle_spectator, function()
        if self.combat_bridge:is_in_combat() then
            local lbl = self.combat_bridge:cycle_spectator_view(self.session_mgr, self.board_bridge)
            if lbl then
                self.hud.spectator_label = lbl
                self.hud:show_toast("Spectator cam: " .. lbl, 2.0)
            end
        end
    end)
    add(k.resign_seat, function() self:request_resign() end)
    add(k.quick_resolve_fps, function()
        if self.combat_bridge:is_in_combat() and self.session_mgr.is_host then
            self.combat_bridge:quick_resolve(self.board, self.session_mgr)
        end
    end)
    add(k.rebuild_board, function()
        if Compat.is_valid(self.board) then
            self:start_or_rebuild_match(self.board)
        else
            self:scan_world_objects()
            if not Compat.is_valid(self.board) then
                self.hud:show_toast("Start a chess match first, then press [F9] to rebuild 14x14 board.", 3.5)
            end
        end
    end)
    add(k.dump_diagnostics, function()
        local path = Diagnostics.dump_to_file(self)
        self.hud:show_toast(path and ("Diagnostics saved: " .. path) or "Diagnostics written to UE4SS.log")
    end)
    Compat.info("Registered %d keybinds (menu=%s/%s)", bound, tostring(k.toggle_menu), tostring(k.toggle_menu_alt))
end

function Controller:register_console_commands()
    if type(RegisterConsoleCommandHandler) ~= "function" then return end

    local function reg(name, fn)
        pcall(RegisterConsoleCommandHandler, name, function(_cmd, parts, _ar)
            local ok, err = pcall(fn, parts or {})
            if not ok then
                Compat.err("Console command '%s' error: %s", name, tostring(err))
            end
            self.hud:sync_umg(self, true)
            return true
        end)
    end

    reg("4p_menu", function()
        local is_open = self.hud:toggle_menu()
        Compat.info("Menu: %s", is_open and "OPEN" or "CLOSED")
    end)

    reg("4p_help", function()
        Compat.info("Commands: 4p_menu | 4p_toggle | 4p_mode <ffa|teams_2v2|ffa_3p|3p> | 4p_combat <duel_1v1|hybrid_king|team_2v2|royal_rumble> | 4p_layout <expand|fit_table> | 4p_seat <1-4> <human|bot> | 4p_move <from> <to> | 4p_resign [seat] | 4p_resolve | 4p_rebuild | 4p_diag")
    end)

    reg("4p_toggle", function()
        self.cfg.enabled_by_default = not self.cfg.enabled_by_default
        self.hud:show_toast("4P/3P Mode: " .. (self.cfg.enabled_by_default and "ON" or "OFF"))
    end)

    reg("4p_mode", function(parts)
        local raw = tostring(parts[1] or ""):lower()
        local alias = {
            ffa = "ffa", ["4p"] = "ffa", ffa4 = "ffa", ["4"] = "ffa",
            teams_2v2 = "teams_2v2", ["2v2"] = "teams_2v2", teams = "teams_2v2",
            ffa_3p = "ffa_3p", ["3p"] = "ffa_3p", ffa3 = "ffa_3p", ["3"] = "ffa_3p",
        }
        local m = alias[raw]
        if m then
            local prev_n = self.game and self.game:get_active_seat_count() or Constants.active_seat_count(self.cfg.game_mode)
            self.cfg.game_mode = m
            local next_n = Constants.active_seat_count(m)
            if self.active and Compat.is_valid(self.board) and prev_n ~= next_n then
                self:start_or_rebuild_match(self.board)
            else
                if self.game then self.game.opts.game_mode = m end
                self.hud:show_toast("Game Mode -> " .. m)
            end
        else
            Compat.warn("Usage: 4p_mode <ffa|teams_2v2|ffa_3p> (aliases: 4p, 2v2, 3p)")
        end
    end)

    reg("4p_combat", function(parts)
        local m = parts[1]
        for _, v in ipairs(Constants.COMBAT_MODES) do
            if v == m then
                self.cfg.combat_mode = m
                self.hud:show_toast("4P Combat Mode -> " .. m)
                return
            end
        end
        Compat.warn("Usage: 4p_combat <duel_1v1|hybrid_king|team_2v2|royal_rumble>")
    end)

    reg("4p_layout", function(parts)
        local l = parts[1]
        if l == "expand" or l == "fit_table" then
            self.cfg.board_layout = l
            if self.active and self.game and Compat.is_valid(self.board) then
                self.board_bridge:build_from_game(self.board, self.game)
                self.board_bridge:update_cameras(self.session_mgr, self.game.turn)
            end
            self.hud:show_toast("4P Board Layout -> " .. l)
        else
            Compat.warn("Usage: 4p_layout <expand|fit_table>")
        end
    end)

    reg("4p_seat", function(parts)
        local sid = tonumber(parts[1])
        local ctrl = parts[2]
        if sid and sid >= 1 and sid <= 4 and (ctrl == "human" or ctrl == "bot") then
            self.session_mgr.seats[sid].control = ctrl
            self.cfg.seat_types[sid] = ctrl
            if ctrl == "bot" and not Compat.is_valid(self.session_mgr.seats[sid].player_controller) then
                self.session_mgr.seats[sid].label = "Bot " .. sid
            elseif ctrl == "human" and not Compat.is_valid(self.session_mgr.seats[sid].player_controller) then
                self.session_mgr.seats[sid].label = "Hotseat P" .. sid
            end
            self.hud:show_toast(string.format("Seat %d -> %s", sid, ctrl))
            self:maybe_schedule_bot_turn()
        else
            Compat.warn("Usage: 4p_seat <1-4> <human|bot>")
        end
    end)

    reg("4p_move", function(parts)
        if not self.active or not self.game then
            Compat.warn("No active 4P match")
            return
        end
        local fx, fy = Geometry.parse_label(parts[1])
        local tx, ty = Geometry.parse_label(parts[2])
        if not fx or not tx then
            Compat.warn("Usage: 4p_move <from> <to>  (e.g. 4p_move e2 e4, files a..n, ranks 1..14)")
            return
        end
        local seat = self.session_mgr.is_online and self.session_mgr.local_seat or self.game.turn
        local ok, status = self:submit_move(seat, fx, fy, tx, ty, parts[3])
        Compat.info("4p_move %s->%s: ok=%s (%s)", tostring(parts[1]), tostring(parts[2]), tostring(ok), tostring(status))
    end)

    reg("4p_resign", function(parts)
        local sid = tonumber(parts[1])
        self:request_resign(sid)
    end)

    reg("4p_resolve", function()
        if self.combat_bridge:is_in_combat() and self.session_mgr.is_host then
            self.combat_bridge:quick_resolve(self.board, self.session_mgr)
        else
            Compat.warn("No active host combat encounter to resolve")
        end
    end)

    reg("4p_rebuild", function()
        if Compat.is_valid(self.board) then
            self:start_or_rebuild_match(self.board)
        else
            self:scan_world_objects()
        end
    end)

    reg("4p_diag", function()
        Diagnostics.dump_to_file(self)
    end)
end

return Controller
