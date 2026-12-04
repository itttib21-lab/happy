local ChessRules = require("core.chess_rules")
local CombatRules = require("core.combat_rules")
local BotAI = require("core.bot_ai")
local Geometry = require("core.board_geometry")

local M = {}

local function make_lcg(seed)
    local s = seed
    return function()
        s = (s * 1103515245 + 12345) % 2147483648
        return s / 2147483648
    end
end

function M.run(T)
    T.test("sharp bot prioritizes capturing an exposed enemy King", function()
        local g = ChessRules.new({ empty = true, game_mode = "ffa" })
        for s = 1, 4 do
            local kx, ky = Geometry.seat_local_to_global(s, 4, 0)
            g:add_piece("king", s, kx, ky)
        end
        g:add_piece("queen", 1, 0, 3) -- can immediately attack Blue king at (0, 6)
        local rng = make_lcg(42)
        local mv = BotAI.choose_move(g, 1, "sharp", rng)
        T.assert_true(mv ~= nil)
        T.assert_eq(mv.to_x, 0)
        T.assert_eq(mv.to_y, 6)
    end)

    T.test("full 4-bot FFA game simulation finishes cleanly with valid invariants", function()
        local rng = make_lcg(1337)
        local g = ChessRules.new({
            game_mode = "ffa",
            max_plies = 180,
            elimination_policy = "dead_blockers",
        })
        local guard = 0
        while not g.game_over and guard < 250 do
            guard = guard + 1
            local seat = g.turn
            local mv = BotAI.choose_move(g, seat, "sharp", rng)
            T.assert_true(mv ~= nil, "active seat must have legal move")
            if mv.is_capture then
                local enc = CombatRules.create_encounter(g, mv, { combat_mode = "hybrid_king" })
                enc:auto_resolve(rng)
                enc:commit_to_game(g)
            else
                g:apply_move(mv)
            end
        end
        T.assert_true(g.game_over, "FFA bot game completed")
        T.assert_true(#g.winner_ids >= 1, "winner determined")
    end)

    T.test("full 4-bot 2v2 Teams simulation never captures allies and finishes cleanly", function()
        local rng = make_lcg(9001)
        local g = ChessRules.new({
            game_mode = "teams_2v2",
            max_plies = 160,
            elimination_policy = "commandeer",
        })
        while not g.game_over do
            local seat = g.turn
            local mv = BotAI.choose_move(g, seat, "casual", rng)
            T.assert_true(mv ~= nil)
            if mv.target_id then
                local tgt = g:get_piece_by_id(mv.target_id)
                if tgt and not tgt.dead then
                    T.assert_false(g:are_allies(seat, tgt.seat), "bot must never capture ally in 2v2")
                end
            end
            if mv.is_capture then
                local enc = CombatRules.create_encounter(g, mv, {
                    combat_mode = "team_2v2",
                    arena_casualties = "permadeath_all",
                })
                enc:auto_resolve(rng)
                enc:commit_to_game(g)
            else
                g:apply_move(mv)
            end
        end
        T.assert_true(g.game_over, "2v2 bot game completed")
    end)

    T.test("full 3-bot ffa_3p game simulation never gives turn to Seat 4 and finishes cleanly", function()
        local rng = make_lcg(31337)
        local g = ChessRules.new({
            game_mode = "ffa_3p",
            max_plies = 160,
            elimination_policy = "dead_blockers",
        })
        while not g.game_over do
            local seat = g.turn
            T.assert_true(seat >= 1 and seat <= 3, "turn must stay within seats 1..3 in ffa_3p")
            local mv = BotAI.choose_move(g, seat, "casual", rng)
            T.assert_true(mv ~= nil, "3P bot has legal move")
            if mv.is_capture then
                local enc = CombatRules.create_encounter(g, mv, { combat_mode = "hybrid_king" })
                enc:auto_resolve(rng)
                enc:commit_to_game(g)
            else
                g:apply_move(mv)
            end
        end
        T.assert_true(g.game_over, "3P FFA bot game completed")
        for _, wid in ipairs(g.winner_ids) do
            T.assert_true(wid >= 1 and wid <= 3, "inactive Seat 4 must never win 3P match")
        end
    end)
end

return M
