-- Lightweight heuristic AI for bot-occupied seats in 4-player FPS Chess (FFA & 2v2).

local Constants = require("core.constants")
local Geometry = require("core.board_geometry")

local BotAI = {}

local PIECE_VAL = {
    pawn   = 100,
    knight = 320,
    bishop = 460,
    rook   = 520,
    queen  = 920,
    king   = 2500,
}

--- Score a single legal move for `seat_id`.
local function evaluate_move(game, move, rng_fn)
    local score = 0
    local piece = game:get_piece_by_id(move.piece_id)
    local target = move.target_id and game:get_piece_by_id(move.target_id) or nil

    -- 1. Live capture value (weighted by FPS duel odds!)
    if target and not target.dead then
        local tval = PIECE_VAL[target.type] or 100
        local aval = PIECE_VAL[piece.type] or 100
        local apow = Constants.FPS_COMBAT_POWER[piece.type] or 1.0
        local dpow = Constants.FPS_COMBAT_POWER[target.type] or 1.0
        local win_prob = apow / (apow + dpow)
        -- Expected material swing in FPS Chess
        score = score + (tval * win_prob) - (aval * (1.0 - win_prob) * 0.55)
        if target.type == "king" then
            score = score + 800 -- always tempted by a king duel!
        end
    elseif target and target.dead then
        score = score + 12 -- clearing dead blockers is slightly helpful
    end

    -- 2. Promotion bonus
    if move.is_promotion then
        score = score + 650
    end

    -- 3. Castling safety bonus
    if move.castling then
        score = score + 110
    end

    -- 4. Center control (board center is 6.5, 6.5)
    local d_from = math.abs(move.from_x - 6.5) + math.abs(move.from_y - 6.5)
    local d_to   = math.abs(move.to_x   - 6.5) + math.abs(move.to_y   - 6.5)
    if piece.type ~= "king" then
        score = score + (d_from - d_to) * 14
    else
        -- Keep the king somewhat tucked back unless capturing
        score = score + (d_to - d_from) * 18
    end

    -- 5. Pawn advancement toward promotion rank
    if piece.type == "pawn" then
        local r_from = Geometry.rank_distance_for_seat(piece.move_seat, move.from_x, move.from_y)
        local r_to   = Geometry.rank_distance_for_seat(piece.move_seat, move.to_x, move.to_y)
        score = score + (r_to - r_from) * 18 + r_to * 4
    end

    -- 6. Mild penalty for walking a valuable piece into an enemy-attacked square
    if piece.type ~= "pawn" and game:is_square_attacked_by_enemies(move.to_x, move.to_y, piece.seat) then
        score = score - (PIECE_VAL[piece.type] or 100) * 0.22
    end

    -- 7. Small random jitter to keep games lively and varied
    score = score + (rng_fn() * 26.0 - 13.0)
    return score
end

--- Choose a move for `seat_id`.
-- `difficulty`: "casual" (mostly random, prefers obvious captures) | "sharp" (full heuristic)
function BotAI.choose_move(game, seat_id, difficulty, rng_fn)
    rng_fn = rng_fn or math.random
    difficulty = difficulty or "sharp"

    local moves = game:get_all_legal_moves(seat_id)
    if #moves == 0 then
        return nil
    end

    if difficulty == "casual" then
        -- 45% chance to pick a random capture if available, otherwise random legal move
        local captures = {}
        for _, m in ipairs(moves) do
            if m.is_capture then
                captures[#captures + 1] = m
            end
        end
        if #captures > 0 and rng_fn() < 0.45 then
            return captures[math.floor(rng_fn() * #captures) + 1]
        end
        return moves[math.floor(rng_fn() * #moves) + 1]
    end

    local best_move = moves[1]
    local best_score = -math.huge
    for _, m in ipairs(moves) do
        local sc = evaluate_move(game, m, rng_fn)
        if sc > best_score then
            best_score = sc
            best_move = m
        end
    end
    return best_move
end

return BotAI
