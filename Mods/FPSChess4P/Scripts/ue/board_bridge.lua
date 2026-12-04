-- Bridges pure 4-player chess state (14x14 cross, 160 squares, 64 pieces) with FPS Chess's
-- BP_ChessBoard_C, BP_Square_C, BP_Piece_C, and BP_Player_C actors.

local Constants = require("core.constants")
local Geometry = require("core.board_geometry")
local Compat = require("ue.compat")
local Reflection = require("ue.reflection")

local BoardBridge = {}
BoardBridge.__index = BoardBridge

function BoardBridge.new(cfg)
    local self = setmetatable({}, BoardBridge)
    self.cfg = cfg
    self.board = nil
    self.frame = nil
    self.orig_squares = {}       -- square_key -> BP_Square_C (the 64 vanilla center squares)
    self.orig_square_scale = { X = 1, Y = 1, Z = 1 }
    self.orig_piece_scale = { X = 1, Y = 1, Z = 1 }
    self.piece_height_offset = 0.0
    self.spawned_squares = {}    -- list of 96 newly spawned wing BP_Square_C actors
    self.squares = {}            -- square_key (1..196) -> BP_Square_C (all 160 squares)
    self.square_actor_xy = {}    -- obj_key(square) -> { x, y }
    self.piece_actors = {}       -- logical piece.id -> BP_Piece_C
    self.actor_piece_id = {}     -- obj_key(piece_actor) -> logical piece.id
    self.highlighted_keys = {}   -- currently highlighted BP_Square_C keys
    self.selected_piece_id = nil -- local player's currently selected logical piece id
    self.selected_legal = {}     -- cached legal moves for selected_piece_id
    self.is_built = false
    self.rebuilding = false
    return self
end

--- Clear references and destroy actors spawned by our mod (leaves vanilla center squares intact).
function BoardBridge:cleanup_spawned()
    self:clear_highlights()
    for _, actor in pairs(self.piece_actors) do
        if Compat.is_valid(actor) then
            Compat.call(actor, "K2_DestroyActor")
        end
    end
    self.piece_actors = {}
    self.actor_piece_id = {}

    for _, sq in ipairs(self.spawned_squares) do
        if Compat.is_valid(sq) then
            Compat.call(sq, "K2_DestroyActor")
        end
    end
    self.spawned_squares = {}

    -- Restore center square transforms if they were scaled for fit_table
    if self.frame then
        for key, sq in pairs(self.orig_squares) do
            if Compat.is_valid(sq) then
                local x, y = Geometry.key_to_xy(key)
                local wpos = Geometry.square_to_world(self.frame, x, y, "expand")
                Compat.set_actor_location(sq, wpos, true)
                Compat.set_actor_scale(sq, self.orig_square_scale)
                Compat.set_prop(sq, "OccupiedPiece", nil)
            end
        end
    end

    self.squares = {}
    self.square_actor_xy = {}
    self.selected_piece_id = nil
    self.selected_legal = {}
    self.is_built = false
end

--- Destroy any existing vanilla pieces sitting on the board before populating 4 armies.
function BoardBridge:_clear_vanilla_pieces()
    local piece_short = (self.cfg.overrides and self.cfg.overrides.piece_class_short) or "BP_Piece_C"
    local existing = Compat.find_all(piece_short)
    for _, p in ipairs(existing) do
        -- Learn class & EPieceTypes enum values BEFORE destroying!
        local ptype = Reflection.detect_piece_type(p)
        if ptype then
            local cls = Compat.get_class(p)
            local map = self.cfg.overrides and self.cfg.overrides.piece_class_names
            if cls and map and map[ptype] then
                Reflection._class_cache[map[ptype]] = cls
            end
        end
        Compat.call(p, "K2_DestroyActor")
    end
end

--- Discover the 64 original BP_Square_C actors and fit the world-space coordinate frame.
function BoardBridge:scan_vanilla_board(board)
    self.board = board
    local samples = {}
    local grid_list = Compat.tarray_to_list(Compat.get_prop(board, "Grid"))
    if #grid_list == 0 then
        local sq_short = (self.cfg.overrides and self.cfg.overrides.square_class_short) or "BP_Square_C"
        grid_list = Compat.find_all(sq_short)
    end

    -- Ignore any squares we previously spawned
    local spawned_lookup = {}
    for _, sq in ipairs(self.spawned_squares) do
        local k = Compat.obj_key(sq)
        if k then spawned_lookup[k] = true end
    end

    local raw_squares = {}
    for _, sq in ipairs(grid_list) do
        if Compat.is_valid(sq) and not spawned_lookup[Compat.obj_key(sq)] then
            local pos = Compat.get_prop(sq, "Position")
            local loc = Compat.get_actor_location(sq)
            if pos and loc then
                raw_squares[#raw_squares + 1] = sq
                samples[#samples + 1] = {
                    sq = sq,
                    vx = pos.X or 0,
                    vy = pos.Y or 0,
                    wx = loc.X,
                    wy = loc.Y,
                    wz = loc.Z,
                }
            end
        end
    end

    if #samples < 4 then
        Compat.warn("scan_vanilla_board: found only %d valid BP_Square_C actors (need >= 4)", #samples)
        return false
    end

    local frame = Geometry.fit_world_frame(samples)
    if not frame then
        Compat.warn("scan_vanilla_board: could not fit affine world frame from %d squares", #samples)
        return false
    end
    self.frame = frame

    -- Sample baseline scale & piece height from board/squares
    self.orig_square_scale = Compat.get_actor_scale(samples[1].sq)
    local bp_scale = Compat.get_prop(board, "PieceScale")
    if bp_scale and type(bp_scale.X) == "number" and bp_scale.X > 0 then
        self.orig_piece_scale = { X = bp_scale.X, Y = bp_scale.Y, Z = bp_scale.Z }
    else
        local any_piece = Compat.find_first((self.cfg.overrides and self.cfg.overrides.piece_class_short) or "BP_Piece_C")
        if Compat.is_valid(any_piece) then
            self.orig_piece_scale = Compat.get_actor_scale(any_piece)
        else
            self.orig_piece_scale = { X = 1, Y = 1, Z = 1 }
        end
    end
    local ph = Compat.get_prop(board, "PieceHeight")
    self.piece_height_offset = (type(ph) == "number") and ph or 0.0

    -- Index the 64 vanilla squares into center region (3..10, 3..10)
    self.orig_squares = {}
    for _, s in ipairs(samples) do
        local norm_vx = math.floor(s.vx - frame.min_vx + 0.5)
        local norm_vy = math.floor(s.vy - frame.min_vy + 0.5)
        if norm_vx >= 0 and norm_vx < 8 and norm_vy >= 0 and norm_vy < 8 then
            local cx, cy = Geometry.vanilla_to_cross(norm_vx, norm_vy)
            self.orig_squares[Geometry.square_key(cx, cy)] = s.sq
        end
    end

    Compat.info("Scanned vanilla board: %d squares, step=%.1f, yaw=%.1f deg, center=(%.1f, %.1f, %.1f)",
        #samples, frame.step_avg, frame.yaw_deg, frame.center.X, frame.center.Y, frame.center.Z)
    return true
end

--- Compute the world position where a piece stands on square `(x, y)`.
function BoardBridge:_piece_world_pos(x, y, layout_scale)
    local key = Geometry.square_key(x, y)
    local sq = self.squares[key]
    if Compat.is_valid(sq) then
        local mp = Compat.get_prop(sq, "MovePoint")
        if Compat.is_valid(mp) then
            local ok, mp_loc = Compat.call(mp, "K2_GetComponentLocation")
            if ok and mp_loc then
                return { X = mp_loc.X, Y = mp_loc.Y, Z = mp_loc.Z + self.piece_height_offset * layout_scale }
            end
        end
        local sloc = Compat.get_actor_location(sq)
        if sloc then
            return { X = sloc.X, Y = sloc.Y, Z = sloc.Z + self.piece_height_offset * layout_scale }
        end
    end
    local wpos = Geometry.square_to_world(self.frame, x, y, self.cfg.board_layout)
    wpos.Z = wpos.Z + self.piece_height_offset * layout_scale
    return wpos
end

--- Build the full 160-square cross board and spawn actors for all logical pieces in `game`.
function BoardBridge:build_from_game(board, game)
    if self.rebuilding or not Compat.is_valid(board) then
        return false
    end
    self.rebuilding = true

    -- Clean up previous 4P actors if re-building
    if self.is_built then
        self:cleanup_spawned()
    end

    -- Scan vanilla board (if first build, new board, or cached center squares went stale)
    local has_valid_center = false
    for _, sq in pairs(self.orig_squares) do
        if Compat.is_valid(sq) then
            has_valid_center = true
            break
        end
    end
    if not self.frame or self.board ~= board or not has_valid_center then
        local ok_scan = self:scan_vanilla_board(board)
        if not ok_scan then
            self.rebuilding = false
            return false
        end
    end

    -- Cache piece subclasses before destroying vanilla 32 pieces
    local world = Compat.get_world(board)
    if not Compat.is_valid(world) then
        Compat.warn("build_from_game: GetWorld() invalid")
        self.rebuilding = false
        return false
    end

    local sq_short = (self.cfg.overrides and self.cfg.overrides.square_class_short) or "BP_Square_C"
    local sq_cls = Reflection.find_class(sq_short)
    self:_clear_vanilla_pieces()

    local layout = self.cfg.board_layout or "fit_table"
    local scale_factor = (layout == "fit_table") and (8.0 / 14.0) or 1.0
    local tile_z_lift = (layout == "fit_table") and 1.2 or 0.0
    local target_sq_scale = {
        X = self.orig_square_scale.X * scale_factor,
        Y = self.orig_square_scale.Y * scale_factor,
        Z = self.orig_square_scale.Z,
    }
    local sq_rot = { Pitch = 0, Yaw = self.frame.yaw_deg, Roll = 0 }
    local mat_params = self.cfg.overrides and self.cfg.overrides.material_color_params

    local function style_square_tile(sq_actor, is_light, force_visible)
        if not Compat.is_valid(sq_actor) then return end
        if force_visible then
            local sm = Compat.get_prop(sq_actor, "StaticMesh")
            if Compat.is_valid(sm) then
                Compat.call(sm, "SetHiddenInGame", false, false)
                Compat.call(sm, "SetVisibility", true, false)
            end
            Compat.call(sq_actor, "SetActorHiddenInGame", false)
            local tile_col = is_light and self.cfg.wing_light_color or self.cfg.wing_dark_color
            Reflection.tint_actor_meshes(sq_actor, tile_col, mat_params, true)
        end
    end

    -- 1. Place/position all 160 squares (reuse 64 center, spawn 96 wings)
    self.squares = {}
    self.square_actor_xy = {}
    local spawned_count = 0

    for _, info in ipairs(Geometry.all_squares()) do
        local wpos = Geometry.square_to_world(self.frame, info.x, info.y, layout)
        wpos.Z = wpos.Z + tile_z_lift
        local sq = self.orig_squares[info.key]

        if Compat.is_valid(sq) then
            Compat.set_actor_location(sq, wpos, true)
            Compat.set_actor_scale(sq, target_sq_scale)
            -- In fit_table, paint visible 14x14 checkerboard tiles over the vanilla 8x8 surface
            style_square_tile(sq, info.is_light, layout == "fit_table")
        elseif Compat.is_valid(sq_cls) then
            sq = Compat.spawn_actor(world, sq_cls, wpos, sq_rot)
            if Compat.is_valid(sq) then
                Compat.set_actor_scale(sq, target_sq_scale)
                Compat.call(sq, "SetActorEnableCollision", true)
                style_square_tile(sq, info.is_light, true)
                self.spawned_squares[#self.spawned_squares + 1] = sq
                spawned_count = spawned_count + 1
            end
        end

        if Compat.is_valid(sq) then
            Compat.set_prop(sq, "Position", { X = info.x, Y = info.y })
            Compat.set_prop(sq, "OccupiedPiece", nil)
            Compat.set_prop(sq, "Selected", false)
            Compat.set_prop(sq, "BlackSelected", false)
            self.squares[info.key] = sq
            local sk = Compat.obj_key(sq)
            if sk then
                self.square_actor_xy[sk] = { x = info.x, y = info.y }
            end
        end
    end

    -- 2. Spawn all logical pieces from `game`
    local piece_count = 0
    for _, piece in pairs(game.pieces) do
        local actor = self:spawn_piece_actor(world, piece, scale_factor)
        if Compat.is_valid(actor) then
            piece_count = piece_count + 1
        end
    end

    -- 3. Disable vanilla 2-player king auto-win checks so 4-player rules stay in charge
    Compat.set_prop(board, "WhiteKingCount", 2)
    Compat.set_prop(board, "BlackKingCount", 2)
    Compat.set_prop(board, "GameOverFlag", false)
    Compat.set_prop(board, "TieFlag", false)

    self.is_built = true
    self.rebuilding = false
    Compat.info("Built 14x14 cross board (%s): %d wing squares spawned, %d pieces placed",
        layout, spawned_count, piece_count)
    return true
end

--- Spawn and tint one BP_Piece_C actor matching logical `piece`.
function BoardBridge:spawn_piece_actor(world, piece, scale_factor)
    scale_factor = scale_factor or ((self.cfg.board_layout == "fit_table") and (8.0 / 14.0) or 1.0)
    local cls = Reflection.find_piece_class(piece.type, self.cfg.overrides)
    if not Compat.is_valid(cls) then
        Compat.warn("spawn_piece_actor: missing UClass for piece type '%s'", tostring(piece.type))
        return nil
    end

    local pos = self:_piece_world_pos(piece.x, piece.y, scale_factor)
    local yaw = Geometry.seat_piece_yaw(self.frame, piece.move_seat or piece.seat)
    local actor = Compat.spawn_actor(world, cls, pos, { Pitch = 0, Yaw = yaw, Roll = 0 })
    if not Compat.is_valid(actor) then
        return nil
    end

    Compat.set_actor_scale(actor, {
        X = self.orig_piece_scale.X * scale_factor,
        Y = self.orig_piece_scale.Y * scale_factor,
        Z = self.orig_piece_scale.Z * scale_factor,
    })

    local sq = self.squares[Geometry.square_key(piece.x, piece.y)]
    local sinfo = Constants.SEATS[piece.seat]
    Compat.set_prop(actor, "Black", sinfo.is_vanilla_black)
    Compat.call(actor, "OnRep_Black")
    Compat.set_prop(actor, "BSide", piece.bside == true)
    if piece.bside then
        Compat.call(actor, "OnRep_BSide")
    end
    Compat.set_prop(actor, "HasMoved", piece.has_moved == true)
    Compat.set_prop(actor, "BoardSquare", sq)
    Compat.set_prop(actor, "Selected", false)

    local learned_enum = Reflection.get_learned_piece_enum(piece.type)
    if learned_enum ~= nil then
        Compat.set_prop(actor, "PieceType", learned_enum)
    end
    if Compat.is_valid(sq) then
        Compat.set_prop(sq, "OccupiedPiece", actor)
    end
    if piece.bside then
        Compat.call(actor, "SetShinyOnAllMaterials", true)
    end

    self:apply_piece_tint(actor, piece.seat, piece.dead)

    piece.actor = actor
    self.piece_actors[piece.id] = actor
    local ak = Compat.obj_key(actor)
    if ak then
        self.actor_piece_id[ak] = piece.id
    end
    return actor
end

--- Apply the seat's RGBA tint (or grey dead-blocker color) to a BP_Piece_C actor.
function BoardBridge:apply_piece_tint(actor, seat_id, is_dead)
    if not Compat.is_valid(actor) then return end
    local rgba
    if is_dead then
        rgba = self.cfg.dead_piece_color
    else
        rgba = (self.cfg.seat_colors and self.cfg.seat_colors[seat_id]) or Constants.SEATS[seat_id].default_color
    end
    local params = self.cfg.overrides and self.cfg.overrides.material_color_params
    -- Keep native white/black textures on living White (1) & Black (4) pieces when native material
    -- lacks color params; switch Blue (2), Red (3), and dead grey blockers to BasicShapeMaterial so
    -- all 3-4 armies are unmistakably distinct in-game.
    local need_distinct = (is_dead == true) or (seat_id == 2) or (seat_id == 3)
    Reflection.tint_actor_meshes(actor, rgba, params, need_distinct)
end

--- Reconcile UE4 piece actors incrementally from a `ChessRules:apply_move` result record.
function BoardBridge:sync_move_result(game, result)
    if not self.is_built or not result then return end
    local layout_scale = (self.cfg.board_layout == "fit_table") and (8.0 / 14.0) or 1.0
    local world = Compat.get_world(self.board)

    -- 1. Remove destroyed pieces
    for _, pid in ipairs(result.removed_ids or {}) do
        self:destroy_piece_actor(pid)
    end

    -- 2. Move surviving pieces (including castling rook)
    for _, mv in ipairs(result.moved or {}) do
        local p = game:get_piece_by_id(mv.id)
        local actor = self.piece_actors[mv.id]
        local old_sq = self.squares[Geometry.square_key(mv.from_x, mv.from_y)]
        local new_sq = self.squares[Geometry.square_key(mv.to_x, mv.to_y)]
        if Compat.is_valid(old_sq) and Compat.get_prop(old_sq, "OccupiedPiece") == actor then
            Compat.set_prop(old_sq, "OccupiedPiece", nil)
        end
        if p and Compat.is_valid(actor) then
            local wpos = self:_piece_world_pos(mv.to_x, mv.to_y, layout_scale)
            Compat.set_actor_location(actor, wpos, true)
            Compat.set_prop(actor, "BoardSquare", new_sq)
            Compat.set_prop(actor, "HasMoved", true)
            if Compat.is_valid(new_sq) then
                Compat.set_prop(new_sq, "OccupiedPiece", actor)
            end
        end
    end

    -- 3. Handle pawn promotion (swap mesh actor to promoted piece class)
    if result.promoted and Compat.is_valid(world) then
        local p = game:get_piece_by_id(result.promoted.id)
        if p then
            self:destroy_piece_actor(p.id)
            self:spawn_piece_actor(world, p, layout_scale)
        end
    end

    -- 4. Handle seat eliminations (dead blockers tint / removal / commandeer re-tint!)
    for _, elim in ipairs(result.eliminations or {}) do
        self:sync_elimination(game, elim)
    end

    -- 5. Sync vanilla turn booleans so HUD / audio / animations stay sane
    self:sync_board_turn_flags(game)
end

function BoardBridge:sync_elimination(game, elim)
    if not elim then return end
    for _, pid in ipairs(elim.removed_ids or {}) do
        self:destroy_piece_actor(pid)
    end
    for _, pid in ipairs(elim.dead_ids or {}) do
        local actor = self.piece_actors[pid]
        if Compat.is_valid(actor) then
            self:apply_piece_tint(actor, elim.seat, true)
        end
    end
    for _, pid in ipairs(elim.commandeered_ids or {}) do
        local p = game:get_piece_by_id(pid)
        local actor = self.piece_actors[pid]
        if p and Compat.is_valid(actor) then
            Compat.set_prop(actor, "Black", Constants.SEATS[p.seat].is_vanilla_black)
            self:apply_piece_tint(actor, p.seat, false)
        end
    end
end

function BoardBridge:destroy_piece_actor(piece_id)
    local actor = self.piece_actors[piece_id]
    if Compat.is_valid(actor) then
        local sq = Compat.get_prop(actor, "BoardSquare")
        if Compat.is_valid(sq) and Compat.get_prop(sq, "OccupiedPiece") == actor then
            Compat.set_prop(sq, "OccupiedPiece", nil)
        end
        local ak = Compat.obj_key(actor)
        if ak then self.actor_piece_id[ak] = nil end
        Compat.call(actor, "K2_DestroyActor")
    end
    self.piece_actors[piece_id] = nil
end

--- Full visual resync against an arbitrary `game` snapshot (used after client receives SYNC).
function BoardBridge:full_resync(game)
    if not self.is_built or not Compat.is_valid(self.board) then return end
    local world = Compat.get_world(self.board)
    local layout_scale = (self.cfg.board_layout == "fit_table") and (8.0 / 14.0) or 1.0

    -- Clear OccupiedPiece on all squares
    for _, sq in pairs(self.squares) do
        if Compat.is_valid(sq) then
            Compat.set_prop(sq, "OccupiedPiece", nil)
        end
    end

    -- Destroy actors for pieces no longer in game, or whose type changed (promotion)
    for pid, actor in pairs(self.piece_actors) do
        local p = game:get_piece_by_id(pid)
        if not p or not Compat.is_valid(actor) or Reflection.detect_piece_type(actor) ~= p.type then
            self:destroy_piece_actor(pid)
        end
    end

    -- Spawn missing actors and snap existing ones into exact positions/tints
    for pid, p in pairs(game.pieces) do
        local actor = self.piece_actors[pid]
        if not Compat.is_valid(actor) and Compat.is_valid(world) then
            actor = self:spawn_piece_actor(world, p, layout_scale)
        elseif Compat.is_valid(actor) then
            local sq = self.squares[Geometry.square_key(p.x, p.y)]
            Compat.set_actor_location(actor, self:_piece_world_pos(p.x, p.y, layout_scale), true)
            Compat.set_prop(actor, "BoardSquare", sq)
            Compat.set_prop(actor, "HasMoved", p.has_moved == true)
            Compat.set_prop(actor, "Black", Constants.SEATS[p.seat].is_vanilla_black)
            if Compat.is_valid(sq) then
                Compat.set_prop(sq, "OccupiedPiece", actor)
            end
            self:apply_piece_tint(actor, p.seat, p.dead)
            p.actor = actor
        end
    end

    self:sync_board_turn_flags(game)
end

function BoardBridge:sync_board_turn_flags(game)
    if not Compat.is_valid(self.board) or not game then return end
    local is_white_like = (game.turn == 1 or game.turn == 3)
    Compat.set_prop(self.board, "NobodyTurn", game.game_over == true)
    Compat.set_prop(self.board, "WhiteTurn", (not game.game_over) and is_white_like)
    Compat.set_prop(self.board, "BlackTurn", (not game.game_over) and (not is_white_like))
    -- Prevent vanilla 2-player king count trigger
    if not game.game_over then
        Compat.set_prop(self.board, "WhiteKingCount", math.max(1, game:count_kings(1) + game:count_kings(3)))
        Compat.set_prop(self.board, "BlackKingCount", math.max(1, game:count_kings(2) + game:count_kings(4)))
    end
end

--- Position a seat's BP_Player_C camera overlooking its side of the 14x14 cross board.
function BoardBridge:position_camera_for_seat(player_pawn, seat_id)
    if not self.frame or not Compat.is_valid(player_pawn) then return end
    local loc, rot = Geometry.seat_camera_transform(self.frame, seat_id, self.cfg.board_layout, self.cfg.camera)
    Compat.set_actor_location(player_pawn, loc, true)
    Compat.set_actor_rotation(player_pawn, rot)
    local cam = Compat.get_prop(player_pawn, "Camera")
    if Compat.is_valid(cam) then
        Compat.call(cam, "K2_SetWorldRotation", rot, false, {}, true)
    end
end

--- Update all human players' cameras (4 sides in Online, or active human seat in Hot-seat).
function BoardBridge:update_cameras(session_mgr, active_turn)
    if not self.frame or not session_mgr then return end
    if session_mgr.is_online then
        for s = 1, 4 do
            local slot = session_mgr.seats[s]
            if slot and Compat.is_valid(slot.player_pawn) then
                self:position_camera_for_seat(slot.player_pawn, s)
            end
        end
    else
        local target_seat = session_mgr.local_seat
        if self.cfg.hotseat_auto_rotate_camera and active_turn and not session_mgr:is_seat_bot(active_turn) then
            target_seat = active_turn
        end
        local pc = Reflection.get_local_player_controller()
        local pawn = pc and (Compat.get_prop(pc, "AcknowledgedPawn") or select(2, Compat.call(pc, "K2_GetPawn"))) or nil
        if not Compat.is_valid(pawn) and session_mgr.seats[1] then
            pawn = session_mgr.seats[1].player_pawn
        end
        if Compat.is_valid(pawn) then
            self:position_camera_for_seat(pawn, target_seat)
        end
    end
end

--- Resolve logical (x, y) from a hovered/clicked BP_Square_C actor.
function BoardBridge:get_square_xy(square_actor)
    if not Compat.is_valid(square_actor) then return nil, nil end
    local sk = Compat.obj_key(square_actor)
    if sk and self.square_actor_xy[sk] then
        return self.square_actor_xy[sk].x, self.square_actor_xy[sk].y
    end
    local pos = Compat.get_prop(square_actor, "Position")
    if pos then
        local x, y = math.floor((pos.X or -1) + 0.5), math.floor((pos.Y or -1) + 0.5)
        if Geometry.is_valid_square(x, y) then
            return x, y
        end
    end
    return nil, nil
end

function BoardBridge:get_square_actor(x, y)
    return self.squares[Geometry.square_key(x, y)]
end

function BoardBridge:get_piece_actor(piece_id)
    return self.piece_actors[piece_id]
end

function BoardBridge:clear_highlights()
    for _, key in ipairs(self.highlighted_keys) do
        local sq = self.squares[key]
        if Compat.is_valid(sq) then
            Compat.call(sq, "Unselect")
            Compat.set_prop(sq, "Selected", false)
            Compat.set_prop(sq, "BlackSelected", false)
        end
    end
    self.highlighted_keys = {}

    if self.selected_piece_id then
        local old_actor = self.piece_actors[self.selected_piece_id]
        if Compat.is_valid(old_actor) then
            Compat.call(old_actor, "DeactivateHighlight")
            Compat.set_prop(old_actor, "Selected", false)
        end
    end
    self.selected_piece_id = nil
    self.selected_legal = {}
end

--- Highlight all legal moves for `piece` on the 14x14 BP_Square_C actors.
function BoardBridge:select_and_highlight(game, piece)
    self:clear_highlights()
    if not piece or piece.dead then return {} end

    local legal = game:get_legal_moves_for_piece(piece)
    self.selected_piece_id = piece.id
    self.selected_legal = legal

    local p_actor = self.piece_actors[piece.id]
    if Compat.is_valid(p_actor) then
        Compat.set_prop(p_actor, "Selected", true)
        Compat.call(p_actor, "ActivateHighlight", 0)
    end

    local white_style = (piece.seat == 1 or piece.seat == 3)
    for _, m in ipairs(legal) do
        local key = Geometry.square_key(m.to_x, m.to_y)
        local sq = self.squares[key]
        if Compat.is_valid(sq) then
            Compat.call(sq, "SelectColor", white_style)
            Compat.set_prop(sq, "Selected", true)
            self.highlighted_keys[#self.highlighted_keys + 1] = key
        end
    end
    return legal
end

--- Handle a click on `square_actor` by `seat_id`.
-- Returns `"selected"`, `"deselected"`, or `"move", move_table`.
function BoardBridge:handle_square_click(game, seat_id, square_actor)
    if not game or game.game_over or seat_id ~= game.turn then
        self:clear_highlights()
        return "ignored", nil
    end

    local tx, ty = self:get_square_xy(square_actor)
    if not tx then
        self:clear_highlights()
        return "deselected", nil
    end

    -- 1. If a piece is already selected, check if (tx, ty) is a legal destination
    if self.selected_piece_id then
        for _, m in ipairs(self.selected_legal) do
            if m.to_x == tx and m.to_y == ty then
                self:clear_highlights()
                return "move", m
            end
        end
    end

    -- 2. Otherwise check if clicking one of `seat_id`'s own living pieces
    local occ = game:get_piece_at(tx, ty)
    if occ and not occ.dead and occ.seat == seat_id then
        if self.selected_piece_id == occ.id then
            self:clear_highlights()
            return "deselected", nil
        end
        self:select_and_highlight(game, occ)
        return "selected", occ
    end

    self:clear_highlights()
    return "deselected", nil
end

return BoardBridge
