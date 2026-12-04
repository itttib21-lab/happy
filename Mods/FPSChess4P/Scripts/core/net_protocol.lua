-- Compact text-based sync protocol transported over FPS Chess's native replicated chat RPC.
-- Frame format:
--   [4P:<ver>:<seq>:<cmd>:<payload>]
-- Chunked format (for long board state snapshots if chat text length is capped):
--   [4P:<ver>:<seq>:CHK:<msg_id>/<part>/<total>/<slice>]
--
-- Message commands:
--   HELLO  : client announces mod version & requests seat/snapshot
--   CFG    : host broadcasts config (game_mode,combat_mode,layout,elim_policy,strict_check,casualties,bside)
--   SEATS  : host broadcasts seat ownership table (seat=type:name;...)
--   SYNC   : host broadcasts full ChessRules:serialize() snapshot
--   MOV    : client requests move (seat,fx,fy,tx,ty,promo)
--   APPLY  : host broadcasts resolved move outcome (seat,fx,fy,tx,ty,outcome,promo,bounty_seat,bounty_pts)
--   CMB    : host broadcasts combat encounter start (kind,seat,fx,fy,tx,ty,fighters...)
--   KILL   : host broadcasts combatant elimination inside 2v2/Royal Rumble (victim_seat,killer_seat)
--   RESIGN : player requests resignation (seat)
--   RESET  : host restarts 4-player match

local Constants = require("core.constants")

local NetProtocol = {}

NetProtocol.PREFIX = Constants.PROTOCOL_PREFIX
NetProtocol.VERSION = Constants.PROTOCOL_VERSION
NetProtocol.MAX_PAYLOAD_LEN = 220

local function escape_payload(s)
    if not s or s == "" then return "" end
    s = tostring(s)
    s = s:gsub("%%", "%%25")
    s = s:gsub("%]", "%%5D")
    s = s:gsub("\r", "%%0D")
    s = s:gsub("\n", "%%0A")
    return s
end

local function unescape_payload(s)
    if not s or s == "" then return "" end
    s = s:gsub("%%0A", "\n")
    s = s:gsub("%%0D", "\r")
    s = s:gsub("%%5D", "]")
    s = s:gsub("%%25", "%%")
    return s
end

--- Fast check used by UMG_ChatLog_C hook to hide protocol messages from visible chat.
function NetProtocol.is_protocol_message(text)
    if type(text) ~= "string" then
        return false
    end
    return text:sub(1, #NetProtocol.PREFIX) == NetProtocol.PREFIX
end

--- Encode a single frame.
function NetProtocol.encode(seq, cmd, payload)
    assert(type(cmd) == "string" and cmd:match("^[A-Z0-9_]+$"), "Invalid command: " .. tostring(cmd))
    local esc = escape_payload(payload or "")
    return string.format("[4P:%d:%d:%s:%s]", NetProtocol.VERSION, seq or 0, cmd, esc)
end

--- Encode potentially large message into 1 or more frames (auto-chunking if needed).
-- `next_seq_fn` returns incrementing integer sequence numbers.
function NetProtocol.encode_auto(next_seq_fn, msg_id, cmd, payload, max_len)
    max_len = max_len or NetProtocol.MAX_PAYLOAD_LEN
    payload = payload or ""
    if #payload <= max_len then
        return { NetProtocol.encode(next_seq_fn(), cmd, payload) }
    end

    local body = cmd .. "=" .. payload
    local total = math.ceil(#body / max_len)
    local frames = {}
    for part = 1, total do
        local start_i = (part - 1) * max_len + 1
        local slice = body:sub(start_i, start_i + max_len - 1)
        local chunk_payload = string.format("%d/%d/%d/%s", msg_id, part, total, slice)
        frames[#frames + 1] = NetProtocol.encode(next_seq_fn(), "CHK", chunk_payload)
    end
    return frames
end

--- Decode a single frame. Returns `{ version, seq, cmd, payload }` or `nil, err`.
function NetProtocol.decode(text)
    if not NetProtocol.is_protocol_message(text) then
        return nil, "not_protocol"
    end
    local ver_s, seq_s, cmd, raw_payload = text:match("^%[4P:(%d+):(%d+):([A-Z0-9_]+):([^%]]*)%]$")
    if not ver_s then
        return nil, "malformed_frame"
    end
    local ver = tonumber(ver_s)
    if ver ~= NetProtocol.VERSION then
        return nil, "version_mismatch"
    end
    return {
        version = ver,
        seq = tonumber(seq_s),
        cmd = cmd,
        payload = unescape_payload(raw_payload),
    }, nil
end

--- Stateful receiver supporting deduplication & multi-part chunk reassembly.
function NetProtocol.new_receiver(dedup_window)
    local rx = {
        seen = {},
        seen_order = {},
        dedup_window = dedup_window or 256,
        chunks = {}, -- msg_id -> { total, count, parts = {} }
    }

    local function mark_seen(key)
        if rx.seen[key] then
            return false
        end
        rx.seen[key] = true
        rx.seen_order[#rx.seen_order + 1] = key
        if #rx.seen_order > rx.dedup_window then
            local old = table.remove(rx.seen_order, 1)
            rx.seen[old] = nil
        end
        return true
    end

    --- Feed raw chat string.
    -- Returns completed packet `{ cmd, payload, seq }` or `nil, status`.
    -- `sender_key` separates sequence namespaces across peers (e.g. "host" / "p2").
    function rx:feed(raw_text, sender_key)
        local pkt, err = NetProtocol.decode(raw_text)
        if not pkt then
            return nil, err
        end
        local dedup_key = tostring(sender_key or "any") .. ":" .. tostring(pkt.seq) .. ":" .. pkt.cmd .. ":" .. tostring(#pkt.payload)
        if not mark_seen(dedup_key) then
            return nil, "duplicate"
        end

        if pkt.cmd ~= "CHK" then
            return pkt, "ok"
        end

        local mid_s, part_s, total_s, slice = pkt.payload:match("^(%d+)/(%d+)/(%d+)/(.*)$")
        if not mid_s then
            return nil, "malformed_chunk"
        end
        local mid = tostring(sender_key or "any") .. ":" .. mid_s
        local part = tonumber(part_s)
        local total = tonumber(total_s)
        if total < 1 or part < 1 or part > total then
            return nil, "invalid_chunk_bounds"
        end

        local buf = self.chunks[mid]
        if not buf or buf.total ~= total then
            buf = { total = total, count = 0, parts = {} }
            self.chunks[mid] = buf
        end
        if not buf.parts[part] then
            buf.parts[part] = slice
            buf.count = buf.count + 1
        end

        if buf.count < buf.total then
            return nil, "partial"
        end

        local full = table.concat(buf.parts, "")
        self.chunks[mid] = nil
        local real_cmd, real_payload = full:match("^([A-Z0-9_]+)=(.*)$")
        if not real_cmd then
            return nil, "malformed_reassembled"
        end
        return {
            version = pkt.version,
            seq = pkt.seq,
            cmd = real_cmd,
            payload = real_payload,
        }, "ok"
    end

    function rx:reset()
        self.seen = {}
        self.seen_order = {}
        self.chunks = {}
    end

    return rx
end

-- Helper encoders/decoders for common structured payloads

function NetProtocol.pack_move(seat, fx, fy, tx, ty, promo)
    return string.format("%d,%d,%d,%d,%d,%s", seat, fx, fy, tx, ty, promo or "-")
end

function NetProtocol.unpack_move(payload)
    local s, fx, fy, tx, ty, pr = payload:match("^(%d+),(%d+),(%d+),(%d+),(%d+),([%a%-]+)$")
    if not s then return nil end
    return {
        seat = tonumber(s),
        fx = tonumber(fx),
        fy = tonumber(fy),
        tx = tonumber(tx),
        ty = tonumber(ty),
        promo = (pr ~= "-") and pr or nil,
    }
end

function NetProtocol.pack_apply(seat, fx, fy, tx, ty, outcome, promo, bounty_seat, bounty_pts)
    return string.format("%d,%d,%d,%d,%d,%s,%s,%d,%d",
        seat, fx, fy, tx, ty, outcome or "attacker_win", promo or "-", bounty_seat or 0, bounty_pts or 0)
end

function NetProtocol.unpack_apply(payload)
    local s, fx, fy, tx, ty, out, pr, bs, bp = payload:match("^(%d+),(%d+),(%d+),(%d+),(%d+),([%a_]+),([%a%-]+),(%d+),(%d+)$")
    if not s then return nil end
    local bseat = tonumber(bs)
    return {
        seat = tonumber(s),
        fx = tonumber(fx),
        fy = tonumber(fy),
        tx = tonumber(tx),
        ty = tonumber(ty),
        outcome = out,
        promo = (pr ~= "-") and pr or nil,
        bounty_seat = (bseat and bseat > 0) and bseat or nil,
        bounty_pts = tonumber(bp) or 0,
    }
end

function NetProtocol.pack_config(cfg)
    return table.concat({
        cfg.game_mode or "ffa",
        cfg.combat_mode or "hybrid_king",
        cfg.board_layout or "expand",
        (cfg.rules and cfg.rules.elimination_policy) or "dead_blockers",
        (cfg.rules and cfg.rules.strict_check_rules) and "1" or "0",
        cfg.arena_casualties or "contested_only",
        cfg.use_bside_pieces and "1" or "0",
        (cfg.rules and cfg.rules.promotion_mode) or "8th_rank",
        cfg.tie_rule or "both_die",
        cfg.friendly_fire_2v2 and "1" or "0",
    }, ",")
end

function NetProtocol.unpack_config(payload)
    local parts = {}
    for token in (payload .. ","):gmatch("([^,]*),") do
        parts[#parts + 1] = token
    end
    if #parts < 7 then return nil end
    return {
        game_mode = parts[1],
        combat_mode = parts[2],
        board_layout = parts[3],
        elimination_policy = parts[4],
        strict_check_rules = (parts[5] == "1"),
        arena_casualties = parts[6],
        use_bside_pieces = (parts[7] == "1"),
        promotion_mode = parts[8] ~= "" and parts[8] or "8th_rank",
        tie_rule = parts[9] ~= "" and parts[9] or "both_die",
        friendly_fire_2v2 = (parts[10] == "1"),
    }
end

function NetProtocol.pack_seats(seat_info)
    local parts = {}
    for s = 1, 4 do
        local info = seat_info[s] or { control = "bot", label = "Bot" }
        local clean_label = tostring(info.label or ""):gsub("[;,:=]", "_")
        parts[s] = string.format("%d=%s:%s", s, info.control or "bot", clean_label)
    end
    return table.concat(parts, ";")
end

function NetProtocol.unpack_seats(payload)
    local out = {}
    for s_str, ctrl, lbl in payload:gmatch("(%d)=([%a_]+):([^;]*)") do
        out[tonumber(s_str)] = { control = ctrl, label = lbl }
    end
    return out
end

return NetProtocol
