local ChessRules = require("core.chess_rules")
local Geometry = require("core.board_geometry")

local M = {}

function M.run(T)
    T.test("standard 4-player setup spawns 64 pieces (16 per seat, 1 king each)", function()
        local g = ChessRules.new({ game_mode = "ffa" })
        local total = 0
        local per_seat = { 0, 0, 0, 0 }
        for _, p in pairs(g.pieces) do
            total = total + 1
            per_seat[p.seat] = per_seat[p.seat] + 1
            T.assert_true(Geometry.is_valid_square(p.x, p.y))
        end
        T.assert_eq(total, 64)
        for s = 1, 4 do
            T.assert_eq(per_seat[s], 16)
            T.assert_eq(g:count_kings(s), 1)
            -- Every seat has 20 opening moves (16 pawn moves + 4 knight jumps)
            T.assert_eq(#g:get_all_legal_moves(s), 20, "opening moves seat " .. s)
        end
    end)

    T.test("clockwise turn rotation 1 -> 2 -> 3 -> 4 -> 1 and pawn directions", function()
        local g = ChessRules.new({ game_mode = "ffa" })
        T.assert_eq(g.turn, 1)
        -- Seat 1 (White, South) pushes pawn (6,1)->(6,3)
        local m1 = g:find_legal_move(1, 6, 1, 6, 3)
        T.assert_true(m1 ~= nil and m1.is_double_step)
        g:apply_move(m1)
        T.assert_eq(g.turn, 2)

        -- Seat 2 (Blue, West) pushes pawn (1,6)->(3,6)
        local m2 = g:find_legal_move(2, 1, 6, 3, 6)
        T.assert_true(m2 ~= nil and m2.is_double_step)
        g:apply_move(m2)
        T.assert_eq(g.turn, 3)

        -- Seat 3 (Red, North) pushes pawn (7,12)->(7,10)
        local m3 = g:find_legal_move(3, 7, 12, 7, 10)
        T.assert_true(m3 ~= nil and m3.is_double_step)
        g:apply_move(m3)
        T.assert_eq(g.turn, 4)

        -- Seat 4 (Black, East) pushes pawn (12,7)->(10,7)
        local m4 = g:find_legal_move(4, 12, 7, 10, 7)
        T.assert_true(m4 ~= nil and m4.is_double_step)
        g:apply_move(m4)
        T.assert_eq(g.turn, 1)
    end)

    T.test("en passant persists across perpendicular turns and expires on creator's next turn", function()
        local g = ChessRules.new({ empty = true, game_mode = "ffa" })
        for s = 1, 4 do
            local kx, ky = Geometry.seat_local_to_global(s, 4, 0)
            g:add_piece("king", s, kx, ky)
        end
        local wp = g:add_piece("pawn", 1, 5, 1)
        -- Blue pawn perched at (4, 2) moves (+1, 0) forward, diagonal captures (5, 3) and (5, 1)
        -- Wait: White pawn double-steps (5,1) -> (5,3), passing through (5,2).
        -- Put Blue pawn at (4, 3) -> diagonal capture (5, 2)!
        g:add_piece("pawn", 2, 4, 3, { has_moved = true })
        -- Also put Red pawn at (6, 3) -> diagonal capture (5, 2) on seat 3's turn!
        g:add_piece("pawn", 3, 6, 3, { has_moved = true })

        local m1 = g:find_legal_move(1, 5, 1, 5, 3)
        T.assert_true(m1 ~= nil)
        g:apply_move(m1)
        T.assert_eq(#g.en_passant, 1)
        T.assert_eq(g.en_passant[1].x, 5)
        T.assert_eq(g.en_passant[1].y, 2)

        -- Seat 2 ignores en passant and moves king
        local bk = g:find_legal_move(2, 0, 6, 1, 6)
        g:apply_move(bk)
        -- En passant MUST still be alive for Seat 3!
        T.assert_eq(#g.en_passant, 1)
        local ep3 = g:find_legal_move(3, 6, 3, 5, 2)
        T.assert_true(ep3 ~= nil and ep3.is_en_passant and ep3.target_id == wp.id)
        g:apply_move(ep3, "attacker_win")
        T.assert_eq(g:get_piece_by_id(wp.id), nil, "en passant captured white pawn removed")
        T.assert_eq(g.seats[3].score, 1)
    end)

    T.test("en passant expires cleanly when creating seat's turn returns", function()
        local g = ChessRules.new({ empty = true, game_mode = "ffa" })
        for s = 1, 4 do
            local kx, ky = Geometry.seat_local_to_global(s, 4, 0)
            g:add_piece("king", s, kx, ky)
        end
        g:add_piece("pawn", 1, 5, 1)
        g:apply_move(g:find_legal_move(1, 5, 1, 5, 3))
        T.assert_eq(#g.en_passant, 1)
        g:apply_move(g:find_legal_move(2, 0, 6, 1, 6))
        g:apply_move(g:find_legal_move(3, 6, 13, 6, 12))
        g:apply_move(g:find_legal_move(4, 13, 7, 12, 7))
        T.assert_eq(g.turn, 1)
        T.assert_eq(#g.en_passant, 0, "expired when seat 1 turn returned")
    end)

    T.test("castling kingside and queenside works for all 4 rotated seats", function()
        for s = 1, 4 do
            local g = ChessRules.new({ empty = true, game_mode = "ffa", strict_check_rules = true })
            for o = 1, 4 do
                local kx, ky = Geometry.seat_local_to_global(o, 4, 0)
                g:add_piece("king", o, kx, ky)
            end
            local rx_q, ry_q = Geometry.seat_local_to_global(s, 0, 0)
            local rx_k, ry_k = Geometry.seat_local_to_global(s, 7, 0)
            g:add_piece("rook", s, rx_q, ry_q)
            g:add_piece("rook", s, rx_k, ry_k)
            g.turn = s

            local kx, ky = Geometry.seat_local_to_global(s, 4, 0)
            local k_dest_x, k_dest_y = Geometry.seat_local_to_global(s, 6, 0)
            local q_dest_x, q_dest_y = Geometry.seat_local_to_global(s, 2, 0)
            local mk = g:find_legal_move(s, kx, ky, k_dest_x, k_dest_y)
            local mq = g:find_legal_move(s, kx, ky, q_dest_x, q_dest_y)
            T.assert_true(mk ~= nil and mk.castling == "kingside", "kingside castle seat " .. s)
            T.assert_true(mq ~= nil and mq.castling == "queenside", "queenside castle seat " .. s)

            g:apply_move(mk)
            local r_exp_x, r_exp_y = Geometry.seat_local_to_global(s, 5, 0)
            local moved_rook = g:get_piece_at(r_exp_x, r_exp_y)
            T.assert_true(moved_rook ~= nil and moved_rook.type == "rook", "rook moved on castle seat " .. s)
        end
    end)

    T.test("pawn promotion on 8th rank and 1-pt promoted queen capture value", function()
        local g = ChessRules.new({ empty = true, game_mode = "ffa", promotion_mode = "8th_rank" })
        for s = 1, 4 do
            local kx, ky = Geometry.seat_local_to_global(s, 4, 0)
            g:add_piece("king", s, kx, ky)
        end
        local wp = g:add_piece("pawn", 1, 6, 6, { has_moved = true })
        local br = g:add_piece("rook", 2, 6, 9)
        local mv = g:find_legal_move(1, 6, 6, 6, 7)
        T.assert_true(mv ~= nil and mv.is_promotion)
        local res = g:apply_move(mv, "attacker_win", nil, "queen")
        T.assert_true(res.promoted ~= nil and res.promoted.new_type == "queen")
        T.assert_eq(wp.type, "queen")
        T.assert_true(wp.promoted)

        -- Seat 2 captures promoted queen -> gets 1 point (not 9)
        local cap = g:find_legal_move(2, br.x, br.y, 6, 7)
        g:apply_move(cap, "attacker_win")
        T.assert_eq(g.seats[2].score, 1, "promoted queen anti-farming score")
    end)

    T.test("2v2 mode blocks friendly fire captures and wins when enemy team eliminated", function()
        local g = ChessRules.new({ empty = true, game_mode = "teams_2v2" })
        g:add_piece("king", 1, 7, 0)
        g:add_piece("king", 2, 0, 6)
        g:add_piece("king", 3, 6, 13)
        g:add_piece("king", 4, 13, 7)
        g:add_piece("rook", 1, 6, 5)
        g:add_piece("pawn", 3, 6, 8) -- Ally (Team Alpha: 1 & 3)
        g:add_piece("rook", 1, 0, 5) -- Attacking Blue king
        g:add_piece("rook", 3, 13, 8) -- Attacking Black king

        local friendly, err = g:find_legal_move(1, 6, 5, 6, 8)
        T.assert_eq(friendly, nil)
        T.assert_eq(err, "illegal_move")

        -- White kills Blue king -> match still continues because Black (Seat 4) lives!
        local k1 = g:find_legal_move(1, 0, 5, 0, 6)
        g:apply_move(k1, "attacker_win")
        T.assert_false(g.seats[2].alive)
        T.assert_false(g.game_over, "seat 4 ally still alive")
        T.assert_eq(g.turn, 3, "skips eliminated seat 2")

        -- Red kills Black king -> Team Alpha (1) wins!
        local k2 = g:find_legal_move(3, 13, 8, 13, 7)
        g:apply_move(k2, "attacker_win")
        T.assert_true(g.game_over)
        T.assert_eq(g.winner_type, "team")
        T.assert_eq(g.winner_team, 1)
    end)

    T.test("defender_win kills attacker and keeps defender in place", function()
        local g = ChessRules.new({ empty = true, game_mode = "ffa" })
        for s = 1, 4 do
            local kx, ky = Geometry.seat_local_to_global(s, 4, 0)
            g:add_piece("king", s, kx, ky)
        end
        local wr = g:add_piece("rook", 1, 5, 5)
        local bp = g:add_piece("pawn", 2, 5, 8)
        local mv = g:find_legal_move(1, 5, 5, 5, 8)
        g:apply_move(mv, "defender_win")
        T.assert_eq(g:get_piece_by_id(wr.id), nil, "attacker rook killed")
        T.assert_eq(g:get_piece_at(5, 8), bp, "defender pawn still standing")
        T.assert_eq(g.seats[2].score, 5, "defender gets attacker rook points")
        T.assert_eq(g.seats[2].duels_won, 1)
        T.assert_eq(g.seats[1].duels_lost, 1)
    end)

    T.test("elimination policies: dead_blockers, remove, commandeer", function()
        -- 1. dead_blockers: remaining piece becomes dead, capturable with 0 pts and is_capture=false
        local g1 = ChessRules.new({ empty = true, game_mode = "ffa", elimination_policy = "dead_blockers" })
        for s = 1, 4 do
            local kx, ky = Geometry.seat_local_to_global(s, 4, 0)
            g1:add_piece("king", s, kx, ky)
        end
        local bp = g1:add_piece("queen", 2, 5, 5)
        g1:add_piece("rook", 1, 5, 3)
        g1:eliminate_seat(2, "king_captured", 1)
        T.assert_true(bp.dead)
        local sweep = g1:find_legal_move(1, 5, 3, 5, 5)
        T.assert_true(sweep ~= nil and sweep.is_dead_capture and not sweep.is_capture, "dead blocker does not trigger FPS duel")
        g1:apply_move(sweep)
        T.assert_eq(g1.seats[1].score, 0, "0 points for sweeping dead blocker")

        -- 2. commandeer: killer takes over non-king pieces while pawns keep move_seat!
        local g2 = ChessRules.new({ empty = true, game_mode = "ffa", elimination_policy = "commandeer" })
        for s = 1, 4 do
            local kx, ky = Geometry.seat_local_to_global(s, 4, 0)
            g2:add_piece("king", s, kx, ky)
        end
        local blue_pawn = g2:add_piece("pawn", 2, 4, 6)
        local d = g2:eliminate_seat(2, "king_captured", 1)
        T.assert_eq(blue_pawn.seat, 1, "seized by seat 1")
        T.assert_eq(blue_pawn.move_seat, 2, "retains original west->east march axis")
        T.assert_eq(#d.commandeered_ids, 1)
        -- White can now push the seized pawn eastward (+X)!
        local push = g2:find_legal_move(1, 4, 6, 5, 6)
        T.assert_true(push ~= nil)

        -- 3. remove
        local g3 = ChessRules.new({ empty = true, game_mode = "ffa", elimination_policy = "remove" })
        for s = 1, 4 do
            local kx, ky = Geometry.seat_local_to_global(s, 4, 0)
            g3:add_piece("king", s, kx, ky)
        end
        local bq = g3:add_piece("queen", 2, 5, 5)
        g3:eliminate_seat(2, "resign")
        T.assert_eq(g3:get_piece_by_id(bq.id), nil)
    end)

    T.test("strict_check_rules prevents exposing king to enemy pin", function()
        local g = ChessRules.new({ empty = true, game_mode = "ffa", strict_check_rules = true })
        g:add_piece("king", 1, 7, 0)
        g:add_piece("king", 2, 0, 6)
        g:add_piece("king", 3, 6, 13)
        g:add_piece("king", 4, 13, 7)
        g:add_piece("rook", 1, 7, 3)  -- pinned between White King (7,0) and Red Rook (7,10)
        g:add_piece("rook", 3, 7, 10)

        local illegal = g:find_legal_move(1, 7, 3, 5, 3)
        T.assert_eq(illegal, nil, "cannot step off pin line in strict mode")
        local legal = g:find_legal_move(1, 7, 3, 7, 6)
        T.assert_true(legal ~= nil, "can slide along pin line")
    end)

    T.test("serialize and deserialize roundtrip preserves full state losslessly", function()
        local g = ChessRules.new({ game_mode = "ffa", elimination_policy = "commandeer" })
        g:apply_move(g:find_legal_move(1, 6, 1, 6, 3))
        g:apply_move(g:find_legal_move(2, 1, 6, 3, 6))
        g.seats[1].score = 17
        g:resign(4)

        local snap = g:serialize()
        local g2, err = ChessRules.deserialize(snap)
        T.assert_eq(err, nil)
        T.assert_eq(g2.turn, g.turn)
        T.assert_eq(g2.ply, g.ply)
        T.assert_eq(g2.seats[1].score, 17)
        T.assert_false(g2.seats[4].alive)
        T.assert_eq(g2.opts.elimination_policy, "commandeer")
        T.assert_eq(#g2.en_passant, #g.en_passant)
        T.assert_eq(g2:serialize(), snap, "exact re-serialization match")
    end)

    T.test("3-player ffa_3p spawns 48 pieces, rotates 1->2->3->1, excludes Seat 4 from ties, serializes cleanly", function()
        local g = ChessRules.new({ game_mode = "ffa_3p", max_plies = 3 })
        T.assert_eq(g:get_active_seat_count(), 3)
        T.assert_false(g:is_seat_active(4), "Seat 4 inactive in ffa_3p")
        T.assert_false(g.seats[4].alive, "Seat 4 not alive")
        T.assert_eq(g.seats[4].eliminated_reason, "inactive")

        local count, by_seat = 0, { 0, 0, 0, 0 }
        for _, p in pairs(g.pieces) do
            count = count + 1
            by_seat[p.seat] = by_seat[p.seat] + 1
        end
        T.assert_eq(count, 48, "3 armies x 16 pieces = 48 pieces")
        T.assert_eq(by_seat[1], 16)
        T.assert_eq(by_seat[2], 16)
        T.assert_eq(by_seat[3], 16)
        T.assert_eq(by_seat[4], 0, "no pieces spawned for Seat 4")

        -- Turn rotation: 1 -> 2 -> 3 -> 1 (skips inactive Seat 4)
        T.assert_eq(g.turn, 1)
        g:apply_move(g:find_legal_move(1, 6, 1, 6, 3))
        T.assert_eq(g.turn, 2)
        g:apply_move(g:find_legal_move(2, 1, 6, 3, 6))
        T.assert_eq(g.turn, 3)

        -- Roundtrip serialize/deserialize preserves ffa_3p inactive Seat 4
        local snap = g:serialize()
        local g2, err = ChessRules.deserialize(snap)
        T.assert_eq(err, nil)
        T.assert_eq(g2.opts.game_mode, "ffa_3p")
        T.assert_false(g2:is_seat_active(4))
        T.assert_false(g2.seats[4].alive)
        T.assert_eq(g2.seats[4].eliminated_reason, "inactive")
        T.assert_eq(g2:serialize(), snap)

        -- 3rd move hits ply_cap at 0:0:0 -> tie ONLY across seats {1,2,3}, NOT Seat 4
        g:apply_move(g:find_legal_move(3, 6, 12, 6, 10))
        T.assert_true(g.game_over)
        T.assert_eq(g.winner_type, "tie")
        T.assert_eq(#g.winner_ids, 3, "tie includes only active seats 1..3")
        for _, sid in ipairs(g.winner_ids) do
            T.assert_true(sid <= 3)
        end

        -- Last standing win after seats 2 & 3 resign
        local g3 = ChessRules.new({ game_mode = "ffa_3p" })
        g3:resign(2)
        T.assert_false(g3.game_over)
        g3:resign(3)
        T.assert_true(g3.game_over)
        T.assert_eq(g3.winner_type, "seat")
        T.assert_eq(g3.winner_ids[1], 1)
    end)
end

return M
