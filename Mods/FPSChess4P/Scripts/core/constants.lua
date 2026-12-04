-- Core immutable constants for FPSChess4P

local Constants = {}

Constants.MOD_NAME = "FPSChess4P"
Constants.MOD_VERSION = "1.1.0"
Constants.PROTOCOL_VERSION = 1
Constants.PROTOCOL_PREFIX = "[4P:"

-- Board dimensions (14x14 minus four 3x3 corners = 160 playable squares)
Constants.BOARD_SIZE = 14
Constants.CORNER_CUT = 3
Constants.PLAYABLE_SQUARES = 160
Constants.CENTER_OFFSET = 3 -- Original 8x8 maps onto cols/rows 3..10 (0-indexed)

-- Clockwise seat ordering (1 -> 2 -> 3 -> 4 -> 1)
-- In 2v2 Teams, allies sit directly opposite each other:
--   Team 1 (Alpha): Seat 1 (White, South) + Seat 3 (Red, North)
--   Team 2 (Omega): Seat 2 (Blue,  West)  + Seat 4 (Black, East)
Constants.SEATS = {
    [1] = {
        id = 1,
        key = "white",
        name_en = "White",
        name_ru = "Белые",
        short = "W",
        side = "south",
        team = 1,
        yaw_deg = 0,
        forward = { x = 0, y = 1 },   -- South -> North (+Y)
        right   = { x = 1, y = 0 },   -- West  -> East  (+X)
        is_vanilla_black = false,
        default_color = { R = 0.94, G = 0.93, B = 0.89, A = 1.0 },
        hud_color     = { R = 0.96, G = 0.96, B = 0.94, A = 1.0 },
    },
    [2] = {
        id = 2,
        key = "blue",
        name_en = "Blue",
        name_ru = "Синие",
        short = "U",
        side = "west",
        team = 2,
        yaw_deg = 90,
        forward = { x = 1, y = 0 },   -- West  -> East  (+X)
        right   = { x = 0, y = -1 },  -- North -> South (-Y)
        is_vanilla_black = true,
        default_color = { R = 0.16, G = 0.48, B = 0.92, A = 1.0 },
        hud_color     = { R = 0.30, G = 0.64, B = 1.00, A = 1.0 },
    },
    [3] = {
        id = 3,
        key = "red",
        name_en = "Red",
        name_ru = "Красные",
        short = "R",
        side = "north",
        team = 1,
        yaw_deg = 180,
        forward = { x = 0, y = -1 },  -- North -> South (-Y)
        right   = { x = -1, y = 0 },  -- East  -> West  (-X)
        is_vanilla_black = false,
        default_color = { R = 0.86, G = 0.19, B = 0.22, A = 1.0 },
        hud_color     = { R = 1.00, G = 0.34, B = 0.34, A = 1.0 },
    },
    [4] = {
        id = 4,
        key = "black",
        name_en = "Black",
        name_ru = "Чёрные",
        short = "B",
        side = "east",
        team = 2,
        yaw_deg = 270,
        forward = { x = -1, y = 0 },  -- East  -> West  (-X)
        right   = { x = 0, y = 1 },   -- South -> North (+Y)
        is_vanilla_black = true,
        default_color = { R = 0.14, G = 0.14, B = 0.17, A = 1.0 },
        hud_color     = { R = 0.58, G = 0.58, B = 0.64, A = 1.0 },
    },
}

Constants.TEAMS = {
    [1] = {
        id = 1,
        key = "alpha",
        name_en = "Team Alpha (White & Red)",
        name_ru = "Команда Альфа (Белые и Красные)",
        short_en = "ALPHA",
        short_ru = "АЛЬФА",
        seats = { 1, 3 },
        color = { R = 0.96, G = 0.65, B = 0.38, A = 1.0 },
    },
    [2] = {
        id = 2,
        key = "omega",
        name_en = "Team Omega (Blue & Black)",
        name_ru = "Команда Омега (Синие и Чёрные)",
        short_en = "OMEGA",
        short_ru = "ОМЕГА",
        seats = { 2, 4 },
        color = { R = 0.32, G = 0.62, B = 0.98, A = 1.0 },
    },
}

Constants.PIECE_TYPES = {
    PAWN   = "pawn",
    ROOK   = "rook",
    KNIGHT = "knight",
    BISHOP = "bishop",
    QUEEN  = "queen",
    KING   = "king",
}

Constants.PIECE_CODES = {
    pawn   = "P",
    rook   = "R",
    knight = "N",
    bishop = "B",
    queen  = "Q",
    king   = "K",
}

Constants.CODE_TO_PIECE = {
    P = "pawn",
    R = "rook",
    N = "knight",
    B = "bishop",
    Q = "queen",
    K = "king",
}

-- Standard 4-player chess capture point values
Constants.PIECE_POINTS = {
    pawn   = 1,
    knight = 3,
    bishop = 5, -- Bishops cover huge diagonals on 14x14 (matches Chess.com 4PC standard!)
    rook   = 5,
    queen  = 9,
    king   = 20, -- Elimination bonus when killing an enemy King
}

Constants.PROMOTED_QUEEN_POINTS = 1 -- Standard 4PC anti-farming score value
Constants.RUMBLE_BOUNTY_POINTS = 3  -- Bonus points when a 3rd party wins a Royal Rumble

-- Approximate FPS duel power ratings (used only when two AI bots auto-resolve combat)
Constants.FPS_COMBAT_POWER = {
    pawn   = 1.0,
    bishop = 1.25,
    knight = 1.35,
    rook   = 1.45,
    king   = 1.55,
    queen  = 1.75,
}

-- Valid enum lists for UI cycling
Constants.GAME_MODES = { "ffa", "teams_2v2", "ffa_3p" }
Constants.COMBAT_MODES = { "duel_1v1", "hybrid_king", "team_2v2", "royal_rumble" }
Constants.BOARD_LAYOUTS = { "expand", "fit_table" }
Constants.ELIMINATION_POLICIES = { "dead_blockers", "remove", "commandeer" }
Constants.TIE_RULES = { "both_die", "defender_kept", "rollback" }
Constants.CASUALTY_MODES = { "contested_only", "permadeath_all" }
Constants.SEAT_CONTROL_TYPES = { "human", "bot" }

--- Return the number of participating seats for a given `game_mode` (3 for ffa_3p, 4 otherwise).
function Constants.active_seat_count(game_mode)
    return (game_mode == "ffa_3p") and 3 or 4
end

--- Return true if `seat_id` (1..4) participates in `game_mode`.
function Constants.is_seat_active(game_mode, seat_id)
    return type(seat_id) == "number" and seat_id >= 1 and seat_id <= Constants.active_seat_count(game_mode)
end

return Constants
