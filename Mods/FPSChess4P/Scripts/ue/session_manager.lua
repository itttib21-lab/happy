-- Online / LAN 4-player session expansion & seat ownership manager.
-- Hooks verified FPS Chess UE4.26 session classes:
--   * /Script/AdvancedSessions.CreateSessionCallbackProxyAdvanced:CreateAdvancedSession
--   * /Script/AdvancedSessions.UpdateSessionCallbackProxyAdvanced:UpdateSession
--   * FPSChessGameInstance_C:HostGame  (tags room name "[4P] ")
--   * FPSChessGameInstance_C:JoinGame  (bypasses vanilla 2-player CheckFull for 4P sessions)
--   * /Script/Engine.GameModeBase:OnPostLogin (raises GameSession.MaxPlayers to 4 & assigns seat 1..4)

local Constants = require("core.constants")
local Compat = require("ue.compat")
local Reflection = require("ue.reflection")

local SessionManager = {}
SessionManager.__index = SessionManager

function SessionManager.new(cfg, callbacks)
    local self = setmetatable({}, SessionManager)
    self.cfg = cfg
    self.callbacks = callbacks or {} -- { on_seats_changed(seats), on_client_joined(pc, seat_id), on_is_4p_enabled() }
    self.is_host = true
    self.is_online = false
    self.local_seat = 1
    self.seats = {}
    for s = 1, 4 do
        self.seats[s] = {
            id = s,
            control = (cfg.seat_types and cfg.seat_types[s]) or (s == 1 and "human" or "bot"),
            label = (s == 1) and "Host" or ((cfg.seat_types and cfg.seat_types[s] == "human") and ("P" .. s) or ("Bot " .. s)),
            player_controller = nil,
            player_pawn = nil, -- ABP_Player_C
            player_state = nil,
            net_key = nil,
        }
    end
    return self
end

function SessionManager:_is_4p_enabled()
    if self.callbacks.is_4p_enabled then
        return self.callbacks.is_4p_enabled() == true
    end
    return self.cfg.enabled_by_default == true
end

--- Active seat count for the current format (3 in `ffa_3p`, 4 in `ffa` / `teams_2v2`).
function SessionManager:get_active_seat_count()
    return Constants.active_seat_count(self.cfg.game_mode)
end

function SessionManager:is_seat_active(seat_id)
    return Constants.is_seat_active(self.cfg.game_mode, seat_id)
end

function SessionManager:get_target_player_count()
    local max_cfg = (self.cfg.network and self.cfg.network.max_players) or 4
    local active_n = self:get_active_seat_count()
    return math.min(max_cfg, active_n)
end

--- Register native `/Script/` session hooks early during mod boot.
function SessionManager:install_native_hooks()
    local net_cfg = self.cfg.network or {}

    -- 1. Bump PublicConnections from 2 -> 3/4 when creating Steam/LAN AdvancedSession
    Compat.register_hook_once(
        "/Script/AdvancedSessions.CreateSessionCallbackProxyAdvanced:CreateAdvancedSession",
        function(_ctx, _world_ctx, _extra, _pc, public_conns, _private_conns)
            if not self:_is_4p_enabled() or not net_cfg.patch_session_slots then
                return
            end
            local target_slots = self:get_target_player_count()
            local cur = Compat.unwrap(public_conns)
            if type(cur) == "number" and cur < target_slots then
                Compat.set_param(public_conns, target_slots)
                Compat.info("Patched CreateAdvancedSession PublicConnections: %d -> %d", cur, target_slots)
            end
            self.is_host = true
            self.is_online = true
        end
    )

    -- 2. Keep PublicConnections == 3/4 across UpdateSession refreshes
    Compat.register_hook_once(
        "/Script/AdvancedSessions.UpdateSessionCallbackProxyAdvanced:UpdateSession",
        function(_ctx, _world_ctx, _extra, public_conns)
            if not self:_is_4p_enabled() or not net_cfg.patch_session_slots then
                return
            end
            local target_slots = self:get_target_player_count()
            local cur = Compat.unwrap(public_conns)
            if type(cur) == "number" and cur < target_slots then
                Compat.set_param(public_conns, target_slots)
                Compat.log("Patched UpdateSession PublicConnections: %d -> %d", cur, target_slots)
            end
        end
    )

    -- 3. Fallback: vanilla UE4 OnlineSubsystemUtils CreateSession (in case a patch switched proxies)
    Compat.register_hook_once(
        "/Script/OnlineSubsystemUtils.CreateSessionCallbackProxy:CreateSession",
        function(_ctx, _world_ctx, _pc, public_conns)
            if not self:_is_4p_enabled() or not net_cfg.patch_session_slots then
                return
            end
            local target_slots = self:get_target_player_count()
            local cur = Compat.unwrap(public_conns)
            if type(cur) == "number" and cur < target_slots then
                Compat.set_param(public_conns, target_slots)
                Compat.info("Patched CreateSession PublicConnections: %d -> %d", cur, target_slots)
            end
        end
    )

    -- 4. Track new players joining our Listen Server
    Compat.register_hook_once(
        "/Script/Engine.GameModeBase:K2_PostLogin",
        function(ctx, new_player)
            if not self:_is_4p_enabled() then return end
            local gm = Compat.unwrap(ctx)
            local pc = Compat.unwrap(new_player)
            self:ensure_game_session_capacity(gm)
            if Compat.is_valid(pc) then
                Compat.delay_ms(250, function()
                    self:refresh_players_on_host(pc)
                end)
            end
        end
    )

    -- 5. Clean up disconnected clients
    Compat.register_hook_once(
        "/Script/Engine.GameModeBase:K2_OnLogout",
        function(_ctx, exiting)
            if not self:_is_4p_enabled() then return end
            local ctrl = Compat.unwrap(exiting)
            if Compat.is_valid(ctrl) then
                self:handle_controller_logout(ctrl)
            end
        end
    )
end

--- Register Blueprint hooks on FPSChessGameInstance_C once it exists in memory.
function SessionManager:install_game_instance_hooks()
    local gi_name = (self.cfg.overrides and self.cfg.overrides.game_instance_short) or "FPSChessGameInstance_C"
    local gi = Compat.find_first(gi_name)
    if not Compat.is_valid(gi) then
        return false
    end
    local net_cfg = self.cfg.network or {}

    Reflection.hook_bp_func(gi, "HostGame", function(ctx, _is_lan, room_name)
        if not self:_is_4p_enabled() then return end
        self.is_host = true
        self.is_online = true
        local target_slots = self:get_target_player_count()
        if net_cfg.tag_room_name then
            local inst = Compat.unwrap(ctx)
            local cur_name = Compat.to_string(Compat.get_prop(inst, "RoomName") or Compat.unwrap(room_name))
            local tag = (self.cfg.game_mode == "ffa_3p") and "[3P]" or "[4P]"
            if cur_name ~= "" and cur_name:sub(1, 4) ~= "[4P]" and cur_name:sub(1, 4) ~= "[3P]" then
                Compat.set_prop(inst, "RoomName", tag .. " " .. cur_name)
            end
        end
        Compat.info("HostGame intercepted in %s mode (max %d slots)", tostring(self.cfg.game_mode), target_slots)
    end)

    Reflection.hook_bp_func(gi, "JoinGame", function(_ctx, _session, _umg_session, check_full)
        if not self:_is_4p_enabled() or not net_cfg.bypass_join_check_full then return end
        self.is_host = false
        self.is_online = true
        -- Note: Blueprint RegisterHook runs post-event in UE4SS, so we also patch UMG_Session / CheckFull when called
        Compat.set_param(check_full, false)
        Compat.log("JoinGame observed in 4P mode")
    end)

    return true
end

--- Raise AGameSession.MaxPlayers to 4 on the active GameMode so Listen Server accepts players 3 & 4.
function SessionManager:ensure_game_session_capacity(game_mode)
    local gm = game_mode
    if not Compat.is_valid(gm) then
        gm = Compat.find_first("FPSChessGameModeBase") or Compat.find_first("GameModeBase")
    end
    if not Compat.is_valid(gm) then return false end
    local gs = Compat.get_prop(gm, "GameSession")
    if not Compat.is_valid(gs) then return false end
    local max_p = self:get_target_player_count()
    local cur = Compat.get_prop(gs, "MaxPlayers")
    if type(cur) ~= "number" or cur < max_p then
        Compat.set_prop(gs, "MaxPlayers", max_p)
        Compat.info("Raised AGameSession.MaxPlayers: %s -> %d", tostring(cur), max_p)
    end
    return true
end

--- Determine whether local machine is the authoritative host (listen server / singleplayer / local hot-seat).
function SessionManager:detect_authority(board)
    local gi_name = (self.cfg.overrides and self.cfg.overrides.game_instance_short) or "FPSChessGameInstance_C"
    local gi = Compat.find_first(gi_name)
    local is_local = gi and Compat.get_prop(gi, "isLocal") == true or false
    local is_sp = board and Compat.get_prop(board, "Singleplayer") == true or false
    local is_lm = board and Compat.get_prop(board, "LocalMultiplayer") == true or false

    if is_local or is_sp or is_lm then
        self.is_host = true
        self.is_online = false
        return true, false
    end

    local auth = Compat.has_authority(board)
    self.is_host = auth
    local pcs = Reflection.get_player_states()
    self.is_online = (#pcs > 1) or (not auth)
    return self.is_host, self.is_online
end

function SessionManager:_controller_name(pc, fallback_idx)
    local ps = Compat.get_prop(pc, "PlayerState")
    if Compat.is_valid(ps) then
        local ok, pname = Compat.call(ps, "GetPlayerName")
        if ok and pname then
            local s = Compat.to_string(pname)
            if s ~= "" then return s end
        end
        local pn2 = Compat.to_string(Compat.get_prop(ps, "PlayerNamePrivate"))
        if pn2 ~= "" then return pn2 end
    end
    return "Player " .. tostring(fallback_idx)
end

--- Ensure every connected human APlayerController owns a seat (1..4) and a valid BP_Player_C pawn.
function SessionManager:refresh_players_on_host(newly_joined_pc, board)
    if not self.is_host then return end
    self:ensure_game_session_capacity()

    local pcs = Compat.find_all("PlayerController")
    if #pcs == 0 then return end

    local active_n = self:get_active_seat_count()
    -- Track already assigned controllers (release any seat beyond active_n when switching 4P -> 3P)
    local assigned = {}
    for s = 1, 4 do
        local slot = self.seats[s]
        if s <= active_n and Compat.is_valid(slot.player_controller) then
            local k = Compat.obj_key(slot.player_controller)
            assigned[k] = s
        else
            slot.player_controller = nil
            slot.player_state = nil
            slot.net_key = nil
        end
    end

    local changed = false
    local joined_seat = nil

    for idx, pc in ipairs(pcs) do
        local key = Compat.obj_key(pc)
        if key and not assigned[key] then
            -- Find first unoccupied active seat (preferring seats marked "human", else taking first bot seat)
            local chosen = nil
            for s = 1, active_n do
                if not Compat.is_valid(self.seats[s].player_controller) and self.seats[s].control == "human" then
                    chosen = s
                    break
                end
            end
            if not chosen then
                for s = 1, active_n do
                    if not Compat.is_valid(self.seats[s].player_controller) then
                        chosen = s
                        break
                    end
                end
            end

            if chosen then
                local slot = self.seats[chosen]
                slot.player_controller = pc
                slot.player_state = Compat.get_prop(pc, "PlayerState")
                slot.net_key = key
                slot.control = "human"
                slot.label = self:_controller_name(pc, chosen)
                assigned[key] = chosen
                changed = true

                local ok_loc, is_loc = Compat.call(pc, "IsLocalController")
                if ok_loc and is_loc then
                    self.local_seat = chosen
                end

                -- Ensure controller has a BP_Player_C pawn (vanilla map only spawns for Player 1 & 2)
                self:ensure_player_pawn(pc, chosen, board)

                if newly_joined_pc and Compat.obj_key(newly_joined_pc) == key then
                    joined_seat = chosen
                end
                Compat.info("Assigned %s -> Seat %d (%s)", slot.label, chosen, slot.control)
            else
                Compat.warn("All %d seats already occupied; extra controller #%d remains spectator", active_n, idx)
            end
        elseif key and assigned[key] then
            local s = assigned[key]
            local slot = self.seats[s]
            if not Compat.is_valid(slot.player_pawn) then
                self:ensure_player_pawn(pc, s, board)
            end
        end
    end

    if changed and self.callbacks.on_seats_changed then
        self.callbacks.on_seats_changed(self:export_seat_summary())
    end
    if joined_seat and self.callbacks.on_client_joined then
        self.callbacks.on_client_joined(newly_joined_pc, joined_seat)
    end
end

--- Spawn & possess a BP_Player_C pawn for Seat 3/4 when vanilla GameMode didn't create one.
function SessionManager:ensure_player_pawn(pc, seat_id, board)
    if not Compat.is_valid(pc) then return nil end
    local pawn_short = (self.cfg.overrides and self.cfg.overrides.player_class_short) or "BP_Player_C"
    local cur_pawn = Compat.get_prop(pc, "AcknowledgedPawn")
    if not Compat.is_valid(cur_pawn) then
        local ok_p, gp = Compat.call(pc, "K2_GetPawn")
        if ok_p and Compat.is_valid(gp) then
            cur_pawn = gp
        end
    end

    if Compat.is_valid(cur_pawn) then
        local cname = Compat.get_short_name(Compat.get_class(cur_pawn)) or ""
        if cname == pawn_short or cname:find("BP_Player", 1, true) then
            self.seats[seat_id].player_pawn = cur_pawn
            if Compat.is_valid(board) and not Compat.is_valid(Compat.get_prop(cur_pawn, "chessboard")) then
                Compat.set_prop(cur_pawn, "chessboard", board)
            end
            return cur_pawn
        end
    end

    -- Spawn a fresh BP_Player_C pawn on the host
    local world = Compat.get_world(board or pc)
    local pawn_cls = Reflection.find_class(pawn_short)
    if not Compat.is_valid(world) or not Compat.is_valid(pawn_cls) then
        return nil
    end

    local spawn_loc = { X = 0, Y = 0, Z = 500 }
    local spawn_rot = { Pitch = -50, Yaw = (seat_id - 1) * 90, Roll = 0 }
    local spawned = Compat.spawn_actor(world, pawn_cls, spawn_loc, spawn_rot)
    if Compat.is_valid(spawned) then
        if Compat.is_valid(board) then
            Compat.set_prop(spawned, "chessboard", board)
        end
        Compat.set_prop(spawned, "Player1", (seat_id == 1 or seat_id == 3))
        Compat.call(pc, "Possess", spawned)
        Compat.call(spawned, "CreateHUD")
        self.seats[seat_id].player_pawn = spawned
        Compat.info("Spawned BP_Player_C pawn for Seat %d", seat_id)
        return spawned
    end
    return nil
end

function SessionManager:handle_controller_logout(ctrl)
    local key = Compat.obj_key(ctrl)
    if not key then return end
    for s = 1, 4 do
        local slot = self.seats[s]
        if slot.net_key == key then
            Compat.info("Seat %d (%s) disconnected -> handing control to Bot", s, slot.label)
            slot.player_controller = nil
            slot.player_state = nil
            slot.net_key = nil
            slot.control = "bot"
            slot.label = "Bot " .. s
            if self.callbacks.on_seats_changed then
                self.callbacks.on_seats_changed(self:export_seat_summary())
            end
            break
        end
    end
end

--- Toggle a seat between "human" and "bot" (for menu UI).
function SessionManager:toggle_seat_control(seat_id)
    local slot = self.seats[seat_id]
    if not slot then return end
    if slot.control == "human" then
        slot.control = "bot"
        if not Compat.is_valid(slot.player_controller) then
            slot.label = "Bot " .. seat_id
        end
    else
        slot.control = "human"
        if not Compat.is_valid(slot.player_controller) then
            slot.label = (seat_id == 1) and "Host" or ("Hotseat P" .. seat_id)
        end
    end
    self.cfg.seat_types[seat_id] = slot.control
    if self.callbacks.on_seats_changed then
        self.callbacks.on_seats_changed(self:export_seat_summary())
    end
end

function SessionManager:is_seat_bot(seat_id)
    local slot = self.seats[seat_id]
    return slot ~= nil and slot.control == "bot"
end

function SessionManager:is_hotseat_mode()
    if self.is_online then
        return false
    end
    local humans = 0
    local active_n = self:get_active_seat_count()
    for s = 1, active_n do
        if self.seats[s].control == "human" then
            humans = humans + 1
        end
    end
    return humans > 1
end

--- Find which seat corresponds to a given BP_Player_C pawn (returns active_turn in local hot-seat).
function SessionManager:seat_for_pawn(pawn, active_turn)
    local active_n = self:get_active_seat_count()
    if not self.is_online then
        -- Local single-PC mode: local player controls whichever human seat currently has the turn
        if active_turn and active_turn <= active_n and self.seats[active_turn] and self.seats[active_turn].control == "human" then
            return active_turn
        end
        return self.local_seat
    end

    local key = Compat.obj_key(pawn)
    if key then
        for s = 1, active_n do
            if Compat.is_valid(self.seats[s].player_pawn) and Compat.obj_key(self.seats[s].player_pawn) == key then
                return s
            end
        end
    end
    return self.local_seat
end

function SessionManager:export_seat_summary()
    local summary = {}
    for s = 1, 4 do
        summary[s] = {
            control = self.seats[s].control,
            label = self.seats[s].label,
        }
    end
    return summary
end

function SessionManager:apply_remote_seat_summary(summary)
    if not summary then return end
    local local_pc = Reflection.get_local_player_controller()
    local local_name = local_pc and self:_controller_name(local_pc, 0) or ""
    for s = 1, 4 do
        if summary[s] then
            self.seats[s].control = summary[s].control or self.seats[s].control
            self.seats[s].label = summary[s].label or self.seats[s].label
            if not self.is_host and local_name ~= "" and self.seats[s].label == local_name then
                self.local_seat = s
            end
        end
    end
end

function SessionManager:get_connected_human_count()
    local n = 0
    local active_n = self:get_active_seat_count()
    for s = 1, active_n do
        if Compat.is_valid(self.seats[s].player_controller) then
            n = n + 1
        end
    end
    return math.max(n, 1)
end

return SessionManager
