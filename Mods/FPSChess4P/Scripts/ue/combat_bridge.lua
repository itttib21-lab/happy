-- Bridges `core.combat_rules` with FPS Chess's native first-person combat pipeline:
--   * 1v1 Duel      : Reuses BP_ChessBoard_C:InitiateCombat natively; orbits the other 2 players as spectators.
--   * 2v2 Skirmish  : Spawns ally BP_PieceChar_C reinforcements via SpawnPieceChar, tints by seat,
--                     blocks friendly fire in DamageServer/DamageAll, defers EndCombat until a whole team falls.
--   * Royal Rumble  : Spawns up to 4 champions in opposite arena quadrants; last survivor wins!

local Constants = require("core.constants")
local CombatRules = require("core.combat_rules")
local Compat = require("ue.compat")
local Reflection = require("ue.reflection")

local CombatBridge = {}
CombatBridge.__index = CombatBridge

function CombatBridge.new(cfg, callbacks)
    local self = setmetatable({}, CombatBridge)
    self.cfg = cfg
    self.callbacks = callbacks or {} -- { on_combat_finished(encounter, resolution), on_toast(msg) }
    self.active_encounter = nil
    self.char_to_seat = {}           -- obj_key(BP_PieceChar_C) -> seat_id
    self.extra_chars = {}            -- list of reinforcement BP_PieceChar_C actors we spawned
    self.extra_ai_controllers = {}   -- list of CPUController_C spawned for bot reinforcements
    self.saved_board_players = nil   -- { p1, p2 } backup during duel
    self.spectator_mode_idx = 1      -- 1=Overview, 2=Follow Fighter 1, 3=Follow Fighter 2, ...
    self.last_damage_by = {}         -- victim_seat -> shooter_seat (for kill credit)
    self.suppress_vanilla_end = false
    self._base_char_hooked = false
    return self
end

function CombatBridge:is_in_combat()
    return self.active_encounter ~= nil and not self.active_encounter.finished
end

--- Cycle spectator camera target for non-combatants (`Tab`).
function CombatBridge:cycle_spectator_view(session_mgr, board_bridge)
    if not self:is_in_combat() then return nil end
    local enc = self.active_encounter
    local total_modes = 1 + #enc.combatants
    self.spectator_mode_idx = (self.spectator_mode_idx % total_modes) + 1
    self:apply_spectator_cameras(session_mgr, board_bridge)
    if self.spectator_mode_idx == 1 then
        return "Overview"
    end
    local f = enc.combatants[self.spectator_mode_idx - 1]
    return f and (Constants.SEATS[f.seat].name_en .. " " .. f.piece_type) or "Overview"
end

function CombatBridge:apply_spectator_cameras(session_mgr, board_bridge)
    if not self.active_encounter or not board_bridge or not board_bridge.frame then return end
    local enc = self.active_encounter
    local frame = board_bridge.frame
    local cam_cfg = self.cfg.camera or {}
    local height_off = cam_cfg.spectator_height_offset or 650.0
    local dist_scale = cam_cfg.spectator_distance_scale or 1.35

    for idx, seat_id in ipairs(enc.spectators) do
        local slot = session_mgr and session_mgr.seats[seat_id]
        local pc = slot and slot.player_controller
        local pawn = slot and slot.player_pawn

        if self.spectator_mode_idx > 1 and Compat.is_valid(pc) then
            local target_fighter = enc.combatants[self.spectator_mode_idx - 1]
            if target_fighter and Compat.is_valid(target_fighter.piece_char) then
                Compat.call(pc, "SetViewTargetWithBlend", target_fighter.piece_char, 0.25, 0, 0, false)
            end
        elseif Compat.is_valid(pawn) then
            local angle = math.rad(45 + (idx - 1) * 180)
            local radius = frame.step_avg * 6.0 * dist_scale
            local loc = {
                X = frame.center.X + math.cos(angle) * radius,
                Y = frame.center.Y + math.sin(angle) * radius,
                Z = frame.center.Z + height_off,
            }
            local look_yaw = math.deg(math.atan(frame.center.Y - loc.Y, frame.center.X - loc.X))
            Compat.set_actor_location(pawn, loc, true)
            Compat.set_actor_rotation(pawn, { Pitch = -42.0, Yaw = look_yaw, Roll = 0.0 })
            if Compat.is_valid(pc) then
                Compat.call(pc, "SetViewTargetWithBlend", pawn, 0.25, 0, 0, false)
            end
        end
    end
end

--- Start a 4P FPS combat encounter for `move`.
-- Returns the created encounter; if all participants are AI bots, auto-resolves immediately!
function CombatBridge:start_encounter(board, game, move, session_mgr, board_bridge)
    local enc = CombatRules.create_encounter(game, move, {
        combat_mode = self.cfg.combat_mode,
        arena_casualties = self.cfg.arena_casualties,
        tie_rule = self.cfg.tie_rule,
        friendly_fire_2v2 = self.cfg.friendly_fire_2v2,
    })
    self.active_encounter = enc
    self.char_to_seat = {}
    self.extra_chars = {}
    self.extra_ai_controllers = {}
    self.last_damage_by = {}
    self.spectator_mode_idx = 1

    -- Check if at least one combatant is human-controlled
    local any_human = false
    for _, c in ipairs(enc.combatants) do
        if not session_mgr:is_seat_bot(c.seat) then
            any_human = true
            break
        end
    end

    -- Pure bot clash -> weighted auto-resolve so bot turns stay brisk!
    if not any_human then
        local res = enc:auto_resolve()
        self:_notify_finished(enc, res)
        return enc
    end

    -- Save vanilla PlayerOne/PlayerTwo before remapping to primary attacker/defender
    self.saved_board_players = {
        p1 = Compat.get_prop(board, "PlayerOne"),
        p2 = Compat.get_prop(board, "PlayerTwo"),
    }

    local p1_pawn = session_mgr.seats[enc.attacker_seat] and session_mgr.seats[enc.attacker_seat].player_pawn
    local p2_pawn = session_mgr.seats[enc.defender_seat] and session_mgr.seats[enc.defender_seat].player_pawn
    if Compat.is_valid(p1_pawn) then Compat.set_prop(board, "PlayerOne", p1_pawn) end
    if Compat.is_valid(p2_pawn) then Compat.set_prop(board, "PlayerTwo", p2_pawn) end

    local atk_actor = board_bridge:get_piece_actor(enc.combatants[1].piece_id)
    local def_actor = board_bridge:get_piece_actor(enc.combatants[2].piece_id)
    local sq_actor = board_bridge:get_square_actor(move.to_x, move.to_y)

    -- For 2v2 / Royal Rumble we prevent vanilla JudgePiece from ending combat after the first kill
    self.suppress_vanilla_end = (enc.kind ~= "duel_1v1")

    -- Launch FPS Chess's native InitiateCombat for the 2 primary combatants
    local ok_init = Compat.call(board, "InitiateCombat", false, atk_actor, def_actor, sq_actor)
    if not ok_init then
        Compat.warn("InitiateCombat call failed; falling back to auto_resolve")
        local res = enc:auto_resolve()
        self:_restore_board_players(board)
        self:_notify_finished(enc, res)
        return enc
    end

    -- Slightly delayed registration/spawning once InitiateCombat has created PieceChar1 & PieceChar2
    Compat.delay_ms(350, function()
        if self.active_encounter ~= enc or enc.finished then return end
        self:_attach_primary_chars(board, enc)
        if enc.kind == "team_2v2" or enc.kind == "royal_rumble" then
            self:_spawn_reinforcements(board, enc, session_mgr, board_bridge, sq_actor)
        end
        self:apply_spectator_cameras(session_mgr, board_bridge)
    end)

    return enc
end

function CombatBridge:_register_char(char_actor, fighter)
    if not Compat.is_valid(char_actor) then return end
    fighter.piece_char = char_actor
    local key = Compat.obj_key(char_actor)
    if key then
        self.char_to_seat[key] = fighter.seat
    end
    local rgba = (self.cfg.seat_colors and self.cfg.seat_colors[fighter.seat])
        or Constants.SEATS[fighter.seat].default_color
    Reflection.tint_actor_meshes(char_actor, rgba, self.cfg.overrides and self.cfg.overrides.material_color_params)
    self:_ensure_piece_char_hooks(char_actor)
end

function CombatBridge:_attach_primary_chars(board, enc)
    local c1 = Compat.get_prop(board, "PieceChar1")
    local c2 = Compat.get_prop(board, "PieceChar2")
    if Compat.is_valid(c1) then
        self:_register_char(c1, enc.combatants[1])
    end
    if Compat.is_valid(c2) then
        self:_register_char(c2, enc.combatants[2])
    end
end

--- Spawn reinforcement BP_PieceChar_C fighters for slots 3 & 4 (2v2 Skirmish or Royal Rumble).
function CombatBridge:_spawn_reinforcements(board, enc, session_mgr, board_bridge, sq_actor)
    local world = Compat.get_world(board)
    if not Compat.is_valid(world) then return end

    local layout = CombatRules.get_spawn_layout(enc.kind, #enc.combatants)
    local frame = board_bridge.frame
    local spacing = frame and (frame.step_avg * 2.2) or 220.0
    local c1 = enc.combatants[1].piece_char
    local c2 = enc.combatants[2].piece_char
    local base_c1 = Compat.is_valid(c1) and Compat.get_actor_location(c1) or (frame and frame.center) or { X = 0, Y = 0, Z = 100 }
    local base_c2 = Compat.is_valid(c2) and Compat.get_actor_location(c2) or { X = base_c1.X, Y = base_c1.Y + spacing * 2, Z = base_c1.Z }
    local mid = {
        X = (base_c1.X + base_c2.X) * 0.5,
        Y = (base_c1.Y + base_c2.Y) * 0.5,
        Z = math.max(base_c1.Z, base_c2.Z) + 10.0,
    }

    -- Arena forward axis (from primary attacker toward primary defender)
    local fx, fy = base_c2.X - base_c1.X, base_c2.Y - base_c1.Y
    local flen = math.sqrt(fx * fx + fy * fy)
    if flen < 1.0 then
        fx, fy, flen = 0, 1, spacing * 2
    end
    fx, fy = fx / flen, fy / flen
    local rx, ry = -fy, fx
    local half_span = math.max(flen * 0.5, spacing)

    -- Reposition primary fighters slightly laterally in 2v2 so teammates spawn side-by-side
    if enc.kind == "team_2v2" then
        for i = 1, 2 do
            local ch = enc.combatants[i].piece_char
            local sl = layout[i]
            if Compat.is_valid(ch) and sl then
                Compat.set_actor_location(ch, {
                    X = mid.X + fx * (sl.forward * half_span) + rx * (sl.lateral * spacing * 0.65),
                    Y = mid.Y + fy * (sl.forward * half_span) + ry * (sl.lateral * spacing * 0.65),
                    Z = mid.Z,
                }, true)
            end
        end
    end

    local cpu_cls = Reflection.find_class((self.cfg.overrides and self.cfg.overrides.cpu_controller_short) or "CPUController_C")

    for i = 3, #enc.combatants do
        local f = enc.combatants[i]
        local p_actor = board_bridge:get_piece_actor(f.piece_id)
        local sl = layout[i] or { lateral = 1, forward = 0, yaw_offset = 90 }
        local spawn_loc = {
            X = mid.X + fx * (sl.forward * half_span) + rx * (sl.lateral * spacing * (enc.kind == "team_2v2" and 0.65 or 1.0)),
            Y = mid.Y + fy * (sl.forward * half_span) + ry * (sl.lateral * spacing * (enc.kind == "team_2v2" and 0.65 or 1.0)),
            Z = mid.Z,
        }
        local look_yaw = math.deg(math.atan(mid.Y - spawn_loc.Y, mid.X - spawn_loc.X))
        local spawn_rot = { Pitch = 0, Yaw = look_yaw, Roll = 0 }

        -- Prefer native BP_ChessBoard_C:SpawnPieceChar, fall back to direct UWorld:SpawnActor
        local spawned_char = nil
        if Compat.is_valid(p_actor) then
            local ok_sp, out_char = Compat.call(board, "SpawnPieceChar", p_actor)
            if ok_sp and Compat.is_valid(out_char) then
                spawned_char = out_char
            end
        end
        if not Compat.is_valid(spawned_char) then
            local is_bside = p_actor and Compat.get_prop(p_actor, "BSide") == true or (self.cfg.use_bside_pieces == true)
            local char_cls = Reflection.find_piece_char_class(f.piece_type, is_bside, self.cfg.overrides)
            if Compat.is_valid(char_cls) then
                spawned_char = Compat.spawn_actor(world, char_cls, spawn_loc, spawn_rot)
            end
        end

        if Compat.is_valid(spawned_char) then
            Compat.set_actor_location(spawned_char, spawn_loc, true)
            Compat.set_actor_rotation(spawned_char, spawn_rot)
            Compat.set_prop(spawned_char, "chessboard", board)
            Compat.set_prop(spawned_char, "RepresentedPiece", p_actor)
            Compat.set_prop(spawned_char, "ContestedSquare", sq_actor)
            Compat.set_prop(spawned_char, "Black", Constants.SEATS[f.seat].is_vanilla_black)
            Compat.set_prop(spawned_char, "Dead", false)

            local slot = session_mgr.seats[f.seat]
            if slot and Compat.is_valid(slot.player_pawn) then
                Compat.set_prop(spawned_char, "OwningPlayer", slot.player_pawn)
            end

            -- Hide static chess piece on the board while its character fights
            if Compat.is_valid(p_actor) then
                Compat.call(board, "DisablePiece", p_actor)
                Compat.call(spawned_char, "EnterCombatMode", p_actor)
            end

            -- Possess with connected human PlayerController OR CPUController_C bot
            if slot and not session_mgr:is_seat_bot(f.seat) and Compat.is_valid(slot.player_controller) then
                Compat.call(slot.player_controller, "Possess", spawned_char)
                Compat.call(spawned_char, "CreateHUD", slot.player_controller)
                Compat.call(spawned_char, "InitHUD")
            elseif Compat.is_valid(cpu_cls) then
                local ai_ctrl = Compat.spawn_actor(world, cpu_cls, spawn_loc, spawn_rot)
                if Compat.is_valid(ai_ctrl) then
                    Compat.call(ai_ctrl, "Possess", spawned_char)
                    self.extra_ai_controllers[#self.extra_ai_controllers + 1] = ai_ctrl
                end
            end

            Compat.call(spawned_char, "UnlockMovement")
            Compat.call(spawned_char, "Unlock Abilities", 0.5)
            self:_register_char(spawned_char, f)
            self.extra_chars[#self.extra_chars + 1] = spawned_char
            Compat.info("Spawned reinforcement %s for Seat %d (%s)", f.piece_type, f.seat, enc.kind)
        else
            Compat.warn("Could not spawn reinforcement character for Seat %d (%s)", f.seat, f.piece_type)
            -- Mark unspawnable helper dead only conceptually if team has no other member; safer: remove from encounter
            f.alive = false
        end
    end

    -- Populate each combatant's native `Opponents` TArray if writable
    self:_wire_opponents_arrays(enc)
end

function CombatBridge:_wire_opponents_arrays(enc)
    for _, me in ipairs(enc.combatants) do
        if Compat.is_valid(me.piece_char) then
            local foes = {}
            for _, other in ipairs(enc.combatants) do
                if other.seat ~= me.seat and Compat.is_valid(other.piece_char) then
                    local is_ally = (enc.game_mode == "teams_2v2" and other.team == me.team)
                    if not is_ally then
                        foes[#foes + 1] = other.piece_char
                    end
                end
            end
            Compat.set_prop(me.piece_char, "Opponents", foes)
        end
    end
end

--- Install Blueprint hooks on base BP_PieceChar_C (and concrete subclass) for friendly-fire filtering & kill tracking.
function CombatBridge:_ensure_piece_char_hooks(char_actor)
    if not Compat.is_valid(char_actor) then return end

    local function on_damage(ctx, amount_p, enemy_p)
        if not self:is_in_combat() then return end
        local enc = self.active_encounter
        local shooter = Compat.unwrap(ctx)
        local victim = Compat.unwrap(enemy_p)
        local amount = Compat.unwrap(amount_p)
        local s_seat = shooter and self.char_to_seat[Compat.obj_key(shooter)] or nil
        local v_seat = victim and self.char_to_seat[Compat.obj_key(victim)] or nil
        if not s_seat or not v_seat then return end

        if enc:should_block_damage(s_seat, v_seat) then
            -- Blueprint hooks run post-event in UE4SS, so immediately refund blocked friendly-fire HP
            if type(amount) == "number" and amount > 0 and Compat.is_valid(victim) then
                local cur_hp = Compat.get_prop(victim, "Health")
                local max_hp = Compat.get_prop(victim, "MaxHealth") or 100
                if type(cur_hp) == "number" and cur_hp < max_hp then
                    Compat.set_prop(victim, "Health", math.min(max_hp, cur_hp + amount))
                    if cur_hp <= 0 then
                        Compat.set_prop(victim, "Dead", false)
                    end
                end
            end
            return
        end

        self.last_damage_by[v_seat] = s_seat
    end

    local function on_die(_ctx, piece_p)
        if not self:is_in_combat() then return end
        local dead_char = Compat.unwrap(piece_p)
        if Compat.is_valid(dead_char) then
            self:handle_piece_char_death(dead_char)
        end
    end

    -- Prefer true base BP_PieceChar_C class so all piece subclasses share a single hook
    if not self._base_char_hooked then
        local base_name = (self.cfg.overrides and self.cfg.overrides.piece_char_class_short) or "BP_PieceChar_C"
        local base_cls = Reflection.find_class(base_name)
        if Compat.is_valid(base_cls) and Compat.get_short_name(base_cls) == base_name then
            local ok_base = Reflection.hook_bp_func(base_cls, "DamageServer", on_damage)
            Reflection.hook_bp_func(base_cls, "DamageAll", on_damage)
            Reflection.hook_bp_func(base_cls, "DieClient", on_die)
            if ok_base then
                self._base_char_hooked = true
                return
            end
        end
    end

    -- Fallback: hook concrete subclass (deduplicated inside Compat.register_hook_once)
    Reflection.hook_bp_func(char_actor, "DamageServer", on_damage)
    Reflection.hook_bp_func(char_actor, "DamageAll", on_damage)
    Reflection.hook_bp_func(char_actor, "DieClient", on_die)
end

--- Called when BP_ChessBoard_C:JudgePiece or BP_PieceChar_C:DieClient reports a death.
function CombatBridge:handle_piece_char_death(piece_char, board, session_mgr, board_bridge)
    if not self:is_in_combat() then return end
    local enc = self.active_encounter
    local key = Compat.obj_key(piece_char)
    local victim_seat = key and self.char_to_seat[key] or nil
    if not victim_seat then return end

    local killer_seat = self.last_damage_by[victim_seat]
    local finished, res = enc:record_death(victim_seat, killer_seat)

    if not finished then
        -- Multi-player battle continues! Keep arena alive and send fallen player to spectator view
        if Compat.is_valid(board) then
            Compat.set_prop(board, "EndingCombat", false)
            Compat.set_prop(board, "InCombat", true)
        end
        if session_mgr and board_bridge then
            enc.spectators[#enc.spectators + 1] = victim_seat
            self:apply_spectator_cameras(session_mgr, board_bridge)
        end
        if self.callbacks.on_toast then
            self.callbacks.on_toast(string.format("%s knocked out! Battle continues...", Constants.SEATS[victim_seat].name_en))
        end
        return
    end

    -- Encounter complete!
    self.suppress_vanilla_end = false
    self:cleanup_reinforcements(board, session_mgr)
    self:_restore_board_players(board)
    self:_notify_finished(enc, res)
end

--- Called on BP_ChessBoard_C:EndCombat hook to catch duels ended natively by FPS Chess.
function CombatBridge:handle_native_end_combat(board, session_mgr)
    if not self.active_encounter then return end
    local enc = self.active_encounter

    if self.suppress_vanilla_end and not enc.finished then
        -- Suppress premature end while 2v2 / Royal Rumble still has multiple sides standing
        Compat.set_prop(board, "EndingCombat", false)
        Compat.set_prop(board, "InCombat", true)
        return
    end

    if not enc.finished then
        -- Inspect `Health`/`Dead` flags on PieceChar1 / PieceChar2 to deduce outcome
        for _, c in ipairs(enc.combatants) do
            if Compat.is_valid(c.piece_char) then
                local dead = Compat.get_prop(c.piece_char, "Dead") == true
                local hp = Compat.get_prop(c.piece_char, "Health")
                if dead or (type(hp) == "number" and hp <= 0) then
                    c.alive = false
                end
            end
        end
        local done, res = enc:evaluate_completion()
        if not done then
            -- Fallback: check board's Losers TArray
            local losers = Compat.tarray_to_list(Compat.get_prop(board, "Losers"))
            for _, lch in ipairs(losers) do
                local ls = self.char_to_seat[Compat.obj_key(lch) or ""]
                if ls and enc.by_seat[ls] then
                    enc.by_seat[ls].alive = false
                end
            end
            done, res = enc:evaluate_completion()
            if not done then
                res = enc:auto_resolve()
            end
        end
        self:cleanup_reinforcements(board, session_mgr)
        self:_restore_board_players(board)
        self:_notify_finished(enc, res)
    else
        self:cleanup_reinforcements(board, session_mgr)
        self:_restore_board_players(board)
    end
end

--- Quick manual resolution (F7 hotkey for local hot-seat / 1-keyboard testing).
function CombatBridge:quick_resolve(board, session_mgr)
    if not self:is_in_combat() then return nil end
    local enc = self.active_encounter
    self.suppress_vanilla_end = false
    local res = enc:auto_resolve()
    self:cleanup_reinforcements(board, session_mgr)
    if Compat.is_valid(board) then
        Compat.call(board, "EndCombat")
    end
    self:_restore_board_players(board)
    self:_notify_finished(enc, res)
    return res
end

function CombatBridge:cleanup_reinforcements(board, session_mgr)
    for _, ch in ipairs(self.extra_chars) do
        if Compat.is_valid(ch) then
            Compat.call(ch, "TerminateHUD")
            Compat.call(ch, "Exit Combat")
            local rep = Compat.get_prop(ch, "RepresentedPiece")
            if Compat.is_valid(board) and Compat.is_valid(rep) then
                Compat.call(board, "EnablePiece", rep)
            end
            Compat.call(ch, "K2_DestroyActor")
        end
    end
    self.extra_chars = {}

    for _, ai in ipairs(self.extra_ai_controllers) do
        if Compat.is_valid(ai) then
            Compat.call(ai, "UnPossess")
            Compat.call(ai, "K2_DestroyActor")
        end
    end
    self.extra_ai_controllers = {}

    -- Re-possess each human player's board camera pawn
    if session_mgr then
        for s = 1, 4 do
            local slot = session_mgr.seats[s]
            if slot and Compat.is_valid(slot.player_controller) and Compat.is_valid(slot.player_pawn) then
                Compat.call(slot.player_controller, "Possess", slot.player_pawn)
                Compat.call(slot.player_controller, "SetViewTargetWithBlend", slot.player_pawn, 0.2, 0, 0, false)
            end
        end
    end
end

function CombatBridge:_restore_board_players(board)
    if self.saved_board_players and Compat.is_valid(board) then
        if Compat.is_valid(self.saved_board_players.p1) then
            Compat.set_prop(board, "PlayerOne", self.saved_board_players.p1)
        end
        if Compat.is_valid(self.saved_board_players.p2) then
            Compat.set_prop(board, "PlayerTwo", self.saved_board_players.p2)
        end
    end
    self.saved_board_players = nil
end

function CombatBridge:_notify_finished(enc, res)
    self.active_encounter = nil
    self.char_to_seat = {}
    self.last_damage_by = {}
    if self.callbacks.on_combat_finished then
        self.callbacks.on_combat_finished(enc, res)
    end
end

--- Update vanilla EndScreen_C widget text if it appears on screen when 4P match concludes.
function CombatBridge.patch_end_screen(game, cfg)
    local es_short = (cfg.overrides and cfg.overrides.end_screen_short) or "EndScreen_C"
    local es = Compat.find_first(es_short)
    if not Compat.is_valid(es) then return end
    local wt = Compat.get_prop(es, "WinnerText")
    if not Compat.is_valid(wt) then return end

    local lang = (cfg.hud and cfg.hud.language) or "en"
    local msg = CombatBridge.format_winner_banner(game, lang)
    Compat.call(wt, "SetText", Compat.make_ftext(msg))
end

function CombatBridge.format_winner_banner(game, lang)
    local ru = (lang == "ru")
    if not game or not game.game_over then return "" end
    if game.winner_type == "team" and game.winner_team then
        local t = Constants.TEAMS[game.winner_team]
        return ru and ("ПОБЕДА: " .. t.name_ru) or ("VICTORY: " .. t.name_en)
    elseif game.winner_type == "seat" and game.winner_ids[1] then
        local s = Constants.SEATS[game.winner_ids[1]]
        return ru and ("ПОБЕДА: " .. s.name_ru) or ("VICTORY: " .. s.name_en)
    else
        local names = {}
        for _, sid in ipairs(game.winner_ids or {}) do
            local s = Constants.SEATS[sid]
            names[#names + 1] = ru and s.name_ru or s.name_en
        end
        local joined = table.concat(names, " & ")
        return ru and ("НИЧЬЯ: " .. joined) or ("DRAW: " .. joined)
    end
end

return CombatBridge
