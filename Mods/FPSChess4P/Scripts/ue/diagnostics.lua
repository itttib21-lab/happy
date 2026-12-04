-- Runtime SDK & state inspector (`4p_diag` console command or `F10` keybind).
-- Helps users diagnose class/material renames in future FPS Chess patches (classic / Ignition).

local Constants = require("core.constants")
local Compat = require("ue.compat")
local Reflection = require("ue.reflection")

local Diagnostics = {}

function Diagnostics.collect_report(state)
    local lines = {}
    local function add(fmt, ...)
        if select("#", ...) > 0 then
            lines[#lines + 1] = string.format(fmt, ...)
        else
            lines[#lines + 1] = tostring(fmt)
        end
    end

    local cfg = state.cfg
    local ov = cfg and cfg.overrides or {}

    add("=== %s v%s Runtime Diagnostics ===", Constants.MOD_NAME, Constants.MOD_VERSION)
    add("UE4SS v4 DelayedActions available: %s", tostring(type(ExecuteInGameThreadWithDelay) == "function"))
    add("EngineTickAvailable: %s | ProcessEventAvailable: %s",
        tostring(rawget(_G, "EngineTickAvailable")), tostring(rawget(_G, "ProcessEventAvailable")))
    add("Config: enabled=%s game_mode=%s combat_mode=%s layout=%s elim=%s",
        tostring(cfg.enabled_by_default), tostring(cfg.game_mode),
        tostring(cfg.combat_mode), tostring(cfg.board_layout),
        tostring(cfg.rules and cfg.rules.elimination_policy))
    add("")

    add("--- Core Objects ---")
    local probe_names = {
        ov.game_instance_short or "FPSChessGameInstance_C",
        "FPSChessGameState_C",
        "FPSChessGameModeBase",
        ov.board_class_short or "BP_ChessBoard_C",
        ov.square_class_short or "BP_Square_C",
        ov.player_class_short or "BP_Player_C",
        ov.piece_class_short or "BP_Piece_C",
        ov.piece_char_class_short or "BP_PieceChar_C",
        ov.chat_log_short or "UMG_ChatLog_C",
        ov.end_screen_short or "EndScreen_C",
        ov.cpu_controller_short or "CPUController_C",
        "PlayerController",
        "HUD",
    }
    for _, short in ipairs(probe_names) do
        local all = Compat.find_all(short)
        local sample_cls = (#all > 0) and (Reflection.get_class_path(Compat.get_class(all[1])) or "?") or "NOT FOUND"
        add("  %-26s : count=%-3d  class=%s", short, #all, sample_cls)
    end
    add("")

    add("--- Piece Subclasses & Learned EPieceTypes ---")
    for _, ptype in ipairs({ "pawn", "rook", "knight", "bishop", "queen", "king" }) do
        local cls = Reflection.find_piece_class(ptype, ov)
        local cpath = Compat.is_valid(cls) and Reflection.get_class_path(cls) or "NOT FOUND"
        local ev = Reflection.get_learned_piece_enum(ptype)
        add("  %-8s : enum=%-4s class=%s", ptype, tostring(ev or "?"), cpath)
    end
    add("Detected material color param: %s", tostring(Reflection._detected_color_param or "none yet"))
    add("")

    add("--- Registered Hooks ---")
    local hpaths = {}
    for path in pairs(Compat._hooks) do
        hpaths[#hpaths + 1] = path
    end
    table.sort(hpaths)
    add("  Total hooks: %d", #hpaths)
    for _, hp in ipairs(hpaths) do
        add("  * %s", hp)
    end
    add("")

    if state.board_bridge and state.board_bridge.frame then
        local f = state.board_bridge.frame
        add("--- Board Frame ---")
        add("  is_built=%s step_x=%.2f step_y=%.2f yaw=%.2f center=(%.1f, %.1f, %.1f)",
            tostring(state.board_bridge.is_built), f.step_x, f.step_y, f.yaw_deg,
            f.center.X, f.center.Y, f.center.Z)
        add("  spawned_wing_squares=%d", #state.board_bridge.spawned_squares)
        add("")
    end

    if state.session_mgr then
        local sm = state.session_mgr
        add("--- Session & Seats ---")
        add("  is_host=%s is_online=%s local_seat=%d", tostring(sm.is_host), tostring(sm.is_online), sm.local_seat)
        for s = 1, 4 do
            local sl = sm.seats[s]
            add("  Seat %d (%-5s): control=%-5s label=%-14s pc=%s pawn=%s",
                s, Constants.SEATS[s].name_en, sl.control, sl.label,
                tostring(Compat.is_valid(sl.player_controller)),
                tostring(Compat.is_valid(sl.player_pawn)))
        end
        add("")
    end

    if state.game then
        local g = state.game
        local pcnt = 0
        for _ in pairs(g.pieces) do pcnt = pcnt + 1 end
        add("--- Active 4P Game State ---")
        add("  mode=%s turn=%d ply=%d pieces=%d game_over=%s",
            g.opts.game_mode, g.turn, g.ply, pcnt, tostring(g.game_over))
        for s = 1, 4 do
            local st = g.seats[s]
            add("  Seat %d: alive=%-5s score=%-3d caps=%-2d duels=%dW/%dL reason=%s",
                s, tostring(st.alive), st.score, st.captures, st.duels_won, st.duels_lost,
                tostring(st.eliminated_reason or "-"))
        end
    else
        add("--- Active 4P Game State: NONE ---")
    end

    return table.concat(lines, "\n") .. "\n"
end

--- Write report to `Mods/FPSChess4P/diagnostic_dump.txt` (or current dir fallback).
function Diagnostics.dump_to_file(state, custom_path)
    local report = Diagnostics.collect_report(state)
    local candidates = {}
    if custom_path then
        candidates[#candidates + 1] = custom_path
    end
    if type(_G.__FPSChess4PModRoot) == "string" and _G.__FPSChess4PModRoot ~= "" then
        candidates[#candidates + 1] = _G.__FPSChess4PModRoot .. "/diagnostic_dump.txt"
    end
    candidates[#candidates + 1] = "ue4ss/Mods/FPSChess4P/diagnostic_dump.txt"
    candidates[#candidates + 1] = "Mods/FPSChess4P/diagnostic_dump.txt"
    candidates[#candidates + 1] = "diagnostic_dump.txt"

    for _, path in ipairs(candidates) do
        local f = io.open(path, "w")
        if f then
            f:write(report)
            f:close()
            Compat.info("Diagnostics dumped to %s", path)
            return path, report
        end
    end
    Compat.info("Diagnostics report (could not open file):\n%s", report)
    return nil, report
end

return Diagnostics
