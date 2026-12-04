-- Replicated message transport piggybacking on FPS Chess's built-in chat RPC:
--   * Client -> Server: BP_Player_C:SendMessageToPlayers(FText)
--   * Server -> All:    BP_ChessBoard_C:SendMessageToPlayers(FText, bool) / BP_Player_C["Send New Message"](FText, bool)
-- Automatically hides internal `[4P:...]` frames inside UMG_ChatLog_C:CreateMessage so player chat stays clean.

local NetProtocol = require("core.net_protocol")
local Compat = require("ue.compat")
local Reflection = require("ue.reflection")

local NetTransport = {}
NetTransport.__index = NetTransport

function NetTransport.new(cfg, on_packet)
    local self = setmetatable({}, NetTransport)
    self.cfg = cfg
    self.on_packet = on_packet -- function(pkt, sender_info)
    self.seq = 0
    self.msg_id = 0
    self.receiver = NetProtocol.new_receiver(512)
    self._local_echo_skip = {} -- raw frame string -> count (avoid processing own outbound echo)
    return self
end

function NetTransport:_next_seq()
    self.seq = self.seq + 1
    return self.seq
end

function NetTransport:_next_msg_id()
    self.msg_id = self.msg_id + 1
    return self.msg_id
end

function NetTransport:reset()
    self.receiver:reset()
    self._local_echo_skip = {}
end

--- Send a single command + payload (automatically chunked if > MAX_PAYLOAD_LEN).
-- On Host: broadcasts to all connected BP_Player_C pawns via `Send New Message` (and board helper).
-- On Client: sends to Host via local BP_Player_C `SendMessageToPlayers`.
function NetTransport:send(cmd, payload, is_host, session_mgr, board)
    local frames = NetProtocol.encode_auto(
        function() return self:_next_seq() end,
        self:_next_msg_id(),
        cmd,
        payload
    )

    for _, raw in ipairs(frames) do
        self._local_echo_skip[raw] = (self._local_echo_skip[raw] or 0) + 1
        local ftext = Compat.make_ftext(raw)

        if is_host then
            local sent = false
            -- Send directly to every connected client's BP_Player_C via replicated RPC
            if session_mgr then
                for s = 1, 4 do
                    local slot = session_mgr.seats[s]
                    if slot and Compat.is_valid(slot.player_pawn) then
                        local is_local = false
                        if Compat.is_valid(slot.player_controller) then
                            local ok_l, loc = Compat.call(slot.player_controller, "IsLocalController")
                            is_local = (ok_l and loc == true)
                        end
                        if not is_local then
                            local ok_rpc = Compat.call(slot.player_pawn, "Send New Message", ftext, true)
                            if ok_rpc then sent = true end
                        end
                    end
                end
            end
            if not sent and Compat.is_valid(board) then
                Compat.call(board, "SendMessageToPlayers", ftext, true)
            end
        else
            local pc = Reflection.get_local_player_controller()
            local pawn = pc and (Compat.get_prop(pc, "AcknowledgedPawn") or select(2, Compat.call(pc, "K2_GetPawn"))) or nil
            if Compat.is_valid(pawn) then
                -- Reset vanilla chatOnCooldown flag so burst chunk sync isn't dropped
                Compat.set_prop(pawn, "chatOnCooldown", false)
                local ok = Compat.call(pawn, "SendMessageToPlayers", ftext)
                if not ok and Compat.is_valid(board) then
                    Compat.call(board, "SendMessageToPlayers", ftext, false)
                end
            end
        end
    end
    return #frames
end

--- Process an inbound raw chat text line. Returns true if it was a `[4P:...]` frame.
function NetTransport:handle_raw_text(raw_text, sender_key, sender_actor)
    if not NetProtocol.is_protocol_message(raw_text) then
        return false
    end

    local skip = self._local_echo_skip[raw_text]
    if skip and skip > 0 then
        self._local_echo_skip[raw_text] = (skip > 1) and (skip - 1) or nil
        return true
    end

    local pkt, status = self.receiver:feed(raw_text, sender_key)
    if pkt and status == "ok" and self.on_packet then
        local ok, err = pcall(self.on_packet, pkt, { key = sender_key, actor = sender_actor })
        if not ok then
            Compat.err("NetTransport packet handler error (%s): %s", tostring(pkt.cmd), tostring(err))
        end
    end
    return true
end

--- Hide the most recently appended `[4P:...]` chat message widget inside UMG_ChatLog_C.
function NetTransport:suppress_chat_widget(chat_log, text_str)
    if not (self.cfg.network and self.cfg.network.hide_protocol_chat) then
        return
    end
    if not NetProtocol.is_protocol_message(text_str) then
        return
    end
    if not Compat.is_valid(chat_log) then return end

    local msgs = Compat.tarray_to_list(Compat.get_prop(chat_log, "ChatMessages"))
    for i = #msgs, 1, -1 do
        local widget = msgs[i]
        if Compat.is_valid(widget) then
            local tb = Compat.get_prop(widget, "ChatMessage")
            local wtxt = ""
            if Compat.is_valid(tb) then
                local ok_t, ft = Compat.call(tb, "GetText")
                if ok_t then wtxt = Compat.to_string(ft) end
            end
            if wtxt == "" or NetProtocol.is_protocol_message(wtxt) then
                -- ESlateVisibility::Collapsed == 1 in UE4
                Compat.call(widget, "SetVisibility", 1)
                Compat.call(widget, "RemoveFromParent")
                break
            end
        end
    end
end

--- Attach hooks on BP_Player_C, BP_ChessBoard_C, BP_PieceChar_C, and UMG_ChatLog_C.
function NetTransport:install_hooks(board, player_pawn, chat_log, piece_char)
    if Compat.is_valid(board) then
        Reflection.hook_bp_func(board, "SendMessageToPlayers", function(ctx, msg_param, p1_param)
            local txt = Compat.to_string(Compat.unwrap(msg_param))
            local p1 = Compat.unwrap(p1_param)
            self:handle_raw_text(txt, p1 and "p1" or "p2", Compat.unwrap(ctx))
        end)
        Reflection.hook_bp_func(board, "SendMessageToPlayersCombat", function(ctx, msg_param, p1_param)
            local txt = Compat.to_string(Compat.unwrap(msg_param))
            local p1 = Compat.unwrap(p1_param)
            self:handle_raw_text(txt, p1 and "p1" or "p2", Compat.unwrap(ctx))
        end)
    end

    if Compat.is_valid(player_pawn) then
        Reflection.hook_bp_func(player_pawn, "SendMessageToPlayers", function(ctx, msg_param)
            local actor = Compat.unwrap(ctx)
            local txt = Compat.to_string(Compat.unwrap(msg_param))
            self:handle_raw_text(txt, Compat.obj_key(actor) or "client", actor)
        end)
        Reflection.hook_bp_func(player_pawn, "Send New Message", function(ctx, msg_param, p1_param)
            local actor = Compat.unwrap(ctx)
            local txt = Compat.to_string(Compat.unwrap(msg_param))
            local key = (Compat.unwrap(p1_param) and "host" or "peer") .. ":" .. tostring(Compat.obj_key(actor) or "")
            self:handle_raw_text(txt, key, actor)
        end)
    end

    if Compat.is_valid(piece_char) then
        Reflection.hook_bp_func(piece_char, "Send New Message", function(ctx, msg_param, p1_param)
            local actor = Compat.unwrap(ctx)
            local txt = Compat.to_string(Compat.unwrap(msg_param))
            self:handle_raw_text(txt, Compat.unwrap(p1_param) and "host" or "peer", actor)
        end)
    end

    if Compat.is_valid(chat_log) then
        Reflection.hook_bp_func(chat_log, "CreateMessage", function(ctx, _p1, text_param)
            local cl = Compat.unwrap(ctx)
            local txt = Compat.to_string(Compat.unwrap(text_param))
            self:suppress_chat_widget(cl, txt)
        end)
    end
end

return NetTransport
