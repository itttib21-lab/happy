-- FPSChess4P User Configuration
-- You can edit defaults here OR toggle them live in-game via Insert / F8 menu.

local Config = {
    -- Master switch: when true, newly started matches launch in 4-player mode
    enabled_by_default = true,

    -- Game format:
    --   "ffa"       - 4 players Free-for-All (last king standing or highest points, 64 pieces)
    --   "teams_2v2" - 2v2 Teams: White + Red (Alpha) vs Blue + Black (Omega, 64 pieces)
    --   "ffa_3p"    - 3 players Free-for-All: White + Blue + Red (Seat 4 inactive, 48 pieces)
    game_mode = "ffa",

    -- FPS combat format when a piece captures an enemy piece:
    --   "duel_1v1"    - Classic 1v1 duel (attacker vs defender), other 2 players spectate
    --   "hybrid_king" - 1v1 for normal captures; 2v2 (in Teams) or 4-way Royal Rumble (in FFA) when attacking a King
    --   "team_2v2"    - 2v2 team skirmish (falls back to 1v1 if no living ally reinforcement)
    --   "royal_rumble"- All living players enter the arena simultaneously (4-way FFA / 2v2)
    combat_mode = "hybrid_king",

    -- Consequences for reinforcing allies / 3rd parties in 2v2 or Royal Rumble:
    --   "contested_only" - Only the contested capture resolves; helper pieces survive
    --   "permadeath_all" - Any helper piece killed inside the arena is also removed from the board
    arena_casualties = "contested_only",

    -- What happens on a simultaneous double-KO (tie) in FPS combat:
    --   "both_die"      - Both attacker and defender are destroyed
    --   "defender_kept" - Attacker dies, defender holds the square
    --   "rollback"      - Both return to their squares, turn still advances
    tie_rule = "both_die",

    -- Friendly fire inside 2v2 arena combat (false = block ally damage)
    friendly_fire_2v2 = false,

    -- Board layout on the UE4 table:
    --   "fit_table" - (Default) Scale all 160 squares & pieces by 8/14 (~0.571) so the entire 14x14 cross & all armies fit cleanly on the original 8x8 table in camera view
    --   "expand"    - Reuse original 8x8 at center (full size) and spawn 96 wing BP_Square_C outward past table edges
    board_layout = "fit_table",

    -- Chess rules
    rules = {
        -- Like original FPS Chess, Kings can be attacked directly to trigger an FPS duel (no forced check evasion).
        -- Set to true for strict classical chess check legality before launching duels.
        strict_check_rules = false,

        -- Where pawns promote:
        --   "8th_rank" - Standard 4-player chess (7 ranks forward from own back rank)
        --   "far_edge" - Opposite edge of the 14x14 board (13 ranks forward)
        promotion_mode = "8th_rank",

        -- Default auto-promotion piece when instant promotion is active:
        --   "queen" | "rook" | "bishop" | "knight"
        auto_promote_to = "queen",

        -- Allow castling (kingside & queenside) on each seat's back rank
        allow_castling = true,

        -- Allow en passant across axes
        allow_en_passant = true,

        -- What happens to a seat's remaining non-king pieces when that seat is eliminated:
        --   "dead_blockers" - Turned grey/inactive; block movement, give 0 points (standard 4PC)
        --   "remove"        - Removed immediately from the board
        --   "commandeer"    - Seized by the player who delivered the elimination blow!
        elimination_policy = "dead_blockers",

        -- FFA victory condition:
        --   "last_standing" - Last living player wins immediately
        --   "points"        - When 1 player remains (or ply cap hits), highest score wins
        ffa_win_condition = "last_standing",

        -- Maximum half-moves (plies) before adjudicating by points (0 = unlimited)
        max_plies = 400,
    },

    -- Use B-Side (shiny) piece classes by default if available
    use_bside_pieces = false,

    -- Seat control defaults for Local / Hot-Seat or unfilled Online slots:
    --   "human" - Controlled by a connected player (or local hot-seat camera)
    --   "bot"   - Controlled by built-in 4-player chess AI (+ FPS CPUController in duels)
    seat_types = {
        [1] = "human", -- Seat 1: White (South, Team Alpha)
        [2] = "bot",   -- Seat 2: Blue  (West,  Team Omega)
        [3] = "bot",   -- Seat 3: Red   (North, Team Alpha)
        [4] = "bot",   -- Seat 4: Black (East,  Team Omega)
    },

    -- Local hot-seat: auto-rotate the single local player camera to face the active human seat
    hotseat_auto_rotate_camera = true,

    -- Bot thinking delay in milliseconds (makes bot turns easy to follow visually)
    bot_move_delay_ms = 900,

    -- Bot difficulty: "casual" | "sharp"
    bot_difficulty = "sharp",

    -- Online / LAN session settings
    network = {
        max_players = 4,
        -- Automatically patch PublicConnections to 4 on HostGame / CreateAdvancedSession
        patch_session_slots = true,
        -- Tag room name with "[4P] " when hosting in 4-player mode
        tag_room_name = true,
        -- Bypass vanilla 2-player CheckFull in JoinGame when joining a 4P room
        bypass_join_check_full = true,
        -- Suppress internal [4P:...] protocol lines inside UMG_ChatLog_C
        hide_protocol_chat = true,
        -- Periodic state resync interval on host (ms); 0 disables periodic resync
        resync_interval_ms = 12000,
    },

    -- Camera framing around the 14x14 cross board (relative to original PlayerOnePos distance)
    camera = {
        -- Multiplier on distance from board center (1.45 gives comfortable view of all 4 wings)
        distance_scale = 1.45,
        -- Extra height multiplier above table
        height_scale = 1.38,
        -- Camera pitch angle in degrees (negative looks downward)
        pitch_deg = -52.0,
        -- Elevated spectator camera distance & height multiplier during 1v1 duels
        spectator_distance_scale = 1.35,
        spectator_height_offset = 650.0,
    },

    -- Custom visual RGBA tints (0.0 .. 1.0) applied via Dynamic Material Instances
    seat_colors = {
        [1] = { R = 0.94, G = 0.93, B = 0.89, A = 1.0 }, -- White (Ivory)
        [2] = { R = 0.16, G = 0.48, B = 0.92, A = 1.0 }, -- Blue  (Cobalt)
        [3] = { R = 0.86, G = 0.19, B = 0.22, A = 1.0 }, -- Red   (Crimson)
        [4] = { R = 0.14, G = 0.14, B = 0.17, A = 1.0 }, -- Black (Obsidian)
    },
    dead_piece_color = { R = 0.42, G = 0.42, B = 0.45, A = 1.0 },
    wing_light_color = { R = 0.86, G = 0.82, B = 0.74, A = 1.0 },
    wing_dark_color  = { R = 0.24, G = 0.22, B = 0.20, A = 1.0 },

    -- HUD & Overlay
    hud = {
        enabled = true,
        show_minimap = true,
        -- "en" (safe ASCII for all UE4 fonts) or "ru" (uses /Engine/EngineFonts/Roboto with Cyrillic)
        language = "en",
        -- UI scale multiplier
        scale = 1.0,
        -- Toast notification duration (seconds)
        toast_duration_sec = 4.5,
    },

    -- Keybind names (mapped to UE4SS `Key.<NAME>` table; common aliases like INSERT/UP are also accepted)
    keys = {
        toggle_menu       = "INS",
        toggle_menu_alt   = "F8",
        menu_up           = "UP_ARROW",
        menu_down         = "DOWN_ARROW",
        menu_left         = "LEFT_ARROW",
        menu_right        = "RIGHT_ARROW",
        menu_confirm      = "RETURN",
        toggle_minimap    = "M",
        cycle_spectator   = "TAB",
        resign_seat       = "F6",
        quick_resolve_fps = "F7", -- Auto-resolve active local hot-seat duel (useful for 1-keyboard testing)
        rebuild_board     = "F9", -- Manually trigger 4P 14x14 setup on active board
        dump_diagnostics  = "F10",
    },

    -- Debug logging verbosity (prints to UE4SS.log / debug console)
    debug_log = true,

    -- Reflection overrides (only edit if a future FPS Chess patch renames classes or material parameters)
    overrides = {
        board_class_short = "BP_ChessBoard_C",
        square_class_short = "BP_Square_C",
        player_class_short = "BP_Player_C",
        piece_class_short = "BP_Piece_C",
        piece_char_class_short = "BP_PieceChar_C",
        game_instance_short = "FPSChessGameInstance_C",
        chat_log_short = "UMG_ChatLog_C",
        end_screen_short = "EndScreen_C",
        cpu_controller_short = "CPUController_C",
        material_color_params = {
            "BaseColor",
            "Base Color",
            "Color",
            "Tint",
            "DiffuseColor",
            "Albedo",
            "AlbedoColor",
            "PrimaryColor",
            "PieceColor",
            "EmissiveColor",
        },
        piece_class_names = {
            pawn   = "BP_Pawn_C",
            rook   = "BP_Rook_C",
            knight = "BP_Knight_C",
            bishop = "BP_Bishop_C",
            queen  = "BP_Queen_C",
            king   = "BP_King_C",
        },
        piece_char_class_names = {
            classic = {
                pawn   = "BP_PawnChar_C",
                rook   = "BP_RookChar_C",
                knight = "BP_KnightChar_C",
                bishop = "BP_BishopChar_C",
                queen  = "BP_QueenChar_C",
                king   = "BP_KingChar_C",
            },
            bside = {
                pawn   = "BP_BSidePawnChar_C",
                rook   = "BP_BSideRookChar_C",
                knight = "BP_BSideKnightChar_C",
                bishop = "BP_BSideBishopChar_C",
                queen  = "BP_BSideQueenChar_C",
                king   = "BP_BSideKingChar_C",
            },
        },
    },
}

return Config
