-- FPSChess4P — UE4SS Lua Mod Entry Point
-- Adds 4-Player Mode (FFA & 2v2 Teams) on a 14x14 cross board (160 squares)
-- with 1v1 duels (+2 spectators), 2v2 team skirmishes, and 4-player Royal Rumble king battles.
-- Compatible with RE-UE4SS v3.0.1 and v4.0.0+ on FPS Chess (Steam AppID 2021910, UE 4.26).

-- Ensure relative `require()` resolves inside Mods/FPSChess4P/Scripts regardless of CWD
local MOD_ROOT_DIR = nil
local function ensure_script_path()
    local info = debug and debug.getinfo and debug.getinfo(1, "S")
    local src = info and info.source or ""
    if src:sub(1, 1) == "@" then
        local dir = src:sub(2):match("^(.*)[/\\][^/\\]+$")
        if dir and dir ~= "" then
            local pattern = dir .. "/?.lua;" .. dir .. "/?/init.lua"
            if not package.path:find(dir, 1, true) then
                package.path = pattern .. ";" .. package.path
            end
            local parent = dir:match("^(.*)[/\\][^/\\]+$")
            if parent and parent ~= "" then
                MOD_ROOT_DIR = parent
            end
        end
    end
end

ensure_script_path()
_G.__FPSChess4PModRoot = MOD_ROOT_DIR

local function deep_merge(dst, src)
    for k, v in pairs(src) do
        if type(v) == "table" and type(dst[k]) == "table" then
            deep_merge(dst[k], v)
        else
            dst[k] = v
        end
    end
    return dst
end

local Config = require("config")
local Compat = require("ue.compat")

-- Mirror logs into <mod_root>/boot.log so startup diagnostics are always visible even when UE4SS console is hidden
local boot_log_file = nil
local function open_boot_log()
    local targets = {}
    if MOD_ROOT_DIR then
        targets[#targets + 1] = MOD_ROOT_DIR .. "/boot.log"
    end
    targets[#targets + 1] = "ue4ss/Mods/FPSChess4P/boot.log"
    targets[#targets + 1] = "Mods/FPSChess4P/boot.log"
    for _, p in ipairs(targets) do
        local f = io.open(p, "w")
        if f then
            boot_log_file = f
            f:write(string.format("[FPSChess4P] main.lua loaded (%s), root=%s\n",
                os.date("%Y-%m-%d %H:%M:%S"), tostring(MOD_ROOT_DIR)))
            f:flush()
            return
        end
    end
end

pcall(open_boot_log)
if boot_log_file then
    local line_count = 0
    Compat.set_log_sink(function(_level, _msg, line)
        if boot_log_file and line_count < 2000 then
            line_count = line_count + 1
            pcall(function()
                boot_log_file:write(line)
                boot_log_file:flush()
            end)
        end
    end)
end

-- Optional user overrides kept outside updates (supports both v3 Mods/ and v4 ue4ss/Mods/)
local user_cfg_candidates = {}
if MOD_ROOT_DIR then
    user_cfg_candidates[#user_cfg_candidates + 1] = MOD_ROOT_DIR .. "/user_config.lua"
end
user_cfg_candidates[#user_cfg_candidates + 1] = "ue4ss/Mods/FPSChess4P/user_config.lua"
user_cfg_candidates[#user_cfg_candidates + 1] = "Mods/FPSChess4P/user_config.lua"
user_cfg_candidates[#user_cfg_candidates + 1] = "user_config.lua"

for _, candidate in ipairs(user_cfg_candidates) do
    local ok, user_tbl = pcall(dofile, candidate)
    if ok and type(user_tbl) == "table" then
        deep_merge(Config, user_tbl)
        Compat.info("Loaded user_config.lua from %s", candidate)
        break
    end
end

local Controller = require("controller")

-- Store singleton on _G so UE4SS hot-reload cleans up cleanly if re-executed
if _G.__FPSChess4PController and type(_G.__FPSChess4PController.shutdown) == "function" then
    pcall(function() _G.__FPSChess4PController:shutdown() end)
end

local instance = Controller.new(Config)
_G.__FPSChess4PController = instance

local ok_boot, boot_err = xpcall(function()
    instance:boot()
end, function(e)
    return (debug and debug.traceback) and debug.traceback(tostring(e), 2) or tostring(e)
end)

if not ok_boot then
    Compat.err("FATAL boot error:\n%s", tostring(boot_err))
else
    Compat.info("Boot completed successfully!")
end

return instance
