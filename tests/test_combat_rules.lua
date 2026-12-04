local ChessRules = require("core.chess_rules")
local CombatRules = require("core.combat_rules")
local Geometry = require("core.board_geometry")

local M = {}

local function make_4king_board(mode)
    local g = ChessRules.new({ empty = true, game_mode = mode })
    for s = 1, 4 do
        local kx, ky = Geometry.seat_local_to_global(s, 4, 0)
        g:add_piece("king", s, kx, ky)
    end
    return g
end

function M.run(T)
    T.test("resolve_encounter_kind switches cleanly for hybrid_king, duel_1v1, team_2v2, royal_rumble", function()
        local g_ffa = make_4king_board("ffa")
        g_ffa:add_piece("rook", 1, 5, 5)
        g_ffa:add_piece("pawn", 2, 5, 8)
        local m_norm = g_ffa:find_legal_move(1, 5, 5, 5, 8)
        g_ffa:add_piece("rook", 1, 0, 4)
        local m_king = g_ffa:find_legal_move(1, 0, 4, 0, 6)

        T.assert_eq(CombatRules.resolve_encounter_kind(g_ffa, m_norm, "hybrid_king"), "duel_1v1")
        T.assert_eq(CombatRules.resolve_encounter_kind(g_ffa, m_king, "hybrid_king"), "royal_rumble")
        T.assert_eq(CombatRules.resolve_encounter_kind(g_ffa, m_norm, "royal_rumble"), "royal_rumble")
        T.assert_eq(CombatRules.resolve_encounter_kind(g_ffa, m_king, "duel_1v1"), "duel_1v1")

        local g_2v2 = make_4king_board("teams_2v2")
        g_2v2:add_piece("rook", 1, 5, 5)
        g_2v2:add_piece("pawn", 2, 5, 8)
        local t_norm = g_2v2:find_legal_move(1, 5, 5, 5, 8)
        g_2v2:add_piece("rook", 1, 0, 4)
        local t_king = g_2v2:find_legal_move(1, 0, 4, 0, 6)

        T.assert_eq(CombatRules.resolve_encounter_kind(g_2v2, t_norm, "hybrid_king"), "duel_1v1")
        T.assert_eq(CombatRules.resolve_encounter_kind(g_2v2, t_king, "hybrid_king"), "team_2v2")
        T.assert_eq(CombatRules.resolve_encounter_kind(g_2v2, t_norm, "team_2v2"), "team_2v2")
    end)

    T.test("1v1 duel assigns 2 combatants and 2 spectators", function()
        local g = make_4king_board("ffa")
        g:add_piece("queen", 1, 6, 5)
        g:add_piece("knight", 2, 6, 8)
        local mv = g:find_legal_move(1, 6, 5, 6, 8)
        local enc = CombatRules.create_encounter(g, mv, { combat_mode = "duel_1v1" })
        T.assert_eq(enc.kind, "duel_1v1")
        T.assert_eq(#enc.combatants, 2)
        T.assert_eq(#enc.spectators, 2)

        local done, res = enc:record_death(2, 1)
        T.assert_true(done)
        T.assert_eq(res.outcome, "attacker_win")
        T.assert_eq(res.winner_seat, 1)
    end)

    T.test("2v2 team skirmish blocks friendly fire, picks closest non-king allies, and requires full team wipe", function()
        local g = make_4king_board("teams_2v2")
        g:add_piece("rook", 1, 6, 5)
        g:add_piece("rook", 2, 6, 8)
        local ally_red = g:add_piece("bishop", 3, 6, 10)
        local ally_blk = g:add_piece("knight", 4, 9, 8)
        local mv = g:find_legal_move(1, 6, 5, 6, 8)

        local enc = CombatRules.create_encounter(g, mv, {
            combat_mode = "team_2v2",
            arena_casualties = "permadeath_all",
            friendly_fire_2v2 = false,
        })
        T.assert_eq(enc.kind, "team_2v2")
        T.assert_eq(#enc.combatants, 4)
        T.assert_eq(#enc.spectators, 0)
        T.assert_eq(enc.by_seat[3].piece_id, ally_red.id)
        T.assert_eq(enc.by_seat[4].piece_id, ally_blk.id)

        -- Friendly fire check
        T.assert_true(enc:should_block_damage(1, 3), "White cannot hurt Red ally")
        T.assert_true(enc:should_block_damage(2, 4), "Blue cannot hurt Black ally")
        T.assert_false(enc:should_block_damage(1, 2), "White can hurt Blue foe")
        T.assert_false(enc:should_block_damage(3, 4), "Red can hurt Black foe")

        -- 1st kill: Blue dies -> combat MUST continue because Black ally survives!
        local done1 = enc:record_death(2, 1)
        T.assert_false(done1, "combat continues while teammate lives")

        -- 2nd kill: White dies -> Red vs Black clutch 1v1!
        local done2 = enc:record_death(1, 4)
        T.assert_false(done2, "1v1 clutch continues")

        -- 3rd kill: Black dies -> Team Alpha (attacker team) wins!
        local done3, res = enc:record_death(4, 3)
        T.assert_true(done3)
        T.assert_eq(res.outcome, "attacker_win")
        T.assert_eq(res.winner_team, 1)
        T.assert_eq(#res.extra_casualties, 1, "permadeath_all kills fallen Black knight")
        T.assert_eq(res.extra_casualties[1].piece_id, ally_blk.id)

        enc:commit_to_game(g)
        T.assert_eq(g:get_piece_by_id(ally_blk.id), nil, "permadeath ally removed from board")
        T.assert_true(g:get_piece_by_id(ally_red.id) ~= nil, "surviving ally stays on board")
        T.assert_eq(g.seats[3].score, 3, "Red gets capture pts for knight kill")
    end)

    T.test("4-player Royal Rumble awards bounty when 3rd-party wildcard wins", function()
        local g = make_4king_board("ffa")
        g:add_piece("queen", 1, 0, 4) -- attacks Blue king at (0, 6)
        local r_kn = g:add_piece("knight", 3, 5, 10)
        local b_rk = g:add_piece("rook", 4, 10, 7)
        local mv = g:find_legal_move(1, 0, 4, 0, 6)

        local enc = CombatRules.create_encounter(g, mv, {
            combat_mode = "hybrid_king",
            arena_casualties = "contested_only",
        })
        T.assert_eq(enc.kind, "royal_rumble")
        T.assert_eq(#enc.combatants, 4)
        T.assert_eq(enc.by_seat[3].piece_id, r_kn.id)
        T.assert_eq(enc.by_seat[4].piece_id, b_rk.id)

        T.assert_false(enc:record_death(1, 3))
        T.assert_false(enc:record_death(2, 3))
        local done, res = enc:record_death(4, 3)
        T.assert_true(done)
        T.assert_eq(res.winner_seat, 3)
        T.assert_eq(res.bounty_seat, 3)
        T.assert_eq(res.bounty_points, 3)
        T.assert_eq(res.outcome, "defender_win")
        T.assert_eq(#res.extra_casualties, 0, "contested_only spares helper pieces")

        enc:commit_to_game(g)
        T.assert_eq(g.seats[3].score, 3, "wildcard receives +3 Rumble bounty")
        T.assert_true(g.seats[2].alive, "defender king survives failed raid")
        T.assert_true(g:get_piece_by_id(b_rk.id) ~= nil, "black rook spared")
    end)

    T.test("tie_rule options behave properly on simultaneous double KO", function()
        for _, pair in ipairs({
            { rule = "both_die", expect = "tie_both_die" },
            { rule = "defender_kept", expect = "defender_win" },
            { rule = "rollback", expect = "rollback" },
        }) do
            local g = make_4king_board("ffa")
            g:add_piece("rook", 1, 5, 5)
            g:add_piece("rook", 2, 5, 7)
            local mv = g:find_legal_move(1, 5, 5, 5, 7)
            local enc = CombatRules.create_encounter(g, mv, { combat_mode = "duel_1v1", tie_rule = pair.rule })
            enc.by_seat[1].alive = false
            enc.by_seat[2].alive = false
            local done, res = enc:evaluate_completion()
            T.assert_true(done)
            T.assert_eq(res.outcome, pair.expect, "tie_rule=" .. pair.rule)
        end
    end)

    T.test("3-player ffa_3p: 1v1 duel has 1 spectator, king attack launches 3-way Royal Rumble with 120-deg spawns", function()
        local g = ChessRules.new({ game_mode = "ffa_3p", empty = true })
        g:add_piece("king", 1, 6, 0)
        g:add_piece("king", 2, 0, 6)
        g:add_piece("king", 3, 7, 13)
        g:add_piece("rook", 1, 5, 5)
        g:add_piece("rook", 2, 5, 8)
        g:add_piece("knight", 3, 6, 9)

        -- Normal capture in hybrid_king -> 1v1 duel + 1 active spectator (Seat 3 only, NOT inactive Seat 4!)
        local mv_norm = g:find_legal_move(1, 5, 5, 5, 8)
        local enc_duel = CombatRules.create_encounter(g, mv_norm, { combat_mode = "hybrid_king" })
        T.assert_eq(enc_duel.kind, "duel_1v1")
        T.assert_eq(#enc_duel.combatants, 2)
        T.assert_eq(#enc_duel.spectators, 1, "only Seat 3 spectates in 3P mode")
        T.assert_eq(enc_duel.spectators[1], 3)

        -- King attack in hybrid_king -> 3-player Royal Rumble (0 spectators)
        g:add_piece("rook", 1, 0, 4)
        local mv_king = g:find_legal_move(1, 0, 4, 0, 6)
        local enc_rr = CombatRules.create_encounter(g, mv_king, { combat_mode = "hybrid_king" })
        T.assert_eq(enc_rr.kind, "royal_rumble")
        T.assert_eq(#enc_rr.combatants, 3, "3 living champions enter 3P Royal Rumble")
        T.assert_eq(#enc_rr.spectators, 0, "no spectators when all 3 players fight")

        -- team_2v2 falls back cleanly to duel_1v1 in ffa_3p
        T.assert_eq(CombatRules.resolve_encounter_kind(g, mv_norm, "team_2v2"), "duel_1v1")

        -- Equilateral 120-deg triangle spawn layout for 3-way rumble
        local layout = CombatRules.get_spawn_layout("royal_rumble", 3)
        T.assert_eq(layout[1].yaw_offset, 0)
        T.assert_eq(layout[2].yaw_offset, 120)
        T.assert_eq(layout[3].yaw_offset, 240)
    end)
end

return M
