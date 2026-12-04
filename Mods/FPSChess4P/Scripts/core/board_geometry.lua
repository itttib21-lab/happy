-- Pure geometry helpers for the 14x14 four-player cross chess board (160 playable squares)
-- Coordinates are 0-indexed: x in [0..13] (West->East), y in [0..13] (South->North).

local Constants = require("core.constants")

local Geometry = {}

local SIZE = Constants.BOARD_SIZE       -- 14
local CUT = Constants.CORNER_CUT        -- 3
local OFFSET = Constants.CENTER_OFFSET  -- 3 (original 8x8 -> 3..10)

--- Check whether (x, y) is one of the 160 playable squares on the 14x14 cross.
function Geometry.is_valid_square(x, y)
    if type(x) ~= "number" or type(y) ~= "number" then
        return false
    end
    if x < 0 or x >= SIZE or y < 0 or y >= SIZE then
        return false
    end
    if x ~= math.floor(x) or y ~= math.floor(y) then
        return false
    end
    local in_west  = x < CUT
    local in_east  = x >= SIZE - CUT
    local in_south = y < CUT
    local in_north = y >= SIZE - CUT
    if (in_west or in_east) and (in_south or in_north) then
        return false
    end
    return true
end

--- Unique deterministic integer key for square (x, y) in [1..196].
function Geometry.square_key(x, y)
    return y * SIZE + x + 1
end

--- Convert integer key back to (x, y).
function Geometry.key_to_xy(key)
    local zero = key - 1
    local x = zero % SIZE
    local y = math.floor(zero / SIZE)
    return x, y
end

--- Check whether (x, y) belongs to the original central 8x8 board (3..10, 3..10).
function Geometry.is_center_square(x, y)
    return x >= OFFSET and x < OFFSET + 8 and y >= OFFSET and y < OFFSET + 8
end

--- Identify which wing a square belongs to ("center", "south", "west", "north", "east", or nil).
function Geometry.square_region(x, y)
    if not Geometry.is_valid_square(x, y) then
        return nil
    end
    if Geometry.is_center_square(x, y) then
        return "center"
    elseif y < CUT then
        return "south"
    elseif x < CUT then
        return "west"
    elseif y >= SIZE - CUT then
        return "north"
    else
        return "east"
    end
end

--- Checkerboard parity matching standard chess where White's a1=(3,0) is dark and d1=(6,0) is light.
function Geometry.is_light_square(x, y)
    return ((x + y) % 2) == 0
end

--- Convert local 0..7 vanilla 8x8 coordinates into 14x14 coordinates.
function Geometry.vanilla_to_cross(vx, vy)
    return vx + OFFSET, vy + OFFSET
end

--- Convert 14x14 coordinates back to vanilla 0..7 coordinates (or nil if on a wing).
function Geometry.cross_to_vanilla(x, y)
    if not Geometry.is_center_square(x, y) then
        return nil, nil
    end
    return x - OFFSET, y - OFFSET
end

--- Rotate a point (x, y) clockwise by `steps` * 90 degrees around the board center (6.5, 6.5).
-- Seat 1 (South) = 0 steps
-- Seat 2 (West)  = 1 step CW
-- Seat 3 (North) = 2 steps CW
-- Seat 4 (East)  = 3 steps CW
function Geometry.rotate_cw(x, y, steps)
    local s = steps % 4
    local rx, ry = x, y
    for _ = 1, s do
        rx, ry = ry, (SIZE - 1) - rx
    end
    return rx, ry
end

--- Transform a seat-relative coordinate (file_idx 0..7 left-to-right, rank_idx 0..13 back-to-front)
-- into global (x, y) on the 14x14 board.
function Geometry.seat_local_to_global(seat_id, file_idx, rank_idx)
    local sx = OFFSET + file_idx
    local sy = rank_idx
    return Geometry.rotate_cw(sx, sy, seat_id - 1)
end

--- Distance in ranks a square (x, y) has advanced from `seat_id`'s own back rank (0..13).
function Geometry.rank_distance_for_seat(seat_id, x, y)
    if seat_id == 1 then
        return y
    elseif seat_id == 2 then
        return x
    elseif seat_id == 3 then
        return (SIZE - 1) - y
    elseif seat_id == 4 then
        return (SIZE - 1) - x
    end
    return 0
end

--- Return algebraic-style label for logging/HUD (files a..n, ranks 1..14).
function Geometry.square_label(x, y)
    local file_char = string.char(string.byte("a") + x)
    return file_char .. tostring(y + 1)
end

--- Parse algebraic-style label ("d1" .. "n11") into (x, y) or nil.
function Geometry.parse_label(label)
    if type(label) ~= "string" then
        return nil, nil
    end
    local f, r = label:lower():match("^([a-n])(%d%d?)$")
    if not f or not r then
        return nil, nil
    end
    local x = string.byte(f) - string.byte("a")
    local y = tonumber(r) - 1
    if not Geometry.is_valid_square(x, y) then
        return nil, nil
    end
    return x, y
end

--- Return ordered array of all 160 playable { x, y, key, region, is_light } records.
function Geometry.all_squares()
    local list = {}
    for y = 0, SIZE - 1 do
        for x = 0, SIZE - 1 do
            if Geometry.is_valid_square(x, y) then
                list[#list + 1] = {
                    x = x,
                    y = y,
                    key = Geometry.square_key(x, y),
                    region = Geometry.square_region(x, y),
                    is_light = Geometry.is_light_square(x, y),
                }
            end
        end
    end
    return list
end

--- Return only the 96 wing squares that need to be spawned around the 64 vanilla squares.
function Geometry.wing_squares()
    local list = {}
    for y = 0, SIZE - 1 do
        for x = 0, SIZE - 1 do
            if Geometry.is_valid_square(x, y) and not Geometry.is_center_square(x, y) then
                list[#list + 1] = {
                    x = x,
                    y = y,
                    key = Geometry.square_key(x, y),
                    region = Geometry.square_region(x, y),
                    is_light = Geometry.is_light_square(x, y),
                }
            end
        end
    end
    return list
end

--- Manhattan / Chebyshev distance helpers.
function Geometry.chebyshev_dist(x1, y1, x2, y2)
    return math.max(math.abs(x1 - x2), math.abs(y1 - y2))
end

function Geometry.sq_dist(x1, y1, x2, y2)
    local dx = x1 - x2
    local dy = y1 - y2
    return dx * dx + dy * dy
end

--- Fit an affine world-space frame { center, basis_x, basis_y, z, yaw_deg, step_len }
-- from observed vanilla 8x8 square samples: array of { vx, vy, wx, wy, wz }.
-- Works regardless of board scale, rotation, or 0-based vs 1-based Position indexing!
function Geometry.fit_world_frame(samples)
    if not samples or #samples < 2 then
        return nil
    end

    local min_vx, max_vx = math.huge, -math.huge
    local min_vy, max_vy = math.huge, -math.huge
    local by_coord = {}
    local sum_x, sum_y, sum_z = 0, 0, 0

    for _, s in ipairs(samples) do
        local vx = math.floor(s.vx + 0.5)
        local vy = math.floor(s.vy + 0.5)
        if vx < min_vx then min_vx = vx end
        if vx > max_vx then max_vx = vx end
        if vy < min_vy then min_vy = vy end
        if vy > max_vy then max_vy = vy end
        by_coord[vx .. ":" .. vy] = s
        sum_x = sum_x + s.wx
        sum_y = sum_y + s.wy
        sum_z = sum_z + s.wz
    end

    -- Average adjacent (+1, 0) and (0, +1) step vectors for high numerical stability
    local dx_sum_x, dx_sum_y, dx_count = 0, 0, 0
    local dy_sum_x, dy_sum_y, dy_count = 0, 0, 0
    for _, s in ipairs(samples) do
        local vx = math.floor(s.vx + 0.5)
        local vy = math.floor(s.vy + 0.5)
        local nx = by_coord[(vx + 1) .. ":" .. vy]
        if nx then
            dx_sum_x = dx_sum_x + (nx.wx - s.wx)
            dx_sum_y = dx_sum_y + (nx.wy - s.wy)
            dx_count = dx_count + 1
        end
        local ny = by_coord[vx .. ":" .. (vy + 1)]
        if ny then
            dy_sum_x = dy_sum_x + (ny.wx - s.wx)
            dy_sum_y = dy_sum_y + (ny.wy - s.wy)
            dy_count = dy_count + 1
        end
    end

    if dx_count == 0 or dy_count == 0 then
        return nil
    end

    local bx = { x = dx_sum_x / dx_count, y = dx_sum_y / dx_count }
    local by = { x = dy_sum_x / dy_count, y = dy_sum_y / dy_count }
    local n = #samples
    local center_x = sum_x / n
    local center_y = sum_y / n
    local center_z = sum_z / n

    local step_x = math.sqrt(bx.x * bx.x + bx.y * bx.y)
    local step_y = math.sqrt(by.x * by.x + by.y * by.y)
    local yaw_rad = math.atan(bx.y, bx.x)

    return {
        min_vx = min_vx,
        min_vy = min_vy,
        max_vx = max_vx,
        max_vy = max_vy,
        center = { X = center_x, Y = center_y, Z = center_z },
        basis_x = bx,
        basis_y = by,
        step_x = step_x,
        step_y = step_y,
        step_avg = (step_x + step_y) * 0.5,
        yaw_deg = math.deg(yaw_rad),
    }
end

--- Compute world position { X, Y, Z } for 14x14 square (x, y) given fitted frame and layout mode.
--   "expand":    scale_factor = 1.0 (center 8x8 stays at exact original positions, wings extend outward)
--   "fit_table": scale_factor = 8/14 (entire 14x14 fits inside original 8x8 footprint)
function Geometry.square_to_world(frame, x, y, layout_mode)
    local scale = (layout_mode == "fit_table") and (8.0 / 14.0) or 1.0
    local half = (SIZE - 1) * 0.5 -- 6.5
    local rel_x = (x - half) * scale
    local rel_y = (y - half) * scale
    return {
        X = frame.center.X + rel_x * frame.basis_x.x + rel_y * frame.basis_y.x,
        Y = frame.center.Y + rel_x * frame.basis_x.y + rel_y * frame.basis_y.y,
        Z = frame.center.Z,
    }, scale
end

--- Compute ideal board-view camera location & rotator for a given seat (1..4).
function Geometry.seat_camera_transform(frame, seat_id, layout_mode, cam_cfg)
    local seat = Constants.SEATS[seat_id]
    local scale = (layout_mode == "fit_table") and (8.0 / 14.0) or 1.0
    local dist_mult = (cam_cfg and cam_cfg.distance_scale) or 1.45
    local height_mult = (cam_cfg and cam_cfg.height_scale) or 1.38
    local pitch = (cam_cfg and cam_cfg.pitch_deg) or -52.0

    -- Base distance covers half board + comfortable framing behind own back rank
    local base_radius = frame.step_avg * 7.8 * scale * dist_mult
    local height = frame.step_avg * 8.2 * scale * height_mult

    -- Camera stands BEHIND the seat's back rank (opposite its forward vector)
    local fx_world = seat.forward.x * frame.basis_x.x + seat.forward.y * frame.basis_y.x
    local fy_world = seat.forward.x * frame.basis_x.y + seat.forward.y * frame.basis_y.y
    local flen = math.sqrt(fx_world * fx_world + fy_world * fy_world)
    if flen < 1e-6 then flen = 1 end
    fx_world = fx_world / flen
    fy_world = fy_world / flen

    local loc = {
        X = frame.center.X - fx_world * base_radius,
        Y = frame.center.Y - fy_world * base_radius,
        Z = frame.center.Z + height,
    }
    local look_yaw = math.deg(math.atan(fy_world, fx_world))
    local rot = {
        Pitch = pitch,
        Yaw = look_yaw,
        Roll = 0.0,
    }
    return loc, rot
end

--- Compute world-space facing yaw (degrees) for a piece belonging to `seat_id`.
function Geometry.seat_piece_yaw(frame, seat_id)
    local seat = Constants.SEATS[seat_id]
    local fx = seat.forward.x * frame.basis_x.x + seat.forward.y * frame.basis_y.x
    local fy = seat.forward.x * frame.basis_x.y + seat.forward.y * frame.basis_y.y
    return math.deg(math.atan(fy, fx))
end

return Geometry
