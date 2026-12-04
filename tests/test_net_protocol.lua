local NetProtocol = require("core.net_protocol")
local ChessRules = require("core.chess_rules")
local Config = require("config")

local M = {}

function M.run(T)
    T.test("normal player chat is ignored by is_protocol_message and decode", function()
        T.assert_false(NetProtocol.is_protocol_message("GG nice shot!"))
        T.assert_false(NetProtocol.is_protocol_message("[info] hello"))
        local pkt, err = NetProtocol.decode("hello world")
        T.assert_eq(pkt, nil)
        T.assert_eq(err, "not_protocol")
    end)

    T.test("encode/decode preserves special chars (], %, newlines)", function()
        local payload = "name=[Pro]%100\nline2\r!"
        local frame = NetProtocol.encode(7, "HELLO", payload)
        T.assert_true(NetProtocol.is_protocol_message(frame))
        local pkt, err = NetProtocol.decode(frame)
        T.assert_eq(err, nil)
        T.assert_eq(pkt.seq, 7)
        T.assert_eq(pkt.cmd, "HELLO")
        T.assert_eq(pkt.payload, payload)
    end)

    T.test("auto-chunking and out-of-order reassembly of full 64-piece snapshot", function()
        local g = ChessRules.new({ game_mode = "teams_2v2" })
        local snap = g:serialize()
        T.assert_true(#snap > 400, "full 64-piece snapshot triggers chunking")

        local seq = 0
        local frames = NetProtocol.encode_auto(function() seq = seq + 1; return seq end, 1, "SYNC", snap, 120)
        T.assert_true(#frames >= 4, "split into multiple frames")

        local rx = NetProtocol.new_receiver(64)
        -- Feed frames in REVERSE order to prove out-of-order safety!
        local final_pkt = nil
        for i = #frames, 1, -1 do
            local pkt, status = rx:feed(frames[i], "host")
            if i > 1 then
                T.assert_eq(pkt, nil)
                T.assert_eq(status, "partial")
            else
                T.assert_eq(status, "ok")
                final_pkt = pkt
            end
        end

        T.assert_true(final_pkt ~= nil)
        T.assert_eq(final_pkt.cmd, "SYNC")
        T.assert_eq(final_pkt.payload, snap)

        local restored = ChessRules.deserialize(final_pkt.payload)
        T.assert_eq(restored:serialize(), snap)
    end)

    T.test("receiver deduplicates repeated frames", function()
        local rx = NetProtocol.new_receiver(8)
        local f = NetProtocol.encode(1, "RESET", "1")
        local p1, s1 = rx:feed(f, "host")
        T.assert_true(p1 ~= nil and s1 == "ok")
        local p2, s2 = rx:feed(f, "host")
        T.assert_eq(p2, nil)
        T.assert_eq(s2, "duplicate")
    end)

    T.test("structured pack/unpack helpers roundtrip", function()
        local mp = NetProtocol.pack_move(2, 1, 6, 3, 6, "queen")
        local mu = NetProtocol.unpack_move(mp)
        T.assert_eq(mu.seat, 2); T.assert_eq(mu.fx, 1); T.assert_eq(mu.tx, 3); T.assert_eq(mu.promo, "queen")

        local ap = NetProtocol.pack_apply(1, 0, 4, 0, 6, "defender_win", nil, 3, 3)
        local au = NetProtocol.unpack_apply(ap)
        T.assert_eq(au.outcome, "defender_win"); T.assert_eq(au.bounty_seat, 3); T.assert_eq(au.bounty_pts, 3)

        local cp = NetProtocol.pack_config(Config)
        local cu = NetProtocol.unpack_config(cp)
        T.assert_eq(cu.game_mode, Config.game_mode)
        T.assert_eq(cu.combat_mode, Config.combat_mode)
        T.assert_eq(cu.board_layout, Config.board_layout)

        local sp = NetProtocol.pack_seats({
            [1] = { control = "human", label = "Alice" },
            [2] = { control = "bot", label = "Bot 2" },
            [3] = { control = "human", label = "Bob" },
            [4] = { control = "bot", label = "Bot 4" },
        })
        local su = NetProtocol.unpack_seats(sp)
        T.assert_eq(su[1].label, "Alice"); T.assert_eq(su[2].control, "bot"); T.assert_eq(su[3].label, "Bob")
    end)
end

return M
