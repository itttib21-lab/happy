-- Full end-to-end integration test with a realistic mock of RE-UE4SS v3/v4 and FPS Chess UE4.26 SDK objects.

local M = {}

local function deep_copy(t)
    if type(t) ~= "table" then return t end
    local r = {}
    for k, v in pairs(t) do r[k] = deep_copy(v) end
    return r
end

local function make_param(val)
    local box = { _v = val }
    function box:get() return self._v end
    function box:set(nv) self._v = nv end
    return box
end

local function make_tarray(items)
    local arr = items or {}
    return setmetatable(arr, {
        __index = {
            GetArrayNum = function(self) return #self end,
            ForEach = function(self, cb)
                for i = 1, #self do
                    cb(i, make_param(self[i]))
                end
            end,
        },
    })
end

--- Create a self-contained mock UE4SS runtime environment.
local function setup_mock_ue4ss()
    local next_addr = 1000
    local hooks = {}
    local objects_by_class = {}
    local all_objects = {}
    local classes = {}
    local keybinds = {}
    local console_cmds = {}
    local static_objs = {}
    local pending_delays = {}

    local function register_obj(obj, class_short, base_classes)
        objects_by_class[class_short] = objects_by_class[class_short] or {}
        table.insert(objects_by_class[class_short], obj)
        if base_classes then
            for _, bc in ipairs(base_classes) do
                objects_by_class[bc] = objects_by_class[bc] or {}
                table.insert(objects_by_class[bc], obj)
            end
        end
        table.insert(all_objects, obj)
    end

    local function make_class(short, pkg_path, bases)
        if classes[short] then return classes[short] end
        next_addr = next_addr + 1
        local addr = next_addr
        local cls = {
            _valid = true,
            _addr = addr,
            _short = short,
            _full = "BlueprintGeneratedClass " .. pkg_path .. "." .. short,
            _bases = bases or {},
        }
        function cls:IsValid() return self._valid end
        function cls:GetAddress() return self._addr end
        function cls:GetFullName() return self._full end
        function cls:GetFName() return { ToString = function() return self._short end } end
        function cls:GetClass() return self end
        classes[short] = cls
        register_obj(cls, "BlueprintGeneratedClass")
        return cls
    end

    local function fire_hook(path, ...)
        local h = hooks[path]
        if h and h.fn then
            h.fn(...)
        end
    end

    local function make_mid()
        next_addr = next_addr + 1
        local m = {
            _valid = true,
            _addr = next_addr,
            _params = {},
            _cls = make_class("MaterialInstanceDynamic", "/Script/Engine"),
        }
        function m:IsValid() return self._valid end
        function m:GetAddress() return self._addr end
        function m:GetClass() return self._cls end
        function m:SetVectorParameterValue(fname, color)
            local k = type(fname) == "table" and fname:ToString() or tostring(fname)
            self._params[k] = deep_copy(color)
        end
        function m:K2_GetVectorParameterValue(fname)
            local k = type(fname) == "table" and fname:ToString() or tostring(fname)
            return self._params[k] or { R = 1, G = 1, B = 1, A = 1 }
        end
        return m
    end

    local function make_mesh_comp()
        next_addr = next_addr + 1
        local c = { _valid = true, _addr = next_addr, _mats = {} }
        function c:IsValid() return self._valid end
        function c:GetAddress() return self._addr end
        function c:GetNumMaterials() return 1 end
        function c:GetMaterial(slot) return self._mats[slot] end
        function c:CreateDynamicMaterialInstance(slot)
            local mid = make_mid()
            self._mats[slot] = mid
            return mid
        end
        function c:SetMaterial(slot, mat) self._mats[slot] = mat end
        return c
    end

    local world
    local function make_actor(short, pkg_path, bases, loc, rot)
        next_addr = next_addr + 1
        local cls = make_class(short, pkg_path, bases)
        local a = {
            _valid = true,
            _addr = next_addr,
            _cls = cls,
            _loc = deep_copy(loc or { X = 0, Y = 0, Z = 0 }),
            _rot = deep_copy(rot or { Pitch = 0, Yaw = 0, Roll = 0 }),
            _scale = { X = 1, Y = 1, Z = 1 },
            _collision = true,
            _authority = true,
            StaticMesh = make_mesh_comp(),
        }
        function a:IsValid() return self._valid end
        function a:GetAddress() return self._addr end
        function a:GetClass() return self._cls end
        function a:GetFullName() return short .. " /Game/Maps/Arena.Arena:PersistentLevel." .. short .. "_" .. self._addr end
        function a:GetFName() return { ToString = function() return short .. "_" .. self._addr end } end
        function a:GetWorld() return world end
        function a:HasAuthority() return self._authority end
        function a:K2_GetActorLocation() return deep_copy(self._loc) end
        function a:K2_SetActorLocation(v) self._loc = deep_copy(v); return true end
        function a:K2_GetActorRotation() return deep_copy(self._rot) end
        function a:K2_SetActorRotation(r) self._rot = deep_copy(r); return true end
        function a:GetActorScale3D() return deep_copy(self._scale) end
        function a:SetActorScale3D(s) self._scale = deep_copy(s); return true end
        function a:SetActorEnableCollision(e) self._collision = e end
        function a:K2_DestroyActor() self._valid = false end
        register_obj(a, short, bases)
        return a
    end

    local function attach_square_methods(sq)
        sq.Selected = false
        sq.BlackSelected = false
        sq.OccupiedPiece = nil
        function sq:SelectColor(is_white) self.Selected = true; self._color_white = is_white end
        function sq:Unselect() self.Selected = false; self.BlackSelected = false end
        return sq
    end

    local function attach_piece_methods(p)
        p.Selected = false
        p.Black = false
        p.BSide = false
        p.HasMoved = false
        function p:ActivateHighlight(st) self._hl = st end
        function p:DeactivateHighlight() self._hl = nil end
        function p:SetShinyOnAllMaterials(b) self._shiny = b end
        return p
    end

    local function attach_piece_char_methods(ch)
        ch.Health = 100.0
        ch.MaxHealth = 100.0
        ch.Dead = false
        ch.Opponents = {}
        function ch:EnterCombatMode(static_child) self._combat_child = static_child end
        function ch:CreateHUD() self._hud = true end
        function ch:InitHUD() self._hud_init = true end
        function ch:TerminateHUD() self._hud = false end
        ch["Exit Combat"] = function(self) self._exited = true end
        function ch:UnlockMovement() self._can_move = true end
        ch["Unlock Abilities"] = function(self) self._can_abil = true end
        function ch:DamageServer(amount, enemy, loc)
            enemy.Health = enemy.Health - amount
            if enemy.Health <= 0 then enemy.Dead = true end
            fire_hook(self:GetClass()._full:match("^%S+%s+(.+)$") .. ":DamageServer",
                make_param(self), make_param(amount), make_param(enemy), make_param(loc))
        end
        return ch
    end

    local function attach_player_pawn_methods(pawn)
        pawn.chatOnCooldown = false
        pawn._sent_msgs = {}
        pawn._recv_msgs = {}
        function pawn:CreateHUD() self._hud = true end
        function pawn:SendMessageToPlayers(ftext)
            local s = type(ftext) == "table" and ftext:ToString() or tostring(ftext)
            table.insert(self._sent_msgs, s)
            fire_hook(self:GetClass()._full:match("^%S+%s+(.+)$") .. ":SendMessageToPlayers",
                make_param(self), make_param(ftext))
        end
        pawn["Send New Message"] = function(self, ftext, is_p1)
            local s = type(ftext) == "table" and ftext:ToString() or tostring(ftext)
            table.insert(self._recv_msgs, s)
            fire_hook(self:GetClass()._full:match("^%S+%s+(.+)$") .. ":Send New Message",
                make_param(self), make_param(ftext), make_param(is_p1))
        end
        pawn["Select Piece"] = function(self)
            fire_hook(self:GetClass()._full:match("^%S+%s+(.+)$") .. ":Select Piece", make_param(self))
        end
        return pawn
    end

    world = { _valid = true, _spawned = {} }
    function world:IsValid() return true end
    function world:SpawnActor(cls, loc, rot)
        local short = cls._short
        local pkg = cls._full:match("^%S+%s+(.+)%.[^%.]+$") or "/Game/BP"
        local a = make_actor(short, pkg, cls._bases, loc, rot)
        if short == "BP_Square_C" then attach_square_methods(a)
        elseif short:find("Char_C$") then attach_piece_char_methods(a)
        elseif short:match("^BP_(Pawn|Rook|Knight|Bishop|Queen|King)_C$") then attach_piece_methods(a)
        elseif short == "BP_Player_C" then attach_player_pawn_methods(a)
        elseif short == "CPUController_C" then
            function a:Possess(p) self._pawn = p end
            function a:UnPossess() self._pawn = nil end
        end
        table.insert(self._spawned, a)
        return a
    end

    -- Expose UE4SS globals
    _G.Key = {
        INSERT = 45, F8 = 119, UP = 38, DOWN = 40, LEFT = 37, RIGHT = 39,
        RETURN = 13, M = 77, TAB = 9, F6 = 117, F7 = 118, F9 = 120, F10 = 121,
    }
    _G.EFindName = { FNAME_Find = 0, FNAME_Add = 1 }
    _G.FName = function(s) return { ToString = function() return s end, GetComparisonIndex = function() return 1 end } end
    _G.FText = function(s) return { ToString = function() return tostring(s) end } end
    _G.FindFirstOf = function(short)
        local list = objects_by_class[short]
        if not list then return nil end
        for _, o in ipairs(list) do
            if o:IsValid() then return o end
        end
        return nil
    end
    _G.FindAllOf = function(short)
        local out = {}
        local list = objects_by_class[short] or {}
        for _, o in ipairs(list) do
            if o:IsValid() then out[#out + 1] = o end
        end
        return out
    end
    _G.StaticFindObject = function(path) return static_objs[path] end
    _G.RegisterHook = function(path, fn, post)
        hooks[path] = { fn = fn, post = post }
        return 1, 2
    end
    _G.UnregisterHook = function(path) hooks[path] = nil end
    _G.RegisterKeyBind = function(code, fn) keybinds[code] = fn end
    _G.RegisterConsoleCommandHandler = function(name, fn) console_cmds[name] = fn end
    _G.NotifyOnNewObject = function() end
    _G.ExecuteInGameThread = function(fn) fn() end
    _G.ExecuteInGameThreadWithDelay = function(ms, fn)
        pending_delays[#pending_delays + 1] = { ms = ms, fn = fn }
        return #pending_delays
    end
    _G.LoopInGameThreadWithDelay = function() return 99 end
    _G.CancelDelayedAction = function() end

    local function flush_delays(limit)
        limit = limit or 20
        local count = 0
        while #pending_delays > 0 and count < limit do
            count = count + 1
            local item = table.remove(pending_delays, 1)
            item.fn()
        end
    end

    -- Pre-register piece UClasses (as FPS Chess has loaded in the arena map)
    local pnames = { "BP_Pawn_C", "BP_Rook_C", "BP_Knight_C", "BP_Bishop_C", "BP_Queen_C", "BP_King_C" }
    for _, pn in ipairs(pnames) do
        make_class(pn, "/Game/Blueprints/Pieces", { "BP_Piece_C" })
        make_class(pn:gsub("_C$", "Char_C"), "/Game/Blueprints/Chars", { "BP_PieceChar_C" })
    end
    make_class("CPUController_C", "/Game/Blueprints/AI")
    make_class("BP_Player_C", "/Game/Blueprints")
    make_class("BP_Square_C", "/Game/Blueprints")

    local function make_vanilla_board()
        local board = make_actor("BP_ChessBoard_C", "/Game/Blueprints")
        board.PieceScale = { X = 1, Y = 1, Z = 1 }
        board.PieceHeight = 12.0
        board.Singleplayer = false
        board.LocalMultiplayer = false
        board.GameOverFlag = false
        board.InCombat = false
        board.EndingCombat = false
        board.Losers = make_tarray({})
        local grid = {}
        for vy = 0, 7 do
            for vx = 0, 7 do
                local sq = attach_square_methods(make_actor("BP_Square_C", "/Game/Blueprints", nil,
                    { X = (vx - 3.5) * 100, Y = (vy - 3.5) * 100, Z = 0 }))
                sq.Position = { X = vx, Y = vy }
                grid[#grid + 1] = sq
            end
        end
        board.Grid = make_tarray(grid)

        -- Seed a few vanilla pieces (will be cleared & learned by BoardBridge)
        local vp = attach_piece_methods(make_actor("BP_Pawn_C", "/Game/Blueprints/Pieces", { "BP_Piece_C" }))
        vp.PieceType = 0
        local vk = attach_piece_methods(make_actor("BP_King_C", "/Game/Blueprints/Pieces", { "BP_Piece_C" }))
        vk.PieceType = 5

        function board:InitiateCombat(_ult, atk_piece, def_piece, sq)
            self.InCombat = true
            self.EndingCombat = false
            local c1 = attach_piece_char_methods(make_actor("BP_RookChar_C", "/Game/Blueprints/Chars", { "BP_PieceChar_C" },
                { X = 0, Y = -200, Z = 50 }))
            local c2 = attach_piece_char_methods(make_actor("BP_RookChar_C", "/Game/Blueprints/Chars", { "BP_PieceChar_C" },
                { X = 0, Y = 200, Z = 50 }))
            c1.RepresentedPiece = atk_piece
            c2.RepresentedPiece = def_piece
            c1.ContestedSquare = sq
            c2.ContestedSquare = sq
            self.PieceChar1 = c1
            self.PieceChar2 = c2
            return true
        end
        function board:SpawnPieceChar(piece_actor)
            local cname = piece_actor:GetClass()._short:gsub("_C$", "Char_C")
            return attach_piece_char_methods(make_actor(cname, "/Game/Blueprints/Chars", { "BP_PieceChar_C" }))
        end
        function board:DisablePiece(p) p._disabled = true end
        function board:EnablePiece(p) p._disabled = false end
        function board:EndCombat()
            self.InCombat = false
            fire_hook("/Game/Blueprints.BP_ChessBoard_C:EndCombat", make_param(self))
        end
        function board:SendMessageToPlayers(ft, p1)
            fire_hook("/Game/Blueprints.BP_ChessBoard_C:SendMessageToPlayers", make_param(self), make_param(ft), make_param(p1))
        end
        return board
    end

    local function make_pc(name, is_local)
        local pc = make_actor("PlayerController", "/Script/Engine")
        local ps = make_actor("PlayerState", "/Script/Engine")
        function ps:GetPlayerName() return name end
        pc.PlayerState = ps
        pc._is_local = is_local
        function pc:IsLocalController() return self._is_local end
        function pc:Possess(p) self.AcknowledgedPawn = p end
        function pc:K2_GetPawn() return self.AcknowledgedPawn end
        function pc:SetViewTargetWithBlend(t) self._view_target = t end
        return pc
    end

    return {
        hooks = hooks,
        fire_hook = fire_hook,
        keybinds = keybinds,
        console_cmds = console_cmds,
        static_objs = static_objs,
        flush_delays = flush_delays,
        make_actor = make_actor,
        make_vanilla_board = make_vanilla_board,
        make_pc = make_pc,
        attach_player_pawn_methods = attach_player_pawn_methods,
        make_tarray = make_tarray,
        world = world,
    }
end

local function clear_ue4ss_globals()
    for _, k in ipairs({
        "Key", "EFindName", "FName", "FText", "FindFirstOf", "FindAllOf", "StaticFindObject",
        "RegisterHook", "UnregisterHook", "RegisterKeyBind", "RegisterConsoleCommandHandler",
        "NotifyOnNewObject", "ExecuteInGameThread", "ExecuteInGameThreadWithDelay",
        "LoopInGameThreadWithDelay", "CancelDelayedAction",
    }) do
        _G[k] = nil
    end
end

function M.run(T)
    T.test("session hook bumps CreateAdvancedSession PublicConnections from 2 to 4", function()
        local env = setup_mock_ue4ss()
        local Compat = require("ue.compat")
        Compat._hooks = {}
        Compat.set_debug(false)
        local base_cfg = deep_copy(require("config"))
        local Controller = require("controller")
        local ctrl = Controller.new(base_cfg)
        ctrl:boot()

        local pub_param = make_param(2)
        env.fire_hook(
            "/Script/AdvancedSessions.CreateSessionCallbackProxyAdvanced:CreateAdvancedSession",
            make_param(nil), make_param(nil), make_param(nil), make_param(nil), pub_param, make_param(0)
        )
        T.assert_eq(pub_param:get(), 4, "PublicConnections bumped to 4")

        -- Verify GameModeBase:K2_PostLogin bumps GameSession.MaxPlayers to 4
        local gm = env.make_actor("FPSChessGameModeBase", "/Script/FPSChess")
        local gsess = env.make_actor("GameSession", "/Script/Engine")
        gsess.MaxPlayers = 2
        gm.GameSession = gsess
        env.fire_hook("/Script/Engine.GameModeBase:K2_PostLogin", make_param(gm), make_param(nil))
        T.assert_eq(gsess.MaxPlayers, 4, "GameSession.MaxPlayers bumped to 4")

        ctrl:shutdown()
        clear_ue4ss_globals()
    end)

    T.test("expands vanilla 8x8 board to 160 squares (96 spawned) and 64 tinted pieces", function()
        local env = setup_mock_ue4ss()
        local Compat = require("ue.compat")
        local Reflection = require("ue.reflection")
        Compat._hooks = {}
        Reflection.clear_cache()

        local cfg = deep_copy(require("config"))
        cfg.seat_types = { [1] = "human", [2] = "human", [3] = "human", [4] = "human" }
        cfg.debug_log = false
        local pc1 = env.make_pc("Host", true)
        local p1 = env.attach_player_pawn_methods(env.make_actor("BP_Player_C", "/Game/Blueprints"))
        pc1:Possess(p1)
        local board = env.make_vanilla_board()
        board.LocalMultiplayer = true

        local Controller = require("controller")
        local ctrl = Controller.new(cfg)
        ctrl:boot()
        env.flush_delays()

        T.assert_true(ctrl.active)
        T.assert_true(ctrl.board_bridge.is_built)
        T.assert_eq(#ctrl.board_bridge.spawned_squares, 96, "spawned 96 wing squares")

        local sq_count = 0
        for _ in pairs(ctrl.board_bridge.squares) do sq_count = sq_count + 1 end
        T.assert_eq(sq_count, 160, "total 160 squares mapped")

        local piece_count = 0
        for _ in pairs(ctrl.board_bridge.piece_actors) do piece_count = piece_count + 1 end
        T.assert_eq(piece_count, 64, "spawned 64 pieces")

        -- Verify Blue piece received blue dynamic material tint!
        local blue_pawn = ctrl.game:get_piece_at(1, 6)
        local bp_actor = ctrl.board_bridge:get_piece_actor(blue_pawn.id)
        local mid = bp_actor.StaticMesh._mats[0]
        T.assert_true(mid ~= nil, "MID created on piece mesh")
        T.assert_near(mid._params["BaseColor"].B, cfg.seat_colors[2].B, 1e-3, "blue tint applied")

        -- Verify clicking piece & destination via BP_Player_C["Select Piece"] executes move!
        p1.MousedOverSquare = ctrl.board_bridge:get_square_actor(6, 1)
        p1["Select Piece"](p1)
        T.assert_true(ctrl.board_bridge.selected_piece_id ~= nil)
        T.assert_eq(#ctrl.board_bridge.highlighted_keys, 2, "pawn highlights 2 opening squares")

        p1.MousedOverSquare = ctrl.board_bridge:get_square_actor(6, 3)
        p1["Select Piece"](p1)
        T.assert_eq(ctrl.game.turn, 2, "turn rotated to Seat 2 (Blue)")
        T.assert_true(ctrl.game:get_piece_at(6, 3) ~= nil, "pawn moved to (6,3)")

        -- Default layout is now fit_table (8/14 scale) so all 160 squares fit on the 8x8 table
        T.assert_eq(cfg.board_layout, "fit_table", "default layout is fit_table")
        local sample_sq = ctrl.board_bridge:get_square_actor(0, 6)
        T.assert_near(sample_sq._scale.X, 8.0 / 14.0, 1e-3, "scaled down by default for fit_table")

        -- Switch to expand and back to fit_table via console command
        env.console_cmds["4p_layout"]("4p_layout expand", { "expand" })
        T.assert_eq(cfg.board_layout, "expand")
        local sample_exp = ctrl.board_bridge:get_square_actor(0, 6)
        T.assert_near(sample_exp._scale.X, 1.0, 1e-3, "full scale in expand layout")

        env.console_cmds["4p_layout"]("4p_layout fit_table", { "fit_table" })
        T.assert_eq(cfg.board_layout, "fit_table")
        local sample_fit = ctrl.board_bridge:get_square_actor(0, 6)
        T.assert_near(sample_fit._scale.X, 8.0 / 14.0, 1e-3, "scaled down again for fit_table")

        ctrl:shutdown()
        clear_ue4ss_globals()
    end)

    T.test("2v2 team skirmish spawns reinforcements, blocks friendly fire, and finishes on team wipe", function()
        local env = setup_mock_ue4ss()
        local Compat = require("ue.compat")
        local Reflection = require("ue.reflection")
        Compat._hooks = {}
        Reflection.clear_cache()

        local cfg = deep_copy(require("config"))
        cfg.game_mode = "teams_2v2"
        cfg.combat_mode = "team_2v2"
        cfg.friendly_fire_2v2 = false
        cfg.seat_types = { [1] = "human", [2] = "human", [3] = "human", [4] = "human" }
        cfg.debug_log = false

        local board = env.make_vanilla_board()
        for i = 1, 4 do
            local pc = env.make_pc("Player" .. i, i == 1)
            if i <= 2 then
                local pawn = env.attach_player_pawn_methods(env.make_actor("BP_Player_C", "/Game/Blueprints"))
                pc:Possess(pawn)
            end
        end

        local Controller = require("controller")
        local ctrl = Controller.new(cfg)
        ctrl:boot()
        env.flush_delays()

        -- Host must have auto-spawned BP_Player_C pawns for Seats 3 & 4!
        for s = 1, 4 do
            T.assert_true(Compat.is_valid(ctrl.session_mgr.seats[s].player_pawn), "seat " .. s .. " has BP_Player_C")
        end

        -- Place opposing White & Blue rooks adjacent and trigger capture!
        local wr = ctrl.game:add_piece("rook", 1, 6, 5)
        local br = ctrl.game:add_piece("rook", 2, 6, 7)
        ctrl.board_bridge:full_resync(ctrl.game)

        local ok, status = ctrl:submit_move(1, 6, 5, 6, 7)
        T.assert_true(ok and status == "combat_started")
        env.flush_delays() -- spawns reinforcements after 350ms delay

        local enc = ctrl.combat_bridge.active_encounter
        T.assert_true(enc ~= nil and enc.kind == "team_2v2")
        T.assert_eq(#ctrl.combat_bridge.extra_chars, 2, "spawned 2 ally BP_PieceChar_C fighters")

        -- Verify Opponents excludes teammate
        local c_white = enc.by_seat[1].piece_char
        local c_blue  = enc.by_seat[2].piece_char
        local c_red   = enc.by_seat[3].piece_char
        local c_black = enc.by_seat[4].piece_char
        T.assert_eq(#c_white.Opponents, 2, "2 enemy opponents only")

        -- Friendly fire test: White rook damages Red pawn ally -> HP refunded!
        c_red.Health = 100
        c_white:DamageServer(40, c_red, { X = 0, Y = 0, Z = 0 })
        T.assert_eq(c_red.Health, 100, "friendly fire HP refunded in 2v2")

        -- Reverse subclass check: Red pawn (different UClass!) damages White rook ally -> also refunded!
        c_white.Health = 100
        c_red:DamageServer(35, c_white, { X = 0, Y = 0, Z = 0 })
        T.assert_eq(c_white.Health, 100, "subclass ally friendly fire HP refunded in 2v2")

        -- Enemy damage: White damages Blue -> HP stays reduced
        c_blue.Health = 100
        c_white:DamageServer(40, c_blue, { X = 0, Y = 0, Z = 0 })
        T.assert_eq(c_blue.Health, 60, "enemy damage applies normally")

        -- First death (Blue) -> combat MUST NOT finish yet!
        env.fire_hook("/Game/Blueprints.BP_ChessBoard_C:JudgePiece", make_param(board), make_param(c_blue))
        T.assert_true(ctrl.combat_bridge:is_in_combat(), "still fighting 2v1")

        -- Premature native EndCombat gets suppressed!
        board.EndingCombat = true
        env.fire_hook("/Game/Blueprints.BP_ChessBoard_C:EndCombat", make_param(board))
        T.assert_false(board.EndingCombat, "premature EndCombat suppressed")
        T.assert_true(ctrl.combat_bridge:is_in_combat())

        -- Second death (Black) -> Team Alpha wins skirmish, White rook captures (6,7)!
        env.fire_hook("/Game/Blueprints.BP_ChessBoard_C:JudgePiece", make_param(board), make_param(c_black))
        T.assert_false(ctrl.combat_bridge:is_in_combat(), "combat ended on team wipe")
        T.assert_eq(#ctrl.combat_bridge.extra_chars, 0, "reinforcements cleaned up")
        T.assert_eq(ctrl.game:get_piece_at(6, 7).id, wr.id, "White rook captured (6,7)")
        T.assert_eq(ctrl.game:get_piece_by_id(br.id), nil, "Blue rook removed")

        ctrl:shutdown()
        clear_ue4ss_globals()
    end)

    T.test("online Host and Client sync chunked 64-piece state, MOV request, and APPLY broadcast", function()
        local env = setup_mock_ue4ss()
        local Compat = require("ue.compat")
        local Reflection = require("ue.reflection")
        Compat._hooks = {}
        Reflection.clear_cache()

        local hcfg = deep_copy(require("config"))
        hcfg.seat_types = { [1] = "human", [2] = "human", [3] = "human", [4] = "human" }
        hcfg.debug_log = false
        local ccfg = deep_copy(hcfg)

        local board = env.make_vanilla_board()
        local pc1 = env.make_pc("Host", true)
        local pc2 = env.make_pc("Client2", false)
        local p1 = env.attach_player_pawn_methods(env.make_actor("BP_Player_C", "/Game/Blueprints"))
        local p2 = env.attach_player_pawn_methods(env.make_actor("BP_Player_C", "/Game/Blueprints"))
        pc1:Possess(p1); pc2:Possess(p2)

        local Controller = require("controller")
        local host = Controller.new(hcfg)
        local client = Controller.new(ccfg)
        client.session_mgr.is_host = false
        client.session_mgr.is_online = true
        client.session_mgr.local_seat = 2

        host.session_mgr.is_host = true
        host.session_mgr.is_online = true
        host:start_or_rebuild_match(board)
        host.session_mgr.is_online = true

        -- Pipe all chunked frames delivered to client pawn `p2._recv_msgs` into client NetTransport
        host:broadcast_full_state()
        T.assert_true(#p2._recv_msgs >= 3, "host emitted CFG + SEATS + chunked SYNC frames")
        for _, raw in ipairs(p2._recv_msgs) do
            client.net:handle_raw_text(raw, "host")
        end
        p2._recv_msgs = {}

        T.assert_true(client.game ~= nil, "client reconstructed 4P game from chunked SYNC")
        T.assert_eq(client.game:serialize(), host.game:serialize(), "client matches host bit-for-bit")

        -- Host plays Seat 1 opening move -> APPLY frame piped to client
        host:submit_move(1, 6, 1, 6, 3)
        for _, raw in ipairs(p2._recv_msgs) do
            client.net:handle_raw_text(raw, "host")
        end
        p2._recv_msgs = {}
        T.assert_eq(client.game.turn, 2)
        T.assert_true(client.game:get_piece_at(6, 3) ~= nil, "client applied Seat 1 move")

        -- Client sends MOV for Seat 2 -> Host validates & broadcasts APPLY back!
        local NetProtocol = require("core.net_protocol")
        host.net:handle_raw_text(NetProtocol.encode(10, "MOV", NetProtocol.pack_move(2, 1, 6, 3, 6)), "p2")
        T.assert_eq(host.game.turn, 3, "host accepted Seat 2 client move")
        for _, raw in ipairs(p2._recv_msgs) do
            client.net:handle_raw_text(raw, "host")
        end
        T.assert_eq(client.game.turn, 3, "client synced to Seat 3 turn")
        T.assert_true(client.game:get_piece_at(3, 6) ~= nil)

        host:shutdown()
        clear_ue4ss_globals()
    end)

    T.test("UMG_ChatLog_C hides [4P:...] frames while keeping regular player chat", function()
        local env = setup_mock_ue4ss()
        local NetTransport = require("ue.net_transport")
        local cfg = deep_copy(require("config"))
        local rx_packets = {}
        local nt = NetTransport.new(cfg, function(pkt) rx_packets[#rx_packets + 1] = pkt end)

        local chat_log = env.make_actor("UMG_ChatLog_C", "/Game/UI")
        local function make_msg_widget(txt)
            local w = env.make_actor("UMG_ChatMessage_C", "/Game/UI")
            w._vis = 0
            w._removed = false
            w.ChatMessage = {
                IsValid = function() return true end,
                GetText = function() return txt end,
            }
            function w:SetVisibility(v) self._vis = v end
            function w:RemoveFromParent() self._removed = true end
            return w
        end

        local w_proto = make_msg_widget("[4P:1:1:RESET:1]")
        local w_human = make_msg_widget("gl hf everyone!")
        chat_log.ChatMessages = env.make_tarray({ w_human, w_proto })

        nt:suppress_chat_widget(chat_log, "[4P:1:1:RESET:1]")
        T.assert_eq(w_proto._vis, 1, "protocol widget collapsed")
        T.assert_true(w_proto._removed, "protocol widget removed")
        T.assert_eq(w_human._vis, 0, "normal chat untouched")

        -- Verify echo skipping vs remote reception
        nt:handle_raw_text("[4P:1:9:HELLO:1.0.0]", "peer2")
        T.assert_eq(#rx_packets, 1)
        T.assert_eq(rx_packets[1].cmd, "HELLO")

        clear_ue4ss_globals()
    end)

    T.test("HUD overlay draws in EN and RU, navigates menu, and diagnostics generates report", function()
        local env = setup_mock_ue4ss()
        local Compat = require("ue.compat")
        local Diagnostics = require("ue.diagnostics")
        Compat._hooks = {}

        local cfg = deep_copy(require("config"))
        cfg.game_mode = "teams_2v2"
        cfg.debug_log = false
        local board = env.make_vanilla_board()
        board.LocalMultiplayer = true

        local Controller = require("controller")
        local ctrl = Controller.new(cfg)
        ctrl:boot()
        env.flush_delays()

        -- Mock HUD actor capturing DrawRect / DrawText calls
        local hud = env.make_actor("HUD", "/Script/Engine")
        hud._rects, hud._texts = 0, {}
        function hud:DrawRect() self._rects = self._rects + 1 end
        function hud:DrawText(str) self._texts[#self._texts + 1] = str end

        -- Without Roboto, language="ru" safely falls back to ASCII EN
        cfg.hud.language = "ru"
        ctrl.hud:toggle_menu()
        ctrl.hud:draw(hud, 1920, 1080, ctrl)
        T.assert_true(hud._rects > 160, "drew bar + menu + 160 minimap squares")
        T.assert_false(ctrl.hud.font_has_cyrillic)

        -- With Roboto loaded, language="ru" renders Russian strings
        env.static_objs["/Engine/EngineFonts/Roboto.Roboto"] = { IsValid = function() return true end }
        ctrl.hud.font_probed = false
        hud._texts = {}
        ctrl.hud:draw(hud, 1920, 1080, ctrl)
        T.assert_true(ctrl.hud.font_has_cyrillic)
        local found_ru = false
        for _, line in ipairs(hud._texts) do
            if line:find("Режим на 4 игроков", 1, true) then found_ru = true; break end
        end
        T.assert_true(found_ru, "Russian menu rendered with Roboto")

        -- Diagnostics report contains key sections
        local rep = Diagnostics.collect_report(ctrl)
        T.assert_true(rep:find("BP_ChessBoard_C", 1, true) ~= nil)
        T.assert_true(rep:find("spawned_wing_squares=96", 1, true) ~= nil)

        -- Console 4p_move executes move d2->d4
        env.console_cmds["4p_move"]("4p_move d2 d4", { "d2", "d4" })
        T.assert_true(ctrl.game:get_piece_at(3, 3) ~= nil, "console 4p_move d2 d4 succeeded")

        ctrl:shutdown()
        clear_ue4ss_globals()
    end)

    T.test("UE: Key.INS/UP_ARROW aliases & UE4SS v4 delayed-action error fallback", function()
        local env = setup_mock_ue4ss()
        -- Use exact RE-UE4SS v4.0.0 key table names (INS, UP_ARROW, DOWN_ARROW, LEFT_ARROW, RIGHT_ARROW)
        _G.Key = {
            INS = 0x2D, F8 = 0x77, UP_ARROW = 0x26, DOWN_ARROW = 0x28,
            LEFT_ARROW = 0x25, RIGHT_ARROW = 0x27, RETURN = 0x0D,
            M = 0x4D, TAB = 0x09, F6 = 0x75, F7 = 0x76, F9 = 0x78, F10 = 0x79,
        }
        -- Simulate RE-UE4SS v4.0.0 throwing when EngineTick AOB scan failed
        local async_loops = 0
        local fallback_delays = 0
        _G.ExecuteInGameThreadWithDelay = function()
            error("Neither EngineTick nor ProcessEvent hooks are available")
        end
        _G.LoopInGameThreadWithDelay = function()
            error("Neither EngineTick nor ProcessEvent hooks are available")
        end
        _G.ExecuteWithDelay = function(_ms, cb)
            fallback_delays = fallback_delays + 1
            cb()
        end
        _G.LoopAsync = function(_ms, _cb)
            async_loops = async_loops + 1
        end

        local Compat = require("ue.compat")
        local pressed = 0
        -- Both canonical UE4SS names and legacy aliases (INSERT / UP) bind cleanly
        T.assert_true(Compat.bind_key("INS", function() pressed = pressed + 1 end), "INS bound")
        T.assert_true(Compat.bind_key("INSERT", function() pressed = pressed + 1 end), "INSERT alias bound")
        T.assert_true(Compat.bind_key("UP", function() pressed = pressed + 1 end), "UP alias bound")
        T.assert_true(Compat.bind_key("UP_ARROW", function() pressed = pressed + 1 end), "UP_ARROW bound")
        T.assert_true(env.keybinds[0x2D] ~= nil, "INS code registered")
        T.assert_true(env.keybinds[0x26] ~= nil, "UP_ARROW code registered")

        local fired = false
        Compat.delay_ms(100, function() fired = true end)
        T.assert_true(fired, "delay_ms fell back to ExecuteWithDelay")
        T.assert_eq(fallback_delays, 1)

        local stop = Compat.loop_ms(200, function() return false end)
        T.assert_eq(async_loops, 1, "loop_ms fell back to LoopAsync")
        stop()

        clear_ue4ss_globals()
    end)

    T.test("UE: Native UMG viewport overlay renders badge, menu (EN & RU), toast without AHUD", function()
        local env = setup_mock_ue4ss()
        local pc = env.make_actor("PlayerController", "/Script/Engine")
        function pc:IsLocalController() return true end

        local created_widgets = {}
        local function make_slot()
            return {
                IsValid = function() return true end,
                SetAutoSize = function() end,
                SetPosition = function() end,
                SetSize = function() end,
                SetZOrder = function() end,
            }
        end
        env.static_objs["/Script/UMG.Border"] = { IsValid = function() return true end, _cls = "Border" }
        env.static_objs["/Game/Blueprints/UI/HUD/UMG_ChatMessage.UMG_ChatMessage_C"] = { IsValid = function() return true end }
        env.static_objs["/Script/UMG.Default__WidgetLayoutLibrary"] = {
            IsValid = function() return true end,
            GetViewportSize = function() return { X = 1920, Y = 1080 } end,
            GetViewportScale = function() return 1.0 end,
        }
        _G.StaticConstructObject = function()
            return {
                IsValid = function() return true end,
                SetVisibility = function() end,
                SetBrushColor = function() end,
            }
        end
        env.static_objs["/Script/UMG.Default__WidgetBlueprintLibrary"] = {
            IsValid = function() return true end,
            Create = function()
                local w = {
                    _in_vp = false,
                    _vis = 3,
                    _text = "",
                    IsValid = function() return true end,
                    IsInViewport = function(self) return self._in_vp end,
                    AddToViewport = function(self, z) self._in_vp = true; self._z = z end,
                    SetVisibility = function(self, v) self._vis = v end,
                    SetPositionInViewport = function() end,
                    SetDesiredSizeInViewport = function() end,
                    ForceLayoutPrepass = function() end,
                    GetDesiredSize = function() return { X = 400, Y = 40 } end,
                    SetRenderScale = function() end,
                    PlayerName = {
                        IsValid = function() return true end,
                        SetText = function() end,
                        SetVisibility = function() end,
                    },
                    WidgetTree = {
                        IsValid = function() return true end,
                        RootWidget = {
                            IsValid = function() return true end,
                            GetClass = function()
                                return {
                                    IsValid = function() return true end,
                                    GetFName = function() return { ToString = function() return "CanvasPanel" end } end,
                                }
                            end,
                            AddChildToCanvas = function() return make_slot() end,
                        },
                    },
                }
                w.ChatMessage = {
                    IsValid = function() return true end,
                    SetColorAndOpacity = function() end,
                    SetText = function(_self, ft)
                        w._text = type(ft) == "table" and tostring(ft.text or ft[1] or "") or tostring(ft)
                    end,
                }
                created_widgets[#created_widgets + 1] = w
                return w
            end,
        }
        _G.FText = function(s) return { text = tostring(s) } end

        local cfg = deep_copy(require("config"))
        cfg.debug_log = false
        cfg.hud.language = "ru"
        local Controller = require("controller")
        local ctrl = Controller.new(cfg)
        ctrl:boot()
        env.flush_delays()

        -- Even with no AHUD:ReceiveDrawHUD call, UMG badge + toast rendered in viewport
        T.assert_true(ctrl.hud.umg.available == true, "UMG overlay became available")
        T.assert_true(ctrl.hud.umg.boxes.badge ~= nil, "badge box created")
        T.assert_true(ctrl.hud.umg.boxes.badge.widget._text:find("FPSChess4P", 1, true) ~= nil, "badge text set")

        -- Open menu via console command 4p_menu -> Cyrillic Russian menu rendered natively
        env.console_cmds["4p_menu"]("4p_menu", {})
        T.assert_true(ctrl.hud.menu_open, "menu opened via 4p_menu")
        T.assert_true(ctrl.hud.umg.boxes.menu ~= nil, "menu box created")
        T.assert_true(ctrl.hud.umg.boxes.menu.widget._text:find("Режим на 4 игроков", 1, true) ~= nil, "RU menu text rendered")
        T.assert_eq(ctrl.hud.umg.boxes.menu.widget._vis, 3, "menu visible (HitTestInvisible)")

        -- Close menu -> collapsed (no RemoveFromParent crash)
        ctrl.hud:toggle_menu()
        ctrl.hud:sync_umg(ctrl, true)
        T.assert_eq(ctrl.hud.umg.boxes.menu.widget._vis, 1, "menu collapsed when closed")

        -- Cleanup hides boxes
        ctrl:shutdown()
        T.assert_eq(ctrl.hud.umg.boxes.badge.widget._vis, 1, "badge hidden on shutdown")
        _G.StaticConstructObject = nil
        clear_ue4ss_globals()
    end)

    T.test("UE: Compat.call invokes RE-UE4SS UFunction-like callable objects (type ~= 'function')", function()
        local Compat = require("ue.compat")
        -- Simulate RE-UE4SS LuaType::UFunction userdata whose type() is NOT "function" (uses __call metamethod)
        local function make_ufunc(impl)
            return setmetatable({}, {
                __metatable = "locked",
                __call = function(_self, obj, ...)
                    return impl(obj, ...)
                end,
            })
        end

        local fake_actor = {
            _x = 42,
            IsValid = function() return true end,
            K2_GetActorLocation = make_ufunc(function(self)
                return { X = self._x, Y = 10, Z = 5 }
            end),
            K2_SetActorLocation = make_ufunc(function(self, v)
                self._x = v.X
                return true
            end),
        }
        T.assert_true(type(fake_actor.K2_GetActorLocation) ~= "function", "sanity: not raw lua function")

        local loc = Compat.get_actor_location(fake_actor)
        T.assert_true(loc ~= nil and loc.X == 42, "get_actor_location invoked __call UFunction")
        T.assert_true(Compat.set_actor_location(fake_actor, { X = 99, Y = 0, Z = 0 }, true))
        T.assert_eq(fake_actor._x, 99, "set_actor_location mutated actor through __call UFunction")

        local ok_missing = Compat.call(fake_actor, "NonExistentMethod")
        T.assert_false(ok_missing, "missing method returns false cleanly")
    end)

    T.test("UE: UMG overlay falls back to host CanvasPanel on Main Menu when UMG_ChatMessage_C is unloaded", function()
        local env = setup_mock_ue4ss()
        local function ufunc(impl)
            return setmetatable({}, { __call = function(_, obj, ...) return impl(obj, ...) end })
        end

        local pc = env.make_actor("PlayerController", "/Script/Engine")
        pc.IsLocalController = ufunc(function() return true end)

        -- Existing main menu TextBlock providing a live game font
        local sample_font = { FontObject = { IsValid = function() return true end }, Size = 20 }
        local sample_tb = env.make_actor("TextBlock", "/Script/UMG")
        sample_tb.Font = sample_font

        -- Active main-menu UserWidget in viewport with CanvasPanel root (UMG_ChatMessage_C NOT loaded!)
        local children = {}
        local host_canvas = {
            IsValid = function() return true end,
            GetClass = function()
                return {
                    IsValid = function() return true end,
                    GetFName = function() return { ToString = function() return "CanvasPanel" end } end,
                }
            end,
            AddChildToCanvas = ufunc(function(_self, child)
                children[#children + 1] = child
                return {
                    IsValid = function() return true end,
                    SetAutoSize = ufunc(function() end),
                    SetPosition = ufunc(function() end),
                    SetSize = ufunc(function() end),
                    SetZOrder = ufunc(function() end),
                }
            end),
        }
        local host_widget = env.make_actor("UserWidget", "/Script/UMG")
        host_widget.IsInViewport = ufunc(function() return true end)
        host_widget.WidgetTree = { IsValid = function() return true end, RootWidget = host_canvas }

        local border_cls = { IsValid = function() return true end, _kind = "Border" }
        local text_cls = { IsValid = function() return true end, _kind = "TextBlock" }
        env.static_objs["/Script/UMG.Border"] = border_cls
        env.static_objs["/Script/UMG.TextBlock"] = text_cls
        env.static_objs["/Script/UMG.Default__WidgetLayoutLibrary"] = {
            IsValid = function() return true end,
            GetViewportSize = ufunc(function() return { X = 1920, Y = 1080 } end),
            GetViewportScale = ufunc(function() return 1.0 end),
        }
        _G.StaticConstructObject = function(cls)
            local obj = {
                _kind = cls._kind,
                _vis = 3,
                _text = "",
                _font_copied = false,
                IsValid = function() return true end,
                SetVisibility = ufunc(function(self, v) self._vis = v end),
                SetBrushColor = ufunc(function() end),
                SetColorAndOpacity = ufunc(function() end),
                SetFont = ufunc(function(self, f) self.Font = f; self._font_copied = true end),
                SetText = ufunc(function(self, ft)
                    self._text = type(ft) == "table" and tostring(ft.text or "") or tostring(ft)
                end),
            }
            return obj
        end
        _G.FText = setmetatable({}, { __call = function(_, s) return { text = tostring(s) } end })

        local cfg = deep_copy(require("config"))
        cfg.debug_log = false
        local Controller = require("controller")
        local ctrl = Controller.new(cfg)
        ctrl:boot()
        env.flush_delays()

        T.assert_true(ctrl.hud.umg.available == true, "host_canvas strategy succeeded")
        T.assert_eq(ctrl.hud.umg.boxes.badge.strategy, "host_canvas")
        T.assert_true(ctrl.hud.umg.boxes.badge.label._font_copied, "copied game font from live TextBlock")
        T.assert_true(ctrl.hud.umg.boxes.badge.label._text:find("FPSChess4P", 1, true) ~= nil, "badge text rendered")

        ctrl.hud:toggle_menu()
        ctrl.hud:sync_umg(ctrl, true)
        T.assert_true(ctrl.hud.umg.boxes.menu ~= nil and ctrl.hud.umg.boxes.menu.label._text:find("FPS CHESS 4P MOD", 1, true) ~= nil)

        ctrl:shutdown()
        T.assert_eq(ctrl.hud.umg.boxes.badge.bg._vis, 1)
        T.assert_eq(ctrl.hud.umg.boxes.badge.label._vis, 1)
        _G.StaticConstructObject = nil
        clear_ue4ss_globals()
    end)

    T.test("UE: 3-player ffa_3p mode patches session to 3 slots, spawns 48 pieces, tags [3P], shows OFF (3P) for Seat 4", function()
        local env = setup_mock_ue4ss()
        local cfg = deep_copy(require("config"))
        cfg.game_mode = "ffa_3p"
        cfg.debug_log = false
        local board = env.make_vanilla_board()
        board.LocalMultiplayer = true

        local Controller = require("controller")
        local ctrl = Controller.new(cfg)
        ctrl:boot()
        env.flush_delays()

        -- 3P match built with 48 pieces and 96 wing squares
        local pcount = 0
        for _ in pairs(ctrl.board_bridge.piece_actors) do pcount = pcount + 1 end
        T.assert_eq(pcount, 48, "spawned 48 piece actors in ffa_3p")
        T.assert_eq(#ctrl.board_bridge.spawned_squares, 96, "still 160-square cross board")

        -- AdvancedSessions patched to 3 slots (not 4) when game_mode == ffa_3p
        local pub = make_param(2)
        env.fire_hook("/Script/AdvancedSessions.CreateSessionCallbackProxyAdvanced:CreateAdvancedSession",
            nil, nil, nil, nil, pub, make_param(0))
        T.assert_eq(pub:get(), 3, "PublicConnections bumped 2 -> 3 for ffa_3p")

        -- Menu shows OFF (3P) for Seat 4
        local S = ctrl.hud:get_umg_strings("en")
        T.assert_eq(ctrl.hud:_format_item_value("game_mode", S, ctrl.session_mgr), "3P FFA")
        T.assert_eq(ctrl.hud:_format_item_value("seat4", S, ctrl.session_mgr), "OFF (3P)")

        -- Switching via console command `4p_mode 4p` auto-rebuilds to 64 pieces; `4p_mode 3p` returns to 48
        env.console_cmds["4p_mode"]("4p_mode 4p", { "4p" })
        local pcount4 = 0
        for _ in pairs(ctrl.board_bridge.piece_actors) do pcount4 = pcount4 + 1 end
        T.assert_eq(pcount4, 64, "rebuilt to 64 pieces on 4p_mode 4p")

        env.console_cmds["4p_mode"]("4p_mode 3p", { "3p" })
        local pcount3 = 0
        for _ in pairs(ctrl.board_bridge.piece_actors) do pcount3 = pcount3 + 1 end
        T.assert_eq(pcount3, 48, "rebuilt back to 48 pieces on 4p_mode 3p")

        ctrl:shutdown()
        clear_ue4ss_globals()
    end)

    T.test("UE: tint_actor_meshes avoids false param cache and uses BasicShapeMaterial fallback when allowed", function()
        local env = setup_mock_ue4ss()
        local Reflection = require("ue.reflection")
        Reflection.clear_cache()

        -- Register mock BasicShapeMaterial in StaticFindObject
        local basic_mat = env.make_actor("Material", "/Engine/BasicShapes", "BasicShapeMaterial")
        local orig_sfo = _G.StaticFindObject
        _G.StaticFindObject = function(path)
            if path == "/Engine/BasicShapes/BasicShapeMaterial.BasicShapeMaterial" then
                return basic_mat
            end
            return orig_sfo(path)
        end

        local native_mat = env.make_actor("Material", "/Game/Materials", "M_ChessPiece")
        local created_from = nil
        local written_params = {}
        local piece = env.make_actor("BP_Piece_C", "/Game/Blueprints")
        piece.StaticMesh = {
            IsValid = function() return true end,
            GetNumMaterials = function() return 1 end,
            GetMaterial = function() return native_mat end,
            CreateDynamicMaterialInstance = function(_, _, src_mat)
                created_from = src_mat
                return {
                    IsValid = function() return true end,
                    GetClass = function() return { IsValid = function() return true end, GetFName = function() return { ToString = function() return "MaterialInstanceDynamic" end } end } end,
                    SetVectorParameterValue = function(_, fn, col)
                        local k = type(fn) == "table" and fn:ToString() or tostring(fn)
                        written_params[k] = col
                    end,
                    K2_GetVectorParameterValue = function() return { R = 0, G = 0, B = 0, A = 0 } end,
                }
            end,
            SetMaterial = function() end,
        }

        -- Red (Seat 3) / Blue (Seat 2) pass allow_basic_fallback=true -> switches to BasicShapeMaterial + "Color"
        local ok_red = Reflection.tint_actor_meshes(piece, { R = 0.9, G = 0.15, B = 0.15, A = 1.0 }, nil, true)
        T.assert_true(ok_red, "tint applied via BasicShapeMaterial")
        T.assert_true(created_from == basic_mat, "switched native parameterless material to BasicShapeMaterial")
        T.assert_near(written_params["Color"].R, 0.9, 1e-3, "Color param set to red")

        -- White/Black pass allow_basic_fallback=false -> keeps native material and tries ALL params (never caches false positive)
        created_from = nil
        written_params = {}
        local ok_nat = Reflection.tint_actor_meshes(piece, { R = 0.1, G = 0.1, B = 0.1, A = 1.0 }, { "BaseColor", "Color", "Tint" }, false)
        T.assert_true(ok_nat, "tint tried candidate params on native material")
        T.assert_true(created_from == native_mat, "kept native material when fallback disabled")
        T.assert_true(written_params["BaseColor"] ~= nil and written_params["Color"] ~= nil and written_params["Tint"] ~= nil,
            "all candidate parameter names tried without false cache lock-in")

        clear_ue4ss_globals()
    end)

    T.test("UE: UMG chat_message anchors badge top-left, attaches external host Border, and renders 14-row minimap", function()
        local env = setup_mock_ue4ss()
        local Reflection = require("ue.reflection")
        Reflection.clear_cache()

        local pc = env.make_pc("Host", true)
        local board = env.make_vanilla_board()
        board.LocalMultiplayer = true

        -- Active game UserWidget with CanvasPanel root (for external dark Border backing)
        local host_slots = {}
        local host_canvas = {
            IsValid = function() return true end,
            GetClass = function() return { IsValid = function() return true end, GetFName = function() return { ToString = function() return "CanvasPanel" end } end } end,
            AddChildToCanvas = function(_, child)
                local s = {
                    child = child,
                    IsValid = function() return true end,
                    SetAutoSize = function(self, v) self._auto = v end,
                    SetPosition = function(self, p) self._pos = p end,
                    SetSize = function(self, sz) self._size = sz end,
                    SetZOrder = function(self, z) self._z = z end,
                }
                host_slots[#host_slots + 1] = s
                return s
            end,
        }
        local host_w = env.make_actor("UserWidget", "/Game/UI", "GameHUD")
        host_w.IsInViewport = function() return true end
        host_w.WidgetTree = { IsValid = function() return true end, RootWidget = host_canvas }

        -- Mock UMG_ChatMessage_C whose root is a HorizontalBox (NOT CanvasPanel), matching live FPS Chess
        local hbox_root = {
            IsValid = function() return true end,
            GetClass = function() return { IsValid = function() return true end, GetFName = function() return { ToString = function() return "HorizontalBox" end } end } end,
        }
        local msg_cls = env.make_actor("BlueprintGeneratedClass", "/Game/Blueprints/UI/HUD", "UMG_ChatMessage_C")
        local border_cls = env.make_actor("Class", "/Script/UMG", "Border")
        local widget_lib = {
            IsValid = function() return true end,
            Create = function()
                local lbl = {
                    IsValid = function() return true end,
                    SetText = function(self, ft) self._text = ft.text or tostring(ft) end,
                    SetColorAndOpacity = function() end,
                    SetShadowOffset = function(self, o) self._shadow = o end,
                    SetShadowColorAndOpacity = function() end,
                }
                return {
                    IsValid = function() return true end,
                    ChatMessage = lbl,
                    WidgetTree = { IsValid = function() return true end, RootWidget = hbox_root },
                    AddToViewport = function(self) self._in_vp = true end,
                    IsInViewport = function(self) return self._in_vp == true end,
                    SetVisibility = function(self, v) self._vis = v end,
                    SetPositionInViewport = function(self, p) self._pos = p end,
                    SetDesiredSizeInViewport = function(self, sz) self._size = sz end,
                    SetAlignmentInViewport = function(self, a) self._align = a end,
                    SetRenderTransformPivot = function(self, p) self._pivot = p end,
                    ForceLayoutPrepass = function() end,
                    GetDesiredSize = function() return { X = 300, Y = 400 } end,
                    SetRenderScale = function(self, sc) self._scale = sc end,
                }
            end,
        }
        local layout_lib = {
            IsValid = function() return true end,
            GetViewportSize = function() return { X = 1920, Y = 1080 } end,
            GetViewportScale = function() return 1.0 end,
        }

        local orig_sfo = _G.StaticFindObject
        _G.StaticFindObject = function(path)
            if path == "/Script/UMG.Default__WidgetBlueprintLibrary" then return widget_lib end
            if path == "/Script/UMG.Default__WidgetLayoutLibrary" then return layout_lib end
            if path == "/Game/Blueprints/UI/HUD/UMG_ChatMessage.UMG_ChatMessage_C" then return msg_cls end
            if path == "/Script/UMG.Border" then return border_cls end
            return orig_sfo(path)
        end
        _G.StaticConstructObject = function()
            return {
                IsValid = function() return true end,
                Background = { DrawAs = 0 },
                SetVisibility = function(self, v) self._vis = v end,
                SetBrushColor = function(self, c) self._col = c end,
            }
        end
        _G.FText = setmetatable({}, { __call = function(_, s) return { text = tostring(s) } end })

        local cfg = deep_copy(require("config"))
        cfg.game_mode = "ffa_3p"
        cfg.hud.show_minimap = true
        cfg.debug_log = false
        local Controller = require("controller")
        local ctrl = Controller.new(cfg)
        ctrl:boot()
        env.flush_delays()

        local badge = ctrl.hud.umg.boxes.badge
        T.assert_true(badge ~= nil and badge.strategy == "chat_message", "badge uses chat_message")
        T.assert_true(badge.bg_is_external == true and badge.bg ~= nil, "attached external host Border backing")
        T.assert_eq(badge.bg.Background.DrawAs, 3, "Border Background.DrawAs set to Box (3)")
        T.assert_near(badge.bg_slot._pos.X, 16, 1e-3, "badge anchored at top-left X=16 (clear of centered Waiting text)")
        T.assert_true(badge.label._shadow ~= nil, "drop shadow applied for readability")

        local mm = ctrl.hud.umg.boxes.minimap
        T.assert_true(mm ~= nil, "minimap box created")
        T.assert_near(mm.widget._pivot.X, 0.0, 1e-3, "minimap scales from top-left pivot (0,0)")
        T.assert_near(mm.widget._pivot.Y, 0.0, 1e-3, "minimap scales from top-left pivot Y=0")
        T.assert_true(mm.bg_slot._pos.Y + mm.bg_slot._size.Y <= 1080 - 40, "minimap stays clear above bottom edge")
        T.assert_true(mm.label._text:find("14 | ", 1, true) ~= nil and mm.label._text:find("01 | ", 1, true) ~= nil,
            "compact minimap includes all 14 ranks from 14 down to 01")

        ctrl:shutdown()
        T.assert_eq(badge.bg._vis, 1, "external backing Border collapsed on shutdown")
        _G.StaticConstructObject = nil
        clear_ue4ss_globals()
    end)
end

return M
