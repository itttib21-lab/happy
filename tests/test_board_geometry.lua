local Geometry = require("core.board_geometry")

local M = {}

function M.run(T)
    T.test("exact 160 playable squares and 36 removed corner squares", function()
        local all = Geometry.all_squares()
        local wings = Geometry.wing_squares()
        T.assert_eq(#all, 160, "total playable squares")
        T.assert_eq(#wings, 96, "wing squares to spawn")

        local region_counts = { center = 0, south = 0, west = 0, north = 0, east = 0 }
        for _, sq in ipairs(all) do
            region_counts[sq.region] = region_counts[sq.region] + 1
        end
        T.assert_eq(region_counts.center, 64, "center 8x8")
        T.assert_eq(region_counts.south, 24, "south 3x8")
        T.assert_eq(region_counts.west, 24, "west 3x8")
        T.assert_eq(region_counts.north, 24, "north 3x8")
        T.assert_eq(region_counts.east, 24, "east 3x8")

        -- Verify four 3x3 corners are invalid
        local invalid = 0
        for y = 0, 13 do
            for x = 0, 13 do
                if not Geometry.is_valid_square(x, y) then
                    invalid = invalid + 1
                end
            end
        end
        T.assert_eq(invalid, 36, "cut corner count")
        T.assert_false(Geometry.is_valid_square(0, 0))
        T.assert_false(Geometry.is_valid_square(2, 2))
        T.assert_false(Geometry.is_valid_square(11, 0))
        T.assert_false(Geometry.is_valid_square(0, 13))
        T.assert_false(Geometry.is_valid_square(13, 13))
        T.assert_false(Geometry.is_valid_square(-1, 5))
        T.assert_false(Geometry.is_valid_square(14, 5))
        T.assert_true(Geometry.is_valid_square(3, 0))
        T.assert_true(Geometry.is_valid_square(0, 3))
    end)

    T.test("square_key and key_to_xy roundtrip uniquely", function()
        local seen = {}
        for _, sq in ipairs(Geometry.all_squares()) do
            T.assert_false(seen[sq.key], "duplicate key")
            seen[sq.key] = true
            local rx, ry = Geometry.key_to_xy(sq.key)
            T.assert_eq(rx, sq.x)
            T.assert_eq(ry, sq.y)
        end
    end)

    T.test("checkerboard parity matches standard chess (a1 dark, d1 light)", function()
        -- White's left corner is (3, 0) -> dark; Queen at (6, 0) -> light
        T.assert_false(Geometry.is_light_square(3, 0), "White a1 dark")
        T.assert_true(Geometry.is_light_square(6, 0), "White queen light")
        T.assert_false(Geometry.is_light_square(7, 0), "White king dark")
    end)

    T.test("90-deg CW rotational symmetry for all 4 seats", function()
        -- White King at file 4, rank 0 -> (7, 0)
        local x1, y1 = Geometry.seat_local_to_global(1, 4, 0)
        local x2, y2 = Geometry.seat_local_to_global(2, 4, 0)
        local x3, y3 = Geometry.seat_local_to_global(3, 4, 0)
        local x4, y4 = Geometry.seat_local_to_global(4, 4, 0)
        T.assert_eq(x1, 7); T.assert_eq(y1, 0)
        T.assert_eq(x2, 0); T.assert_eq(y2, 6)
        T.assert_eq(x3, 6); T.assert_eq(y3, 13)
        T.assert_eq(x4, 13); T.assert_eq(y4, 7)

        -- Full 4 rotations return to original point
        local rx, ry = Geometry.rotate_cw(4, 1, 4)
        T.assert_eq(rx, 4); T.assert_eq(ry, 1)

        -- Back rank distance is 0 for each seat, front pawn rank is 1
        for s = 1, 4 do
            local bx, by = Geometry.seat_local_to_global(s, 0, 0)
            local px, py = Geometry.seat_local_to_global(s, 0, 1)
            local prx, pry = Geometry.seat_local_to_global(s, 0, 7)
            T.assert_eq(Geometry.rank_distance_for_seat(s, bx, by), 0)
            T.assert_eq(Geometry.rank_distance_for_seat(s, px, py), 1)
            T.assert_eq(Geometry.rank_distance_for_seat(s, prx, pry), 7)
        end
    end)

    T.test("algebraic labels roundtrip and reject corners", function()
        local x, y = Geometry.parse_label("d1")
        T.assert_eq(x, 3); T.assert_eq(y, 0)
        T.assert_eq(Geometry.square_label(3, 0), "d1")
        local nx, ny = Geometry.parse_label("a1") -- corner cut!
        T.assert_eq(nx, nil); T.assert_eq(ny, nil)
        local ex, ey = Geometry.parse_label("n11")
        T.assert_eq(ex, 13); T.assert_eq(ey, 10)
    end)

    T.test("fit_world_frame recovers rotated 1-indexed board and expand/fit_table coords", function()
        local samples = {}
        local step = 100.0
        local angle = math.rad(30)
        local ca, sa = math.cos(angle), math.sin(angle)
        local cx, cy, cz = 500.0, -200.0, 80.0
        for vy = 1, 8 do
            for vx = 1, 8 do
                local lx = (vx - 4.5) * step
                local ly = (vy - 4.5) * step
                samples[#samples + 1] = {
                    vx = vx, vy = vy,
                    wx = cx + lx * ca - ly * sa,
                    wy = cy + lx * sa + ly * ca,
                    wz = cz,
                }
            end
        end

        local frame = Geometry.fit_world_frame(samples)
        T.assert_true(frame ~= nil)
        T.assert_eq(frame.min_vx, 1)
        T.assert_eq(frame.min_vy, 1)
        T.assert_near(frame.center.X, cx, 1e-3)
        T.assert_near(frame.center.Y, cy, 1e-3)
        T.assert_near(frame.center.Z, cz, 1e-3)
        T.assert_near(frame.step_avg, step, 1e-3)
        T.assert_near(frame.yaw_deg, 30.0, 1e-3)

        -- Center square (3, 3) in expand mode must match vanilla (1, 1)
        local p_exp, s_exp = Geometry.square_to_world(frame, 3, 3, "expand")
        T.assert_near(s_exp, 1.0)
        T.assert_near(p_exp.X, samples[1].wx, 1e-3)
        T.assert_near(p_exp.Y, samples[1].wy, 1e-3)

        -- In fit_table mode, outer edge sits within the original 8x8 span
        local p_fit, s_fit = Geometry.square_to_world(frame, 0, 6, "fit_table")
        T.assert_near(s_fit, 8.0 / 14.0)
        local dist = math.sqrt((p_fit.X - cx)^2 + (p_fit.Y - cy)^2)
        T.assert_true(dist < 4.0 * step, "fit_table outer square fits inside 8x8 footprint")

        -- 4 cameras surround center on 4 distinct sides
        for s = 1, 4 do
            local loc, rot = Geometry.seat_camera_transform(frame, s, "expand", {})
            T.assert_true(loc.Z > cz, "camera above board")
            T.assert_true(rot.Pitch < 0, "camera looks down")
        end
    end)
end

return M
