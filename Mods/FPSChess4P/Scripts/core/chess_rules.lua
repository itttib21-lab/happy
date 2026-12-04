-- Pure 4-player chess rules engine (14x14 cross board, FFA & 2v2 Teams)
-- Zero Unreal Engine dependencies so it can be run and unit-tested directly under Lua 5.4.

local Constants = require("core.constants")
local Geometry = require("core.board_geometry")

local ChessRules = {}
ChessRules.__index = ChessRules

local BACK_RANK = {
    "rook", "knight", "bishop", "queen", "king", "bishop", "knight", "rook"
}

local ROOK_DIRS = { { 1, 0 }, { -1, 0 }, { 0, 1 }, { 0, -1 } }
local BISHOP_DIRS = { { 1, 1 }, { 1, -1 }, { -1, 1 }, { -1, -1 } }
local QUEEN_DIRS = {
    { 1, 0 }, { -1, 0 }, { 0, 1 }, { 0, -1 },
    { 1, 1 }, { 1, -1 }, { -1, 1 }, { -1, -1 },
}
local KNIGHT_OFFSETS = {
    { 1, 2 }, { 2, 1 }, { 2, -1 }, { 1, -2 },
    { -1, -2 }, { -2, -1 }, { -2, 1 }, { -1, 2 },
}

local function copy_options(opts)
    opts = opts or {}
    return {
        game_mode          = opts.game_mode or "ffa",
        strict_check_rules = (opts.strict_check_rules == true),
        promotion_mode     = opts.promotion_mode or "8th_rank",
        auto_promote_to    = opts.auto_promote_to or "queen",
        allow_castling     = (opts.allow_castling ~= false),
        allow_en_passant   = (opts.allow_en_passant ~= false),
        elimination_policy = opts.elimination_policy or "dead_blockers",
        ffa_win_condition  = opts.ffa_win_condition or "last_standing",
        max_plies          = opts.max_plies or 400,
        use_bside_pieces   = (opts.use_bside_pieces == true),
    }
end

--- Create a new 4-player chess game state.
-- Pass `opts.empty = true` to start with a blank board (useful in tests).
function ChessRules.new(opts)
    local self = setmetatable({}, ChessRules)
    self.opts = copy_options(opts)
    self.grid = {}          -- square_key -> piece table
    self.pieces = {}        -- piece.id -> piece table
    self.next_piece_id = 1
    self.turn = 1           -- Active seat (1..4)
    self.ply = 0
    self.en_passant = {}    -- list of { x, y, pawn_id, owner_seat, created_by_seat }
    self.seats = {}
    local active_n = Constants.active_seat_count(self.opts.game_mode)
    for s = 1, 4 do
        local is_active = (s <= active_n)
        self.seats[s] = {
            id = s,
            active = is_active,
            alive = is_active,
            eliminated_reason = is_active and nil or "inactive",
            eliminated_order = 0,
            score = 0,
            captures = 0,
            duels_won = 0,
            duels_lost = 0,
            team = Constants.SEATS[s].team,
        }
    end
    self.elimination_counter = 0
    self.game_over = false
    self.winner_type = nil  -- "seat" | "team" | "tie"
    self.winner_ids = {}    -- list of winning seat ids (or { team_id } when winner_type=="team")
    self.winner_team = nil
    self.end_reason = nil
    self.history = {}

    if not (opts and opts.empty) then
        self:setup_standard_position()
    end
    return self
end

function ChessRules:add_piece(piece_type, seat_id, x, y, extra)
    assert(Geometry.is_valid_square(x, y), string.format("Invalid square (%s, %s)", tostring(x), tostring(y)))
    local key = Geometry.square_key(x, y)
    assert(self.grid[key] == nil, string.format("Square (%d, %d) already occupied", x, y))

    extra = extra or {}
    local id = extra.id or self.next_piece_id
    if id >= self.next_piece_id then
        self.next_piece_id = id + 1
    end

    local piece = {
        id = id,
        type = piece_type,
        seat = seat_id,
        move_seat = extra.move_seat or seat_id, -- preserves pawn march axis if commandeered
        x = x,
        y = y,
        has_moved = (extra.has_moved == true),
        promoted = (extra.promoted == true),
        dead = (extra.dead == true),
        bside = (extra.bside ~= nil) and extra.bside or self.opts.use_bside_pieces,
        actor = extra.actor, -- optional runtime UE4 actor ref (ignored in serialization)
    }
    self.pieces[id] = piece
    self.grid[key] = piece
    return piece
end

function ChessRules:remove_piece(piece)
    if not piece then return end
    local key = Geometry.square_key(piece.x, piece.y)
    if self.grid[key] == piece then
        self.grid[key] = nil
    end
    self.pieces[piece.id] = nil
    -- Remove any en passant target referencing this piece
    for i = #self.en_passant, 1, -1 do
        if self.en_passant[i].pawn_id == piece.id then
            table.remove(self.en_passant, i)
        end
    end
end

function ChessRules:get_piece_at(x, y)
    if not Geometry.is_valid_square(x, y) then
        return nil
    end
    return self.grid[Geometry.square_key(x, y)]
end

function ChessRules:get_piece_by_id(id)
    return self.pieces[id]
end

--- Return number of participating seats (3 in `ffa_3p`, 4 in `ffa` / `teams_2v2`).
function ChessRules:get_active_seat_count()
    return Constants.active_seat_count(self.opts.game_mode)
end

--- Return true when `seat_id` is an active seat in this match format.
function ChessRules:is_seat_active(seat_id)
    local st = self.seats[seat_id]
    return st ~= nil and st.active ~= false
end

--- Place standard 16-piece armies (64 pieces for 4P, 48 pieces for 3P) with 90-deg CW rotational symmetry.
function ChessRules:setup_standard_position()
    self.grid = {}
    self.pieces = {}
    self.next_piece_id = 1
    self.en_passant = {}
    self.turn = 1
    self.ply = 0
    self.game_over = false
    self.winner_type = nil
    self.winner_ids = {}
    self.winner_team = nil
    self.end_reason = nil
    self.elimination_counter = 0
    self.history = {}

    local active_n = self:get_active_seat_count()
    for s = 1, 4 do
        local is_active = (s <= active_n)
        self.seats[s].active = is_active
        self.seats[s].alive = is_active
        self.seats[s].eliminated_reason = is_active and nil or "inactive"
        self.seats[s].eliminated_order = 0
        self.seats[s].score = 0
        self.seats[s].captures = 0
        self.seats[s].duels_won = 0
        self.seats[s].duels_lost = 0

        if is_active then
            for file_idx = 0, 7 do
                local bx, by = Geometry.seat_local_to_global(s, file_idx, 0)
                self:add_piece(BACK_RANK[file_idx + 1], s, bx, by)

                local px, py = Geometry.seat_local_to_global(s, file_idx, 1)
                self:add_piece("pawn", s, px, py)
            end
        end
    end
end

function ChessRules:are_allies(seat_a, seat_b)
    if seat_a == seat_b then
        return true
    end
    if self.opts.game_mode == "teams_2v2" then
        return Constants.SEATS[seat_a].team == Constants.SEATS[seat_b].team
    end
    return false
end

function ChessRules:is_enemy_piece(seat_id, piece)
    if not piece then return false end
    if piece.dead then return false end
    return not self:are_allies(seat_id, piece.seat)
end

function ChessRules:can_land_on(seat_id, target_piece)
    if not target_piece then
        return true, false, false -- can_land, is_live_capture, is_dead_capture
    end
    if target_piece.dead then
        return true, false, true -- dead blockers can be swept off without a duel (0 pts)
    end
    if self:are_allies(seat_id, target_piece.seat) then
        return false, false, false
    end
    return true, true, false
end

function ChessRules:get_team_score(team_id)
    local total = 0
    for _, s in ipairs(Constants.TEAMS[team_id].seats) do
        total = total + self.seats[s].score
    end
    return total
end

function ChessRules:get_alive_seats()
    local list = {}
    for s = 1, 4 do
        if self.seats[s].alive then
            list[#list + 1] = s
        end
    end
    return list
end

function ChessRules:get_ally_seat(seat_id)
    if self.opts.game_mode ~= "teams_2v2" then
        return nil
    end
    local team_id = Constants.SEATS[seat_id].team
    for _, s in ipairs(Constants.TEAMS[team_id].seats) do
        if s ~= seat_id then
            return s
        end
    end
    return nil
end

function ChessRules:count_kings(seat_id)
    local count = 0
    for _, p in pairs(self.pieces) do
        if p.seat == seat_id and not p.dead and p.type == "king" then
            count = count + 1
        end
    end
    return count
end

function ChessRules:find_kings(seat_id)
    local kings = {}
    for _, p in pairs(self.pieces) do
        if p.seat == seat_id and not p.dead and p.type == "king" then
            kings[#kings + 1] = p
        end
    end
    return kings
end

function ChessRules:get_promotion_rank_distance()
    if self.opts.promotion_mode == "far_edge" then
        return Constants.BOARD_SIZE - 1 -- 13
    end
    return 7 -- Standard 4PC 8th rank (0-indexed distance 7 from own back rank)
end

function ChessRules:should_promote(piece, dest_x, dest_y)
    if piece.type ~= "pawn" or piece.dead then
        return false
    end
    local dist = Geometry.rank_distance_for_seat(piece.move_seat, dest_x, dest_y)
    return dist >= self:get_promotion_rank_distance()
end

function ChessRules:capture_points_for(piece)
    if not piece or piece.dead then
        return 0
    end
    if piece.promoted and piece.type == "queen" then
        return Constants.PROMOTED_QUEEN_POINTS
    end
    return Constants.PIECE_POINTS[piece.type] or 0
end

--- Check if square (tx, ty) is attacked by any living piece hostile to `defender_seat`.
function ChessRules:is_square_attacked_by_enemies(tx, ty, defender_seat)
    -- 1. Knights
    for _, off in ipairs(KNIGHT_OFFSETS) do
        local p = self:get_piece_at(tx + off[1], ty + off[2])
        if p and not p.dead and p.type == "knight" and not self:are_allies(defender_seat, p.seat) then
            return true
        end
    end

    -- 2. Kings (adjacent 8 squares)
    for _, d in ipairs(QUEEN_DIRS) do
        local p = self:get_piece_at(tx + d[1], ty + d[2])
        if p and not p.dead and p.type == "king" and not self:are_allies(defender_seat, p.seat) then
            return true
        end
    end

    -- 3. Orthogonal sliders (rook, queen)
    for _, d in ipairs(ROOK_DIRS) do
        local cx, cy = tx + d[1], ty + d[2]
        while Geometry.is_valid_square(cx, cy) do
            local p = self.grid[Geometry.square_key(cx, cy)]
            if p then
                if not p.dead and (p.type == "rook" or p.type == "queen") and not self:are_allies(defender_seat, p.seat) then
                    return true
                end
                break
            end
            cx = cx + d[1]
            cy = cy + d[2]
        end
    end

    -- 4. Diagonal sliders (bishop, queen)
    for _, d in ipairs(BISHOP_DIRS) do
        local cx, cy = tx + d[1], ty + d[2]
        while Geometry.is_valid_square(cx, cy) do
            local p = self.grid[Geometry.square_key(cx, cy)]
            if p then
                if not p.dead and (p.type == "bishop" or p.type == "queen") and not self:are_allies(defender_seat, p.seat) then
                    return true
                end
                break
            end
            cx = cx + d[1]
            cy = cy + d[2]
        end
    end

    -- 5. Pawns (check the 4 diagonals around (tx, ty) and see if a pawn there captures onto (tx, ty))
    for _, d in ipairs(BISHOP_DIRS) do
        local px, py = tx + d[1], ty + d[2]
        local p = self:get_piece_at(px, py)
        if p and not p.dead and p.type == "pawn" and not self:are_allies(defender_seat, p.seat) then
            local seat_info = Constants.SEATS[p.move_seat]
            local fx, fy = seat_info.forward.x, seat_info.forward.y
            local rx, ry = seat_info.right.x, seat_info.right.y
            if (px + fx + rx == tx and py + fy + ry == ty)
                or (px + fx - rx == tx and py + fy - ry == ty) then
                return true
            end
        end
    end

    return false
end

function ChessRules:is_in_check(seat_id)
    local kings = self:find_kings(seat_id)
    for _, k in ipairs(kings) do
        if self:is_square_attacked_by_enemies(k.x, k.y, seat_id) then
            return true
        end
    end
    return false
end

function ChessRules:_find_en_passant(x, y, attacker_seat)
    if not self.opts.allow_en_passant then
        return nil
    end
    for _, ep in ipairs(self.en_passant) do
        if ep.x == x and ep.y == y and not self:are_allies(attacker_seat, ep.owner_seat) then
            local target_pawn = self.pieces[ep.pawn_id]
            if target_pawn and not target_pawn.dead then
                return ep, target_pawn
            end
        end
    end
    return nil
end

--- Generate pseudo-legal moves for a piece (before optional strict-check filtering).
function ChessRules:get_pseudo_moves(piece)
    local moves = {}
    if not piece or piece.dead then
        return moves
    end
    if not self.seats[piece.seat].alive then
        return moves
    end

    local x, y = piece.x, piece.y
    local seat_id = piece.seat

    local function push(tx, ty, target, flags)
        flags = flags or {}
        local m = {
            piece_id = piece.id,
            seat = seat_id,
            from_x = x,
            from_y = y,
            to_x = tx,
            to_y = ty,
            target_id = target and target.id or nil,
            is_capture = (target ~= nil and not target.dead),
            is_dead_capture = (target ~= nil and target.dead == true),
            is_double_step = (flags.double_step == true),
            is_en_passant = (flags.en_passant == true),
            ep_mid_x = flags.ep_mid_x,
            ep_mid_y = flags.ep_mid_y,
            castling = flags.castling, -- nil | "kingside" | "queenside"
            rook_id = flags.rook_id,
            rook_to_x = flags.rook_to_x,
            rook_to_y = flags.rook_to_y,
            is_promotion = self:should_promote(piece, tx, ty),
        }
        moves[#moves + 1] = m
    end

    if piece.type == "pawn" then
        local sinfo = Constants.SEATS[piece.move_seat]
        local fx, fy = sinfo.forward.x, sinfo.forward.y
        local rx, ry = sinfo.right.x, sinfo.right.y

        -- 1-step forward (must be empty)
        local f1x, f1y = x + fx, y + fy
        if Geometry.is_valid_square(f1x, f1y) and not self:get_piece_at(f1x, f1y) then
            push(f1x, f1y, nil)
            -- 2-step forward from unmoved starting square
            if not piece.has_moved then
                local f2x, f2y = x + fx * 2, y + fy * 2
                if Geometry.is_valid_square(f2x, f2y) and not self:get_piece_at(f2x, f2y) then
                    push(f2x, f2y, nil, { double_step = true, ep_mid_x = f1x, ep_mid_y = f1y })
                end
            end
        end

        -- Diagonal captures & en passant
        for _, side in ipairs({ -1, 1 }) do
            local cx, cy = x + fx + rx * side, y + fy + ry * side
            if Geometry.is_valid_square(cx, cy) then
                local occ = self:get_piece_at(cx, cy)
                if occ then
                    if occ.dead or not self:are_allies(seat_id, occ.seat) then
                        push(cx, cy, occ)
                    end
                else
                    local ep, ep_pawn = self:_find_en_passant(cx, cy, seat_id)
                    if ep and ep_pawn then
                        push(cx, cy, ep_pawn, { en_passant = true })
                    end
                end
            end
        end
    elseif piece.type == "knight" then
        for _, off in ipairs(KNIGHT_OFFSETS) do
            local tx, ty = x + off[1], y + off[2]
            if Geometry.is_valid_square(tx, ty) then
                local occ = self:get_piece_at(tx, ty)
                local ok = self:can_land_on(seat_id, occ)
                if ok then
                    push(tx, ty, occ)
                end
            end
        end
    elseif piece.type == "rook" or piece.type == "bishop" or piece.type == "queen" then
        local dirs = (piece.type == "rook") and ROOK_DIRS
            or (piece.type == "bishop") and BISHOP_DIRS
            or QUEEN_DIRS
        for _, d in ipairs(dirs) do
            local cx, cy = x + d[1], y + d[2]
            while Geometry.is_valid_square(cx, cy) do
                local occ = self.grid[Geometry.square_key(cx, cy)]
                if not occ then
                    push(cx, cy, nil)
                else
                    local ok = self:can_land_on(seat_id, occ)
                    if ok then
                        push(cx, cy, occ)
                    end
                    break
                end
                cx = cx + d[1]
                cy = cy + d[2]
            end
        end
    elseif piece.type == "king" then
        for _, d in ipairs(QUEEN_DIRS) do
            local tx, ty = x + d[1], y + d[2]
            if Geometry.is_valid_square(tx, ty) then
                local occ = self:get_piece_at(tx, ty)
                local ok = self:can_land_on(seat_id, occ)
                if ok then
                    push(tx, ty, occ)
                end
            end
        end

        -- Castling along the seat's own right axis
        if self.opts.allow_castling and not piece.has_moved then
            local sinfo = Constants.SEATS[seat_id]
            local rx, ry = sinfo.right.x, sinfo.right.y
            local king_home_x, king_home_y = Geometry.seat_local_to_global(seat_id, 4, 0)
            if x == king_home_x and y == king_home_y then
                -- Kingside (+3 along right: file 4 -> rook at file 7)
                local kr_x, kr_y = x + rx * 3, y + ry * 3
                local krook = self:get_piece_at(kr_x, kr_y)
                if krook and not krook.dead and krook.type == "rook" and krook.seat == seat_id and not krook.has_moved then
                    local s1x, s1y = x + rx, y + ry
                    local s2x, s2y = x + rx * 2, y + ry * 2
                    if not self:get_piece_at(s1x, s1y) and not self:get_piece_at(s2x, s2y) then
                        local safe = true
                        if self.opts.strict_check_rules then
                            safe = not self:is_square_attacked_by_enemies(x, y, seat_id)
                                and not self:is_square_attacked_by_enemies(s1x, s1y, seat_id)
                                and not self:is_square_attacked_by_enemies(s2x, s2y, seat_id)
                        end
                        if safe then
                            push(s2x, s2y, nil, {
                                castling = "kingside",
                                rook_id = krook.id,
                                rook_to_x = s1x,
                                rook_to_y = s1y,
                            })
                        end
                    end
                end

                -- Queenside (-4 along right: file 4 -> rook at file 0)
                local qr_x, qr_y = x - rx * 4, y - ry * 4
                local qrook = self:get_piece_at(qr_x, qr_y)
                if qrook and not qrook.dead and qrook.type == "rook" and qrook.seat == seat_id and not qrook.has_moved then
                    local s1x, s1y = x - rx, y - ry
                    local s2x, s2y = x - rx * 2, y - ry * 2
                    local s3x, s3y = x - rx * 3, y - ry * 3
                    if not self:get_piece_at(s1x, s1y) and not self:get_piece_at(s2x, s2y) and not self:get_piece_at(s3x, s3y) then
                        local safe = true
                        if self.opts.strict_check_rules then
                            safe = not self:is_square_attacked_by_enemies(x, y, seat_id)
                                and not self:is_square_attacked_by_enemies(s1x, s1y, seat_id)
                                and not self:is_square_attacked_by_enemies(s2x, s2y, seat_id)
                        end
                        if safe then
                            push(s2x, s2y, nil, {
                                castling = "queenside",
                                rook_id = qrook.id,
                                rook_to_x = s1x,
                                rook_to_y = s1y,
                            })
                        end
                    end
                end
            end
        end
    end

    return moves
end

--- Temporarily simulate a move to test king safety when strict_check_rules == true.
function ChessRules:_leaves_king_in_check(move)
    local piece = self.pieces[move.piece_id]
    local target = move.target_id and self.pieces[move.target_id] or nil
    local rook = move.rook_id and self.pieces[move.rook_id] or nil

    local orig_x, orig_y = piece.x, piece.y
    local from_key = Geometry.square_key(orig_x, orig_y)
    local to_key = Geometry.square_key(move.to_x, move.to_y)
    local target_key = target and Geometry.square_key(target.x, target.y) or nil
    local rook_orig_x, rook_orig_y, rook_from_key, rook_to_key

    -- Apply temporarily
    self.grid[from_key] = nil
    if target then
        self.grid[target_key] = nil
        target._tmp_removed = true
        self.pieces[target.id] = nil
    end
    piece.x, piece.y = move.to_x, move.to_y
    self.grid[to_key] = piece

    if rook then
        rook_orig_x, rook_orig_y = rook.x, rook.y
        rook_from_key = Geometry.square_key(rook_orig_x, rook_orig_y)
        rook_to_key = Geometry.square_key(move.rook_to_x, move.rook_to_y)
        self.grid[rook_from_key] = nil
        rook.x, rook.y = move.rook_to_x, move.rook_to_y
        self.grid[rook_to_key] = rook
    end

    local in_check = self:is_in_check(piece.seat)

    -- Rollback
    if rook then
        self.grid[rook_to_key] = nil
        rook.x, rook.y = rook_orig_x, rook_orig_y
        self.grid[rook_from_key] = rook
    end
    self.grid[to_key] = nil
    piece.x, piece.y = orig_x, orig_y
    self.grid[from_key] = piece
    if target then
        target._tmp_removed = nil
        self.pieces[target.id] = target
        self.grid[target_key] = target
    end

    return in_check
end

--- Return legal moves for a single piece.
function ChessRules:get_legal_moves_for_piece(piece)
    local pseudo = self:get_pseudo_moves(piece)
    if not self.opts.strict_check_rules then
        return pseudo
    end
    local legal = {}
    for _, m in ipairs(pseudo) do
        if not self:_leaves_king_in_check(m) then
            legal[#legal + 1] = m
        end
    end
    return legal
end

--- Return all legal moves for `seat_id`.
function ChessRules:get_all_legal_moves(seat_id)
    local list = {}
    if not self.seats[seat_id] or not self.seats[seat_id].alive then
        return list
    end
    -- Sort piece IDs for deterministic ordering across peers & tests
    local ids = {}
    for id, p in pairs(self.pieces) do
        if p.seat == seat_id and not p.dead then
            ids[#ids + 1] = id
        end
    end
    table.sort(ids)
    for _, id in ipairs(ids) do
        local pmoves = self:get_legal_moves_for_piece(self.pieces[id])
        for _, m in ipairs(pmoves) do
            list[#list + 1] = m
        end
    end
    return list
end

--- Validate and locate the matching move descriptor for `(seat_id, fx, fy) -> (tx, ty)`.
function ChessRules:find_legal_move(seat_id, fx, fy, tx, ty)
    if self.game_over then
        return nil, "game_over"
    end
    if seat_id ~= self.turn then
        return nil, "not_your_turn"
    end
    if not self.seats[seat_id] or not self.seats[seat_id].alive then
        return nil, "seat_eliminated"
    end
    local piece = self:get_piece_at(fx, fy)
    if not piece or piece.dead then
        return nil, "no_piece"
    end
    if piece.seat ~= seat_id then
        return nil, "not_your_piece"
    end
    local legal = self:get_legal_moves_for_piece(piece)
    for _, m in ipairs(legal) do
        if m.to_x == tx and m.to_y == ty then
            return m, nil
        end
    end
    return nil, "illegal_move"
end

function ChessRules:_clear_en_passant_for_seat(seat_id)
    for i = #self.en_passant, 1, -1 do
        if self.en_passant[i].created_by_seat == seat_id then
            table.remove(self.en_passant, i)
        end
    end
end

--- Eliminate a seat and apply `elimination_policy` ("dead_blockers" | "remove" | "commandeer").
-- Returns a delta record describing affected pieces for UE4 visual sync.
function ChessRules:eliminate_seat(seat_id, reason, killer_seat)
    local st = self.seats[seat_id]
    if not st or not st.alive then
        return nil
    end
    st.alive = false
    st.eliminated_reason = reason or "eliminated"
    self.elimination_counter = self.elimination_counter + 1
    st.eliminated_order = self.elimination_counter
    self:_clear_en_passant_for_seat(seat_id)

    local policy = self.opts.elimination_policy
    local delta = {
        seat = seat_id,
        reason = st.eliminated_reason,
        killer_seat = killer_seat,
        policy = policy,
        removed_ids = {},
        dead_ids = {},
        commandeered_ids = {},
    }

    local to_process = {}
    for _, p in pairs(self.pieces) do
        if p.seat == seat_id and not p.dead then
            to_process[#to_process + 1] = p
        end
    end

    for _, p in ipairs(to_process) do
        if policy == "remove" then
            delta.removed_ids[#delta.removed_ids + 1] = p.id
            self:remove_piece(p)
        elseif policy == "commandeer" and killer_seat and self.seats[killer_seat] and self.seats[killer_seat].alive then
            if p.type == "king" then
                delta.removed_ids[#delta.removed_ids + 1] = p.id
                self:remove_piece(p)
            else
                p.seat = killer_seat
                -- p.move_seat remains original seat so pawns continue forward naturally
                delta.commandeered_ids[#delta.commandeered_ids + 1] = p.id
            end
        else
            -- "dead_blockers" (also fallback when commandeer has no living killer)
            p.dead = true
            delta.dead_ids[#delta.dead_ids + 1] = p.id
        end
    end

    self:check_victory()
    return delta
end

--- Check FFA or 2v2 victory conditions.
function ChessRules:check_victory()
    if self.game_over then
        return true
    end

    if self.opts.game_mode == "teams_2v2" then
        local t1_alive, t2_alive = 0, 0
        for s = 1, 4 do
            if self.seats[s].alive then
                if Constants.SEATS[s].team == 1 then
                    t1_alive = t1_alive + 1
                else
                    t2_alive = t2_alive + 1
                end
            end
        end
        if t1_alive == 0 and t2_alive == 0 then
            self.game_over = true
            self.winner_type = "tie"
            self.winner_ids = { 1, 2, 3, 4 }
            self.end_reason = "mutual_elimination"
            return true
        elseif t1_alive == 0 then
            self.game_over = true
            self.winner_type = "team"
            self.winner_team = 2
            self.winner_ids = { 2, 4 }
            self.end_reason = "team_elimination"
            return true
        elseif t2_alive == 0 then
            self.game_over = true
            self.winner_type = "team"
            self.winner_team = 1
            self.winner_ids = { 1, 3 }
            self.end_reason = "team_elimination"
            return true
        end
        if self.opts.max_plies > 0 and self.ply >= self.opts.max_plies then
            local s1, s2 = self:get_team_score(1), self:get_team_score(2)
            self.game_over = true
            self.end_reason = "ply_cap"
            if s1 > s2 then
                self.winner_type = "team"
                self.winner_team = 1
                self.winner_ids = { 1, 3 }
            elseif s2 > s1 then
                self.winner_type = "team"
                self.winner_team = 2
                self.winner_ids = { 2, 4 }
            else
                self.winner_type = "tie"
                self.winner_ids = { 1, 2, 3, 4 }
            end
            return true
        end
        return false
    end

    -- FFA mode
    local alive = self:get_alive_seats()
    local hit_cap = (self.opts.max_plies > 0 and self.ply >= self.opts.max_plies)
    if #alive <= 1 or hit_cap then
        self.game_over = true
        if #alive == 1 and self.opts.ffa_win_condition == "last_standing" and not hit_cap then
            self.winner_type = "seat"
            self.winner_ids = { alive[1] }
            self.end_reason = "last_standing"
            return true
        end

        -- Points tie-breaker (or mutual elimination / ply cap) — only across participating seats
        local best_score = -math.huge
        local winners = {}
        local active_n = self:get_active_seat_count()
        for s = 1, active_n do
            local sc = self.seats[s].score
            if sc > best_score then
                best_score = sc
                winners = { s }
            elseif sc == best_score then
                winners[#winners + 1] = s
            end
        end
        self.end_reason = hit_cap and "ply_cap" or (#alive == 0 and "mutual_elimination" or "points")
        if #winners == 1 then
            self.winner_type = "seat"
            self.winner_ids = winners
        else
            self.winner_type = "tie"
            self.winner_ids = winners
        end
        return true
    end

    return false
end

--- Advance turn clockwise to the next living seat.
-- Lazily eliminates any seat that has 0 kings or 0 legal moves when its turn arrives.
-- Returns array of lazy elimination deltas (usually empty).
function ChessRules:advance_turn()
    local lazy_elims = {}
    if self.game_over then
        return lazy_elims
    end

    for _ = 1, 4 do
        local candidate = (self.turn % 4) + 1
        self.turn = candidate
        if self.seats[candidate].alive then
            -- En passant targets created by `candidate` expire when its turn returns
            self:_clear_en_passant_for_seat(candidate)

            if self:count_kings(candidate) == 0 then
                local d = self:eliminate_seat(candidate, "no_king", nil)
                if d then lazy_elims[#lazy_elims + 1] = d end
            elseif #self:get_all_legal_moves(candidate) == 0 then
                local reason = self:is_in_check(candidate) and "checkmate" or "stalemate"
                local d = self:eliminate_seat(candidate, reason, nil)
                if d then lazy_elims[#lazy_elims + 1] = d end
            else
                return lazy_elims
            end

            if self.game_over then
                return lazy_elims
            end
        end
    end

    self:check_victory()
    return lazy_elims
end

--- Apply a move after validation (and, for live captures, after FPS combat outcome is known).
-- `outcome`:
--   "attacker_win" (default for quiet moves, dead captures, and attacker FPS victory)
--   "defender_win" (attacker piece destroyed; defender stays put; turn advances)
--   "tie_both_die" (both destroyed; turn advances)
--   "rollback"     (both stay put; turn advances)
-- `extra_casualties`: optional array of piece IDs killed as reinforcements in 2v2 / Royal Rumble.
-- `promote_to`: optional override promotion piece type.
-- Returns a detailed result record for UI / UE4 bridge / network broadcast.
function ChessRules:apply_move(move, outcome, extra_casualties, promote_to)
    outcome = outcome or "attacker_win"
    local attacker = self.pieces[move.piece_id]
    assert(attacker ~= nil, "apply_move: attacker piece missing")
    local defender = move.target_id and self.pieces[move.target_id] or nil
    local attacker_seat = attacker.seat
    local defender_seat = defender and defender.seat or nil

    local result = {
        move = move,
        outcome = outcome,
        attacker_id = attacker.id,
        attacker_seat = attacker_seat,
        defender_id = defender and defender.id or nil,
        defender_seat = defender_seat,
        removed_ids = {},
        moved = {}, -- list of { id, from_x, from_y, to_x, to_y }
        promoted = nil,
        eliminations = {},
        points_awarded = {}, -- seat -> pts
    }

    local function award(seat_id, pts)
        if seat_id and pts and pts > 0 then
            self.seats[seat_id].score = self.seats[seat_id].score + pts
            result.points_awarded[seat_id] = (result.points_awarded[seat_id] or 0) + pts
        end
    end

    local function track_remove(p)
        if p and self.pieces[p.id] then
            result.removed_ids[#result.removed_ids + 1] = p.id
            self:remove_piece(p)
        end
    end

    if outcome == "attacker_win" then
        if defender then
            if not defender.dead then
                local pts = self:capture_points_for(defender)
                award(attacker_seat, pts)
                self.seats[attacker_seat].captures = self.seats[attacker_seat].captures + 1
            end
            track_remove(defender)
        end

        local fx, fy = attacker.x, attacker.y
        self.grid[Geometry.square_key(fx, fy)] = nil
        attacker.x, attacker.y = move.to_x, move.to_y
        attacker.has_moved = true
        self.grid[Geometry.square_key(move.to_x, move.to_y)] = attacker
        result.moved[#result.moved + 1] = {
            id = attacker.id, from_x = fx, from_y = fy, to_x = move.to_x, to_y = move.to_y
        }

        -- Castling rook move
        if move.castling and move.rook_id then
            local rook = self.pieces[move.rook_id]
            if rook and not rook.dead then
                local rfx, rfy = rook.x, rook.y
                self.grid[Geometry.square_key(rfx, rfy)] = nil
                rook.x, rook.y = move.rook_to_x, move.rook_to_y
                rook.has_moved = true
                self.grid[Geometry.square_key(move.rook_to_x, move.rook_to_y)] = rook
                result.moved[#result.moved + 1] = {
                    id = rook.id, from_x = rfx, from_y = rfy, to_x = move.rook_to_x, to_y = move.rook_to_y
                }
            end
        end

        -- Double-step en passant registration
        if move.is_double_step and move.ep_mid_x ~= nil then
            self.en_passant[#self.en_passant + 1] = {
                x = move.ep_mid_x,
                y = move.ep_mid_y,
                pawn_id = attacker.id,
                owner_seat = attacker.seat,
                created_by_seat = attacker.seat,
            }
        end

        -- Pawn promotion
        if move.is_promotion and attacker.type == "pawn" then
            local new_type = promote_to or self.opts.auto_promote_to or "queen"
            if not Constants.PIECE_CODES[new_type] or new_type == "king" or new_type == "pawn" then
                new_type = "queen"
            end
            attacker.type = new_type
            attacker.promoted = true
            result.promoted = { id = attacker.id, seat = attacker.seat, new_type = new_type }
        end

        if defender and not defender.dead then
            self.seats[attacker_seat].duels_won = self.seats[attacker_seat].duels_won + 1
            self.seats[defender_seat].duels_lost = self.seats[defender_seat].duels_lost + 1
        end
    elseif outcome == "defender_win" then
        if defender and not defender.dead then
            local pts = self:capture_points_for(attacker)
            award(defender_seat, pts)
            self.seats[defender_seat].captures = self.seats[defender_seat].captures + 1
            self.seats[defender_seat].duels_won = self.seats[defender_seat].duels_won + 1
            self.seats[attacker_seat].duels_lost = self.seats[attacker_seat].duels_lost + 1
        end
        track_remove(attacker)
    elseif outcome == "tie_both_die" then
        if defender and not defender.dead then
            award(attacker_seat, self:capture_points_for(defender))
            award(defender_seat, self:capture_points_for(attacker))
        end
        track_remove(attacker)
        if defender then
            track_remove(defender)
        end
    elseif outcome == "rollback" then
        -- Neither piece dies; move consumes the turn.
    else
        error("Unknown move outcome: " .. tostring(outcome))
    end

    -- Optional extra arena casualties (from 2v2 / Royal Rumble permadeath mode)
    if extra_casualties then
        for _, entry in ipairs(extra_casualties) do
            local pid = type(entry) == "table" and entry.piece_id or entry
            local killer = type(entry) == "table" and entry.killer_seat or nil
            local p = self.pieces[pid]
            if p and not p.dead then
                if killer and killer ~= p.seat and not self:are_allies(killer, p.seat) then
                    award(killer, self:capture_points_for(p))
                    self.seats[killer].captures = self.seats[killer].captures + 1
                end
                track_remove(p)
            end
        end
    end

    -- Check king loss eliminations for all seats
    -- Determine who gets killer credit for each seat whose king just fell
    for s = 1, 4 do
        if self.seats[s].alive and self:count_kings(s) == 0 then
            local killer = nil
            if s == defender_seat and (outcome == "attacker_win" or outcome == "tie_both_die") then
                killer = attacker_seat
            elseif s == attacker_seat and (outcome == "defender_win" or outcome == "tie_both_die") then
                killer = defender_seat
            elseif extra_casualties then
                for _, entry in ipairs(extra_casualties) do
                    if type(entry) == "table" and entry.victim_seat == s then
                        killer = entry.killer_seat
                        break
                    end
                end
            end
            local d = self:eliminate_seat(s, "king_captured", killer)
            if d then
                result.eliminations[#result.eliminations + 1] = d
            end
        end
    end

    self.ply = self.ply + 1
    self.history[#self.history + 1] = {
        ply = self.ply,
        seat = attacker_seat,
        from_x = move.from_x,
        from_y = move.from_y,
        to_x = move.to_x,
        to_y = move.to_y,
        outcome = outcome,
    }

    self:check_victory()
    if not self.game_over then
        local lazy = self:advance_turn()
        for _, d in ipairs(lazy) do
            result.eliminations[#result.eliminations + 1] = d
        end
    end

    result.next_turn = self.turn
    result.game_over = self.game_over
    result.winner_type = self.winner_type
    result.winner_ids = self.winner_ids
    result.winner_team = self.winner_team
    return result
end

--- Resign a seat voluntarily.
function ChessRules:resign(seat_id)
    local delta = self:eliminate_seat(seat_id, "resign", nil)
    local lazy = {}
    if not self.game_over and self.turn == seat_id then
        lazy = self:advance_turn()
    end
    return delta, lazy
end

--- Find the closest living piece belonging to `seat_id` near `(tx, ty)`.
-- If `prefer_non_king` is true, picks non-king unless only a king remains.
function ChessRules:find_closest_piece(seat_id, tx, ty, exclude_id, prefer_non_king)
    if not self.seats[seat_id] or not self.seats[seat_id].alive then
        return nil
    end
    local best_non_king, best_nk_dist = nil, math.huge
    local best_any, best_any_dist = nil, math.huge

    local ids = {}
    for id in pairs(self.pieces) do
        ids[#ids + 1] = id
    end
    table.sort(ids)

    for _, id in ipairs(ids) do
        local p = self.pieces[id]
        if p.seat == seat_id and not p.dead and p.id ~= exclude_id then
            local d = Geometry.sq_dist(p.x, p.y, tx, ty)
            if d < best_any_dist then
                best_any_dist = d
                best_any = p
            end
            if p.type ~= "king" and d < best_nk_dist then
                best_nk_dist = d
                best_non_king = p
            end
        end
    end

    if prefer_non_king ~= false and best_non_king then
        return best_non_king
    end
    return best_any
end

--- Compact deterministic string snapshot for host -> client network sync.
function ChessRules:serialize()
    local header = table.concat({
        self.opts.game_mode,
        tostring(self.turn),
        tostring(self.ply),
        tostring(self.next_piece_id),
        self.game_over and "1" or "0",
        self.winner_type or "-",
        tostring(self.winner_team or 0),
        self.end_reason or "-",
        self.opts.elimination_policy,
        self.opts.strict_check_rules and "1" or "0",
        self.opts.promotion_mode,
    }, ",")

    local seat_parts = {}
    for s = 1, 4 do
        local st = self.seats[s]
        seat_parts[s] = string.format("%d:%d:%d:%d:%d:%s",
            st.alive and 1 or 0,
            st.score,
            st.captures,
            st.duels_won,
            st.duels_lost,
            st.eliminated_reason or "-"
        )
    end

    local ids = {}
    for id in pairs(self.pieces) do
        ids[#ids + 1] = id
    end
    table.sort(ids)

    local piece_parts = {}
    for i, id in ipairs(ids) do
        local p = self.pieces[id]
        local flags = (p.has_moved and 1 or 0)
            + (p.promoted and 2 or 0)
            + (p.dead and 4 or 0)
            + (p.bside and 8 or 0)
        piece_parts[i] = string.format("%d%s%d%d,%d,%d,%d",
            p.id,
            Constants.PIECE_CODES[p.type],
            p.seat,
            p.move_seat,
            p.x,
            p.y,
            flags
        )
    end

    local ep_parts = {}
    for i, ep in ipairs(self.en_passant) do
        ep_parts[i] = string.format("%d,%d,%d,%d,%d", ep.x, ep.y, ep.pawn_id, ep.owner_seat, ep.created_by_seat)
    end

    local win_parts = {}
    for i, w in ipairs(self.winner_ids) do
        win_parts[i] = tostring(w)
    end

    return table.concat({
        header,
        table.concat(seat_parts, ";"),
        table.concat(piece_parts, ";"),
        table.concat(ep_parts, ";"),
        table.concat(win_parts, ","),
    }, "|")
end

local function split(str, sep)
    local out = {}
    if not str or str == "" then return out end
    local start = 1
    while true do
        local i = string.find(str, sep, start, true)
        if not i then
            out[#out + 1] = string.sub(str, start)
            break
        end
        out[#out + 1] = string.sub(str, start, i - 1)
        start = i + #sep
    end
    return out
end

--- Restore a ChessRules state from `serialize()` output.
function ChessRules.deserialize(data, base_opts)
    if type(data) ~= "string" or data == "" then
        return nil, "empty_snapshot"
    end
    local sections = split(data, "|")
    if #sections < 4 then
        return nil, "malformed_snapshot"
    end
    local hdr = split(sections[1], ",")
    if #hdr < 8 then
        return nil, "malformed_header"
    end

    local opts = copy_options(base_opts)
    opts.game_mode = hdr[1]
    if hdr[9] and hdr[9] ~= "" then opts.elimination_policy = hdr[9] end
    if hdr[10] then opts.strict_check_rules = (hdr[10] == "1") end
    if hdr[11] and hdr[11] ~= "" then opts.promotion_mode = hdr[11] end
    opts.empty = true

    local g = ChessRules.new(opts)
    g.turn = tonumber(hdr[2]) or 1
    g.ply = tonumber(hdr[3]) or 0
    g.next_piece_id = tonumber(hdr[4]) or 1
    g.game_over = (hdr[5] == "1")
    g.winner_type = (hdr[6] ~= "-") and hdr[6] or nil
    local wt = tonumber(hdr[7]) or 0
    g.winner_team = (wt > 0) and wt or nil
    g.end_reason = (hdr[8] ~= "-") and hdr[8] or nil

    local seat_parts = split(sections[2], ";")
    local active_n = Constants.active_seat_count(g.opts.game_mode)
    for s = 1, 4 do
        local is_active = (s <= active_n)
        g.seats[s].active = is_active
        if seat_parts[s] then
            local sp = split(seat_parts[s], ":")
            g.seats[s].alive = is_active and (sp[1] == "1") or false
            g.seats[s].score = tonumber(sp[2]) or 0
            g.seats[s].captures = tonumber(sp[3]) or 0
            g.seats[s].duels_won = tonumber(sp[4]) or 0
            g.seats[s].duels_lost = tonumber(sp[5]) or 0
            g.seats[s].eliminated_reason = is_active
                and ((sp[6] and sp[6] ~= "-") and sp[6] or nil)
                or "inactive"
        end
    end

    if sections[3] ~= "" then
        for _, token in ipairs(split(sections[3], ";")) do
            local id_s, code, seat_s, mseat_s, xs, ys, fs = token:match("^(%d+)([PRNBQK])(%d)(%d),(%d+),(%d+),(%d+)$")
            if id_s then
                local flags = tonumber(fs) or 0
                local ptype = Constants.CODE_TO_PIECE[code]
                g:add_piece(ptype, tonumber(seat_s), tonumber(xs), tonumber(ys), {
                    id = tonumber(id_s),
                    move_seat = tonumber(mseat_s),
                    has_moved = (flags & 1) ~= 0,
                    promoted = (flags & 2) ~= 0,
                    dead = (flags & 4) ~= 0,
                    bside = (flags & 8) ~= 0,
                })
            end
        end
    end

    if sections[4] ~= "" then
        for _, token in ipairs(split(sections[4], ";")) do
            local ep = split(token, ",")
            if #ep == 5 then
                g.en_passant[#g.en_passant + 1] = {
                    x = tonumber(ep[1]),
                    y = tonumber(ep[2]),
                    pawn_id = tonumber(ep[3]),
                    owner_seat = tonumber(ep[4]),
                    created_by_seat = tonumber(ep[5]),
                }
            end
        end
    end

    if sections[5] and sections[5] ~= "" then
        for _, ws in ipairs(split(sections[5], ",")) do
            local wn = tonumber(ws)
            if wn then g.winner_ids[#g.winner_ids + 1] = wn end
        end
    end

    return g, nil
end

return ChessRules
