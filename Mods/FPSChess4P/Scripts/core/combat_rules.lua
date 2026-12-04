-- Pure FPS combat session state machine for 4-player FPS Chess.
-- Supports:
--   * duel_1v1     : Classic 1v1 duel between attacker & defender; other 2 seats spectate
--   * team_2v2     : 2v2 team skirmish (primary pieces + closest living allied piece per team)
--   * royal_rumble : 4-player FFA arena clash (all living seats send a champion)
--   * hybrid_king  : 1v1 for normal captures; 2v2 (in Teams) or Royal Rumble (in FFA) on King attack!

local Constants = require("core.constants")

local CombatRules = {}
CombatRules.__index = CombatRules

--- Decide concrete encounter type for a live capture move.
function CombatRules.resolve_encounter_kind(game, move, combat_mode)
    combat_mode = combat_mode or "hybrid_king"
    local defender = game:get_piece_by_id(move.target_id)
    if not defender or defender.dead then
        return "none"
    end

    local is_king_attack = (defender.type == "king")
    local is_teams = (game.opts.game_mode == "teams_2v2")
    local alive_count = #game:get_alive_seats()

    if combat_mode == "duel_1v1" or alive_count <= 2 then
        return "duel_1v1"
    elseif combat_mode == "team_2v2" then
        if is_teams then
            return "team_2v2"
        end
        return "duel_1v1"
    elseif combat_mode == "royal_rumble" then
        return is_teams and "team_2v2" or "royal_rumble"
    elseif combat_mode == "hybrid_king" then
        if is_king_attack then
            return is_teams and "team_2v2" or "royal_rumble"
        end
        return "duel_1v1"
    end
    return "duel_1v1"
end

--- Construct a Combat encounter object describing all combatants & spectators.
function CombatRules.create_encounter(game, move, cfg)
    cfg = cfg or {}
    local attacker = game:get_piece_by_id(move.piece_id)
    local defender = game:get_piece_by_id(move.target_id)
    assert(attacker and defender and not defender.dead, "Encounter requires living attacker and defender")

    local kind = CombatRules.resolve_encounter_kind(game, move, cfg.combat_mode)
    local self = setmetatable({}, CombatRules)
    self.kind = kind
    self.game_mode = game.opts.game_mode
    self.move = move
    self.contested_x = move.to_x
    self.contested_y = move.to_y
    self.arena_casualties = cfg.arena_casualties or "contested_only"
    self.tie_rule = cfg.tie_rule or "both_die"
    self.friendly_fire_2v2 = (cfg.friendly_fire_2v2 == true)
    self.attacker_seat = attacker.seat
    self.defender_seat = defender.seat
    self.attacker_team = Constants.SEATS[attacker.seat].team
    self.defender_team = Constants.SEATS[defender.seat].team
    self.combatants = {}       -- ordered list of fighter records
    self.by_seat = {}          -- seat_id -> fighter record
    self.spectators = {}       -- list of seat_ids watching
    self.finished = false
    self.resolution = nil
    self.kill_log = {}

    local function add_fighter(seat_id, piece, role, slot_idx)
        local rec = {
            seat = seat_id,
            team = Constants.SEATS[seat_id].team,
            piece_id = piece.id,
            piece_type = piece.type,
            role = role, -- "attacker" | "defender" | "attacker_ally" | "defender_ally" | "wildcard"
            slot = slot_idx,
            alive = true,
            killed_by_seat = nil,
            is_primary = (role == "attacker" or role == "defender"),
            piece_char = nil, -- UE4 ABP_PieceChar_C attached by combat_bridge
        }
        self.combatants[#self.combatants + 1] = rec
        self.by_seat[seat_id] = rec
        return rec
    end

    add_fighter(attacker.seat, attacker, "attacker", 1)
    add_fighter(defender.seat, defender, "defender", 2)

    if kind == "team_2v2" then
        local a_ally = game:get_ally_seat(attacker.seat)
        if a_ally and game.seats[a_ally].alive then
            local p = game:find_closest_piece(a_ally, move.to_x, move.to_y, nil, true)
            if p then
                add_fighter(a_ally, p, "attacker_ally", 3)
            end
        end
        local d_ally = game:get_ally_seat(defender.seat)
        if d_ally and game.seats[d_ally].alive then
            local p = game:find_closest_piece(d_ally, move.to_x, move.to_y, nil, true)
            if p then
                add_fighter(d_ally, p, "defender_ally", 4)
            end
        end
        -- If no ally could reinforce either side, simplify cleanly to duel_1v1
        if #self.combatants == 2 then
            self.kind = "duel_1v1"
        end
    elseif kind == "royal_rumble" then
        local slot = 3
        for s = 1, 4 do
            if not self.by_seat[s] and game.seats[s].alive then
                local p = game:find_closest_piece(s, move.to_x, move.to_y, nil, true)
                if p then
                    add_fighter(s, p, "wildcard", slot)
                    slot = slot + 1
                end
            end
        end
        if #self.combatants == 2 then
            self.kind = "duel_1v1"
        end
    end

    local active_n = game.get_active_seat_count and game:get_active_seat_count() or Constants.active_seat_count(game.opts.game_mode)
    for s = 1, active_n do
        if not self.by_seat[s] then
            self.spectators[#self.spectators + 1] = s
        end
    end

    return self
end

--- Check whether damage from `shooter_seat` to `victim_seat` should be blocked (friendly fire check).
function CombatRules:should_block_damage(shooter_seat, victim_seat)
    if not shooter_seat or not victim_seat then
        return false
    end
    if shooter_seat == victim_seat then
        return false -- allow self-damage physics/fall off map if game expects it
    end
    if self.game_mode == "teams_2v2" and not self.friendly_fire_2v2 then
        return Constants.SEATS[shooter_seat].team == Constants.SEATS[victim_seat].team
    end
    return false
end

--- Compute spawn offset vectors (local XY in arena space) relative to center/primary spawns.
-- Returns `{ angle_deg, lateral_offset, forward_offset }` for each combatant slot (1..4).
function CombatRules.get_spawn_layout(kind, count)
    if kind == "duel_1v1" or count <= 2 then
        return {
            [1] = { lateral = 0, forward = -1, yaw_offset = 0 },
            [2] = { lateral = 0, forward =  1, yaw_offset = 180 },
        }
    elseif kind == "team_2v2" then
        return {
            [1] = { lateral = -1, forward = -1, yaw_offset = 0 },
            [2] = { lateral = -1, forward =  1, yaw_offset = 180 },
            [3] = { lateral =  1, forward = -1, yaw_offset = 0 },
            [4] = { lateral =  1, forward =  1, yaw_offset = 180 },
        }
    elseif count == 3 then -- 3-player royal_rumble: balanced 120-deg triangle around arena center
        return {
            [1] = { lateral =  0.0,    forward = -1.0, yaw_offset = 0 },
            [2] = { lateral =  0.866,  forward =  0.5, yaw_offset = 120 },
            [3] = { lateral = -0.866,  forward =  0.5, yaw_offset = 240 },
        }
    else -- 4-player royal_rumble arranged in quadrants around center
        return {
            [1] = { lateral =  0, forward = -1, yaw_offset = 0 },
            [2] = { lateral =  0, forward =  1, yaw_offset = 180 },
            [3] = { lateral = -1, forward =  0, yaw_offset = 90 },
            [4] = { lateral =  1, forward =  0, yaw_offset = 270 },
        }
    end
end

function CombatRules:get_alive_combatants()
    local list = {}
    for _, c in ipairs(self.combatants) do
        if c.alive then
            list[#list + 1] = c
        end
    end
    return list
end

function CombatRules:is_team_alive(team_id)
    for _, c in ipairs(self.combatants) do
        if c.alive and c.team == team_id then
            return true
        end
    end
    return false
end

--- Record a combatant death inside the FPS arena.
-- Returns `finished (bool), resolution (table|nil)`.
function CombatRules:record_death(victim_seat, killer_seat)
    if self.finished then
        return true, self.resolution
    end
    local rec = self.by_seat[victim_seat]
    if not rec or not rec.alive then
        return false, nil
    end

    rec.alive = false
    rec.killed_by_seat = killer_seat
    self.kill_log[#self.kill_log + 1] = {
        victim_seat = victim_seat,
        victim_piece_id = rec.piece_id,
        killer_seat = killer_seat,
    }

    return self:evaluate_completion()
end

function CombatRules:_tie_outcome()
    if self.tie_rule == "defender_kept" then
        return "defender_win"
    elseif self.tie_rule == "rollback" then
        return "rollback"
    end
    return "tie_both_die"
end

function CombatRules:_collect_extra_casualties()
    local extras = {}
    if self.arena_casualties ~= "permadeath_all" then
        return extras
    end
    for _, c in ipairs(self.combatants) do
        if not c.is_primary and not c.alive then
            extras[#extras + 1] = {
                piece_id = c.piece_id,
                victim_seat = c.seat,
                killer_seat = c.killed_by_seat,
            }
        end
    end
    return extras
end

--- Evaluate whether the encounter has reached its end condition.
function CombatRules:evaluate_completion()
    if self.finished then
        return true, self.resolution
    end

    if self.kind == "duel_1v1" then
        local a = self.by_seat[self.attacker_seat]
        local d = self.by_seat[self.defender_seat]
        if a.alive and d.alive then
            return false, nil
        end
        local outcome, winner_seat
        if a.alive and not d.alive then
            outcome = "attacker_win"
            winner_seat = self.attacker_seat
        elseif d.alive and not a.alive then
            outcome = "defender_win"
            winner_seat = self.defender_seat
        else
            outcome = self:_tie_outcome()
            winner_seat = nil
        end
        self.finished = true
        self.resolution = {
            kind = self.kind,
            outcome = outcome,
            winner_seat = winner_seat,
            winner_team = winner_seat and Constants.SEATS[winner_seat].team or nil,
            bounty_seat = nil,
            bounty_points = 0,
            extra_casualties = {},
        }
        return true, self.resolution
    elseif self.kind == "team_2v2" then
        local a_alive = self:is_team_alive(self.attacker_team)
        local d_alive = self:is_team_alive(self.defender_team)
        if a_alive and d_alive then
            return false, nil
        end
        local outcome, winner_team
        if a_alive and not d_alive then
            outcome = "attacker_win"
            winner_team = self.attacker_team
        elseif d_alive and not a_alive then
            outcome = "defender_win"
            winner_team = self.defender_team
        else
            outcome = self:_tie_outcome()
            winner_team = nil
        end
        self.finished = true
        self.resolution = {
            kind = self.kind,
            outcome = outcome,
            winner_seat = (outcome == "attacker_win") and self.attacker_seat
                or (outcome == "defender_win" and self.defender_seat or nil),
            winner_team = winner_team,
            bounty_seat = nil,
            bounty_points = 0,
            extra_casualties = self:_collect_extra_casualties(),
        }
        return true, self.resolution
    else -- royal_rumble
        local alive = self:get_alive_combatants()
        if #alive > 1 then
            return false, nil
        end
        self.finished = true
        local extras = self:_collect_extra_casualties()
        if #alive == 0 then
            self.resolution = {
                kind = self.kind,
                outcome = self:_tie_outcome(),
                winner_seat = nil,
                winner_team = nil,
                bounty_seat = nil,
                bounty_points = 0,
                extra_casualties = extras,
            }
            return true, self.resolution
        end
        local champ = alive[1]
        if champ.seat == self.attacker_seat then
            self.resolution = {
                kind = self.kind,
                outcome = "attacker_win",
                winner_seat = champ.seat,
                bounty_seat = nil,
                bounty_points = 0,
                extra_casualties = extras,
            }
        elseif champ.seat == self.defender_seat then
            self.resolution = {
                kind = self.kind,
                outcome = "defender_win",
                winner_seat = champ.seat,
                bounty_seat = nil,
                bounty_points = 0,
                extra_casualties = extras,
            }
        else
            -- A 3rd-party wildcard champion swept the Royal Rumble!
            -- Defender failed to kill the intruder, attacker failed to capture:
            -- both contested primary fighters die (or defender holds if attacker died first and defender survived? No, champ is sole survivor -> both primary combatants died in the arena).
            -- The 3rd-party champion receives the Royal Rumble bounty!
            self.resolution = {
                kind = self.kind,
                outcome = "defender_win", -- Attacker is eliminated; defender's king survives the failed raid!
                winner_seat = champ.seat,
                bounty_seat = champ.seat,
                bounty_points = Constants.RUMBLE_BOUNTY_POINTS,
                extra_casualties = extras,
            }
        end
        return true, self.resolution
    end
end

--- Force-resolve the encounter (used for bot-vs-bot auto-resolution or F7 hot-seat quick resolve).
-- `rng_fn` optional `function() -> float in [0, 1)` for deterministic testing.
function CombatRules:auto_resolve(rng_fn)
    if self.finished then
        return self.resolution
    end
    rng_fn = rng_fn or math.random

    local function power(piece_type)
        return Constants.FPS_COMBAT_POWER[piece_type] or 1.0
    end

    if self.kind == "team_2v2" then
        local a_pow, d_pow = 0, 0
        for _, c in ipairs(self.combatants) do
            if c.alive then
                if c.team == self.attacker_team then
                    a_pow = a_pow + power(c.piece_type)
                else
                    d_pow = d_pow + power(c.piece_type)
                end
            end
        end
        local roll = rng_fn() * (a_pow + d_pow)
        local win_team = (roll < a_pow) and self.attacker_team or self.defender_team
        for _, c in ipairs(self.combatants) do
            if c.alive and c.team ~= win_team then
                c.alive = false
                c.killed_by_seat = (win_team == self.attacker_team) and self.attacker_seat or self.defender_seat
            end
        end
        local _, res = self:evaluate_completion()
        return res
    else
        -- Weighted pick among living combatants
        local total = 0
        local alive = self:get_alive_combatants()
        for _, c in ipairs(alive) do
            total = total + power(c.piece_type)
        end
        local roll = rng_fn() * total
        local acc = 0
        local winner = alive[#alive]
        for _, c in ipairs(alive) do
            acc = acc + power(c.piece_type)
            if roll < acc then
                winner = c
                break
            end
        end
        for _, c in ipairs(alive) do
            if c.seat ~= winner.seat then
                c.alive = false
                c.killed_by_seat = winner.seat
            end
        end
        local _, res = self:evaluate_completion()
        return res
    end
end

--- Commit a finished encounter's resolution onto `game` (including any Royal Rumble bounty).
function CombatRules:commit_to_game(game, promote_to)
    assert(self.finished and self.resolution, "Cannot commit unfinished encounter")
    local res = self.resolution
    local board_result = game:apply_move(self.move, res.outcome, res.extra_casualties, promote_to)
    if res.bounty_seat and res.bounty_points and res.bounty_points > 0 then
        game.seats[res.bounty_seat].score = game.seats[res.bounty_seat].score + res.bounty_points
        board_result.points_awarded[res.bounty_seat] = (board_result.points_awarded[res.bounty_seat] or 0) + res.bounty_points
        board_result.bounty_seat = res.bounty_seat
        board_result.bounty_points = res.bounty_points
    end
    board_result.combat_resolution = res
    return board_result
end

return CombatRules
