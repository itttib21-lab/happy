-- UE4SS v3.0.1 & v4.0.0 compatibility layer and safe UObject helpers.

local Constants = require("core.constants")

local Compat = {
    debug_enabled = true,
    _hooks = {},       -- path -> { pre = id, post = id }
    _log_sink = nil,   -- optional callback for diagnostics/tests
}

function Compat.set_debug(enabled)
    Compat.debug_enabled = (enabled == true)
end

function Compat.set_log_sink(fn)
    Compat._log_sink = fn
end

local function emit_log(level, fmt, ...)
    local ok, msg
    if select("#", ...) > 0 then
        ok, msg = pcall(string.format, fmt, ...)
        if not ok then
            msg = tostring(fmt) .. " (format error: " .. tostring(msg) .. ")"
        end
    else
        msg = tostring(fmt)
    end
    local line = string.format("[%s][%s] %s\n", Constants.MOD_NAME, level, msg)
    if Compat._log_sink then
        Compat._log_sink(level, msg, line)
    end
    if type(print) == "function" then
        print(line)
    end
end

function Compat.log(fmt, ...)
    if Compat.debug_enabled then
        emit_log("INFO", fmt, ...)
    end
end

function Compat.info(fmt, ...)
    emit_log("INFO", fmt, ...)
end

function Compat.warn(fmt, ...)
    emit_log("WARN", fmt, ...)
end

function Compat.err(fmt, ...)
    emit_log("ERROR", fmt, ...)
end

--- Safe validity check compatible with both UE4SS v3.x (may return nil) and v4.0+ (returns invalid UObject).
function Compat.is_valid(obj)
    if obj == nil then
        return false
    end
    local ok, valid = pcall(function()
        return obj:IsValid()
    end)
    return ok and valid == true
end

--- Unique stable string key for a UObject instance (prefers GetAddress, falls back to GetFullName / tostring).
function Compat.obj_key(obj)
    if not Compat.is_valid(obj) then
        return nil
    end
    local ok, addr = pcall(function() return obj:GetAddress() end)
    if ok and addr ~= nil and addr ~= 0 then
        return tostring(addr)
    end
    local ok2, full = pcall(function() return obj:GetFullName() end)
    if ok2 and full then
        return full
    end
    return tostring(obj)
end

function Compat.get_full_name(obj)
    if not Compat.is_valid(obj) then return nil end
    local ok, name = pcall(function() return obj:GetFullName() end)
    return ok and name or nil
end

function Compat.get_short_name(obj)
    if not Compat.is_valid(obj) then return nil end
    local ok, name = pcall(function()
        local fn = obj:GetFName()
        return fn and fn:ToString() or nil
    end)
    if ok and name then return name end
    local full = Compat.get_full_name(obj)
    if full then
        return full:match("([^%./: ]+)$")
    end
    return nil
end

function Compat.get_class(obj)
    if not Compat.is_valid(obj) then return nil end
    local ok, cls = pcall(function() return obj:GetClass() end)
    if ok and Compat.is_valid(cls) then
        return cls
    end
    return nil
end

--- Safe property read.
function Compat.get_prop(obj, prop_name)
    if not Compat.is_valid(obj) then return nil end
    local ok, val = pcall(function()
        return obj[prop_name]
    end)
    if ok then
        return val
    end
    return nil
end

--- Safe property write.
function Compat.set_prop(obj, prop_name, value)
    if not Compat.is_valid(obj) then return false end
    local ok, err = pcall(function()
        obj[prop_name] = value
    end)
    if not ok then
        Compat.log("set_prop failed (%s): %s", tostring(prop_name), tostring(err))
    end
    return ok
end

--- Safe UFunction / method call (supports Blueprint names with spaces and UE4SS LuaType::UFunction userdata).
function Compat.call(obj, method_name, ...)
    if not Compat.is_valid(obj) then return false, "invalid_object" end
    local args = table.pack(...)
    local ok, r1, r2, r3 = pcall(function()
        local fn = obj[method_name]
        if fn == nil then
            error("missing method: " .. tostring(method_name))
        end
        -- Note: in RE-UE4SS (v3 & v4), Unreal UFunctions are userdata with __call,
        -- NOT type(fn) == "function". Call directly inside pcall so both work.
        return fn(obj, table.unpack(args, 1, args.n))
    end)
    if not ok then
        return false, r1
    end
    return true, r1, r2, r3
end

--- Convert UE4 FString / FText / FName / Lua string to plain Lua string.
function Compat.to_string(val)
    if val == nil then return "" end
    if type(val) == "string" then return val end
    if type(val) == "number" or type(val) == "boolean" then return tostring(val) end
    local ok, s = pcall(function()
        if val.ToString ~= nil then
            return val:ToString()
        end
        return tostring(val)
    end)
    return ok and tostring(s) or ""
end

--- Create an FText if UE4SS constructor is available, otherwise return plain string.
function Compat.make_ftext(str)
    str = tostring(str or "")
    if FText ~= nil then
        local ok, ft = pcall(FText, str)
        if ok and ft ~= nil then
            return ft
        end
    end
    return str
end

--- Look up an existing FName without polluting UE4's FName table on UE4SS v4.0+.
function Compat.find_fname(str)
    if FName == nil then
        return str
    end
    if EFindName ~= nil then
        local ok_ef, find_flag = pcall(function() return EFindName.FNAME_Find end)
        if ok_ef and find_flag ~= nil then
            local ok, fn = pcall(FName, str, find_flag)
            if ok and fn ~= nil then
                local ok_idx, idx = pcall(function() return fn:GetComparisonIndex() end)
                if not ok_idx or (idx and idx ~= 0) then
                    return fn
                end
                return nil
            end
        end
    end
    local ok, fn = pcall(FName, str)
    return ok and fn or nil
end

--- Create or find an FName.
function Compat.make_fname(str)
    if FName ~= nil then
        local ok, fn = pcall(FName, str)
        if ok and fn ~= nil then return fn end
    end
    return str
end

--- Safely unwrap a UE4SS RemoteUnrealParam (or pass plain values through for unit tests).
function Compat.unwrap(param)
    if param == nil then return nil end
    if type(param) == "table" or type(param) == "userdata" then
        local ok, has_get = pcall(function() return param.get ~= nil end)
        if ok and has_get then
            local ok2, v = pcall(function() return param:get() end)
            if ok2 then return v end
        end
    end
    return param
end

--- Safely mutate a UE4SS RemoteUnrealParam in a Pre-hook.
function Compat.set_param(param, value)
    if param == nil then return false end
    local ok = pcall(function()
        param:set(value)
    end)
    return ok
end

--- Iterate a UE4SS TArray (or plain Lua array in tests) and return a Lua table of unwrapped items.
function Compat.tarray_to_list(arr)
    local out = {}
    if arr == nil then return out end
    local ok_fe = pcall(function()
        if arr.ForEach ~= nil then
            arr:ForEach(function(_, elem)
                out[#out + 1] = Compat.unwrap(elem)
            end)
        else
            for i = 1, #arr do
                out[#out + 1] = arr[i]
            end
        end
    end)
    if not ok_fe and type(arr) == "table" then
        for i = 1, #arr do
            out[#out + 1] = arr[i]
        end
    end
    return out
end

function Compat.tarray_len(arr)
    if arr == nil then return 0 end
    local ok, n = pcall(function()
        if arr.GetArrayNum ~= nil then
            return arr:GetArrayNum()
        end
        return #arr
    end)
    return (ok and type(n) == "number") and n or 0
end

--- Safely find first valid instance of short class name.
function Compat.find_first(short_class_name)
    if type(FindFirstOf) ~= "function" then return nil end
    local ok, obj = pcall(FindFirstOf, short_class_name)
    if ok and Compat.is_valid(obj) then
        return obj
    end
    return nil
end

--- Safely find all valid instances of short class name.
function Compat.find_all(short_class_name)
    local out = {}
    if type(FindAllOf) ~= "function" then return out end
    local ok, list = pcall(FindAllOf, short_class_name)
    if ok and type(list) == "table" then
        for _, obj in ipairs(list) do
            if Compat.is_valid(obj) then
                out[#out + 1] = obj
            end
        end
    end
    return out
end

function Compat.static_find(full_path)
    if type(StaticFindObject) ~= "function" then return nil end
    local ok, obj = pcall(StaticFindObject, full_path)
    if ok and Compat.is_valid(obj) then
        return obj
    end
    return nil
end

--- Deduplicated safe RegisterHook wrapper.
-- For `/Script/...` paths: `pre_or_post` runs BEFORE and optional `post_cb` runs AFTER.
-- For `/Game/...` Blueprint paths: `pre_or_post` runs AFTER execution (UE4SS semantics).
function Compat.register_hook_once(ufunc_path, pre_or_post, post_cb)
    if not ufunc_path or ufunc_path == "" then
        return false, "empty_path"
    end
    if Compat._hooks[ufunc_path] then
        return true, "already_registered"
    end
    if type(RegisterHook) ~= "function" then
        return false, "no_register_hook"
    end
    local ok, pre_id, post_id
    if post_cb then
        ok, pre_id, post_id = pcall(RegisterHook, ufunc_path, pre_or_post, post_cb)
    else
        ok, pre_id, post_id = pcall(RegisterHook, ufunc_path, pre_or_post)
    end
    if ok then
        Compat._hooks[ufunc_path] = { pre = pre_id, post = post_id }
        Compat.log("Hooked: %s", ufunc_path)
        return true, "registered"
    else
        Compat.log("Hook skipped (%s): %s", ufunc_path, tostring(pre_id))
        return false, tostring(pre_id)
    end
end

function Compat.is_hooked(ufunc_path)
    return Compat._hooks[ufunc_path] ~= nil
end

function Compat.unregister_all_hooks()
    if type(UnregisterHook) ~= "function" then
        Compat._hooks = {}
        return
    end
    for path, ids in pairs(Compat._hooks) do
        pcall(UnregisterHook, path, ids.pre, ids.post)
    end
    Compat._hooks = {}
end

--- Execute callback on the Unreal game thread safely.
function Compat.run_game_thread(fn)
    if type(ExecuteInGameThread) == "function" then
        local ok_sched, err_sched = pcall(ExecuteInGameThread, function()
            local ok, err = pcall(fn)
            if not ok then
                Compat.err("GameThread callback error: %s", tostring(err))
            end
        end)
        if ok_sched then return end
        Compat.warn("ExecuteInGameThread failed (%s); running directly", tostring(err_sched))
    end
    local ok, err = pcall(fn)
    if not ok then
        Compat.err("Callback error: %s", tostring(err))
    end
end

--- One-shot delayed execution on the game thread (UE4SS v4.0 Delayed Actions + safe v3.x fallback).
function Compat.delay_ms(ms, fn)
    local wrapped = function()
        local ok, err = pcall(fn)
        if not ok then
            Compat.err("Delayed callback error: %s", tostring(err))
        end
    end
    if type(ExecuteInGameThreadWithDelay) == "function" then
        local ok, handle = pcall(ExecuteInGameThreadWithDelay, ms, wrapped)
        if ok then
            return handle
        end
        Compat.warn("ExecuteInGameThreadWithDelay failed (%s); falling back to ExecuteWithDelay", tostring(handle))
    end
    if type(ExecuteWithDelay) == "function" then
        local ok, err = pcall(ExecuteWithDelay, ms, function()
            Compat.run_game_thread(wrapped)
        end)
        if ok then return nil end
        Compat.warn("ExecuteWithDelay failed (%s); running inline", tostring(err))
    end
    wrapped()
    return nil
end

--- Repeating timer executed on the game thread; stops when `fn()` returns true.
function Compat.loop_ms(ms, fn)
    local stopped = false
    if type(LoopInGameThreadWithDelay) == "function" then
        local handle
        local ok_loop, res_or_err = pcall(function()
            handle = LoopInGameThreadWithDelay(ms, function()
                if stopped then return true end
                local ok, should_stop = pcall(fn)
                if not ok then
                    Compat.err("Loop callback error: %s", tostring(should_stop))
                    return false
                end
                if should_stop == true then
                    stopped = true
                    if handle and type(CancelDelayedAction) == "function" then
                        pcall(CancelDelayedAction, handle)
                    end
                    return true
                end
                return false
            end)
        end)
        if ok_loop then
            return function()
                stopped = true
                if handle and type(CancelDelayedAction) == "function" then
                    pcall(CancelDelayedAction, handle)
                end
            end
        end
        Compat.warn("LoopInGameThreadWithDelay failed (%s); falling back to LoopAsync", tostring(res_or_err))
    end
    if type(LoopAsync) == "function" then
        local ok_async, err_async = pcall(LoopAsync, ms, function()
            if stopped then return true end
            Compat.run_game_thread(function()
                if stopped then return end
                local ok, should_stop = pcall(fn)
                if not ok then
                    Compat.err("Loop callback error: %s", tostring(should_stop))
                elseif should_stop == true then
                    stopped = true
                end
            end)
            return stopped
        end)
        if not ok_async then
            Compat.err("LoopAsync failed: %s", tostring(err_async))
        end
        return function()
            stopped = true
        end
    end
    return function() stopped = true end
end

local KEY_ALIASES = {
    INSERT = "INS",
    DELETE = "DEL",
    UP = "UP_ARROW",
    DOWN = "DOWN_ARROW",
    LEFT = "LEFT_ARROW",
    RIGHT = "RIGHT_ARROW",
    ENTER = "RETURN",
    ESC = "ESCAPE",
    -- Reverse aliases in case a mock or legacy table uses short names
    INS = "INSERT",
    DEL = "DELETE",
    UP_ARROW = "UP",
    DOWN_ARROW = "DOWN",
    LEFT_ARROW = "LEFT",
    RIGHT_ARROW = "RIGHT",
}

--- Safe keybind registration from string key name (e.g. "INS", "F8", "UP_ARROW").
function Compat.bind_key(key_name, fn, modifiers)
    if not key_name or key_name == "" then return false end
    if type(RegisterKeyBind) ~= "function" or Key == nil then
        return false
    end
    local resolved_name = tostring(key_name):upper()
    local ok_k, key_code = pcall(function() return Key[resolved_name] end)
    if not ok_k or key_code == nil then
        local alt = KEY_ALIASES[resolved_name]
        if alt then
            local ok_a, alt_code = pcall(function() return Key[alt] end)
            if ok_a and alt_code ~= nil then
                key_code = alt_code
                resolved_name = alt
            end
        end
    end
    if key_code == nil then
        Compat.warn("Unknown key name in config: %s", tostring(key_name))
        return false
    end
    local safe_fn = function()
        Compat.run_game_thread(fn)
    end
    local ok, err
    if modifiers and #modifiers > 0 then
        ok, err = pcall(RegisterKeyBind, key_code, modifiers, safe_fn)
    else
        ok, err = pcall(RegisterKeyBind, key_code, safe_fn)
    end
    if ok then
        Compat.log("Bound key: %s (code=%s)", resolved_name, tostring(key_code))
    else
        Compat.warn("Failed to bind key %s: %s", resolved_name, tostring(err))
    end
    return ok
end

--- Get world object from an actor or PlayerController safely.
function Compat.get_world(actor)
    if Compat.is_valid(actor) then
        local ok, w = pcall(function() return actor:GetWorld() end)
        if ok and Compat.is_valid(w) then
            return w
        end
    end
    local pc = Compat.find_first("PlayerController")
    if Compat.is_valid(pc) then
        local ok, w = pcall(function() return pc:GetWorld() end)
        if ok and Compat.is_valid(w) then
            return w
        end
    end
    return nil
end

--- Spawn an actor using UWorld:SpawnActor (UE4SS standard API).
function Compat.spawn_actor(world, actor_class, location, rotation)
    if not Compat.is_valid(world) or not Compat.is_valid(actor_class) then
        return nil
    end
    local loc = { X = location.X or 0.0, Y = location.Y or 0.0, Z = location.Z or 0.0 }
    local rot = { Pitch = rotation.Pitch or 0.0, Yaw = rotation.Yaw or 0.0, Roll = rotation.Roll or 0.0 }
    local ok, actor = pcall(function()
        return world:SpawnActor(actor_class, loc, rot)
    end)
    if ok and Compat.is_valid(actor) then
        return actor
    end
    if not ok then
        Compat.warn("SpawnActor failed: %s", tostring(actor))
    end
    return nil
end

function Compat.get_actor_location(actor)
    local ok, loc = Compat.call(actor, "K2_GetActorLocation")
    if ok and loc ~= nil then
        return { X = loc.X or 0, Y = loc.Y or 0, Z = loc.Z or 0 }
    end
    return nil
end

function Compat.set_actor_location(actor, loc, teleport)
    local v = { X = loc.X or 0, Y = loc.Y or 0, Z = loc.Z or 0 }
    local ok = Compat.call(actor, "K2_SetActorLocation", v, false, {}, teleport ~= false)
    if not ok then
        ok = Compat.call(actor, "K2_SetActorLocation", v, false, nil, teleport ~= false)
    end
    return ok
end

function Compat.get_actor_rotation(actor)
    local ok, rot = Compat.call(actor, "K2_GetActorRotation")
    if ok and rot ~= nil then
        return { Pitch = rot.Pitch or 0, Yaw = rot.Yaw or 0, Roll = rot.Roll or 0 }
    end
    return nil
end

function Compat.set_actor_rotation(actor, rot)
    local r = { Pitch = rot.Pitch or 0, Yaw = rot.Yaw or 0, Roll = rot.Roll or 0 }
    return Compat.call(actor, "K2_SetActorRotation", r, true)
end

function Compat.get_actor_scale(actor)
    local ok, s = Compat.call(actor, "GetActorScale3D")
    if ok and s ~= nil then
        return { X = s.X or 1, Y = s.Y or 1, Z = s.Z or 1 }
    end
    return { X = 1, Y = 1, Z = 1 }
end

function Compat.set_actor_scale(actor, scale)
    local v = { X = scale.X or 1, Y = scale.Y or 1, Z = scale.Z or 1 }
    return Compat.call(actor, "SetActorScale3D", v)
end

function Compat.has_authority(actor)
    if not Compat.is_valid(actor) then return true end
    local ok, auth = Compat.call(actor, "HasAuthority")
    if ok and type(auth) == "boolean" then
        return auth
    end
    local role = Compat.get_prop(actor, "Role")
    if type(role) == "number" then
        return role >= 3 -- ROLE_Authority == 3 in UE4
    end
    return true
end

function Compat.linear_color(c)
    return {
        R = (c and c.R) or 1.0,
        G = (c and c.G) or 1.0,
        B = (c and c.B) or 1.0,
        A = (c and c.A) or 1.0,
    }
end

return Compat
