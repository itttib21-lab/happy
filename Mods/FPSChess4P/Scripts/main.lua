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
instance:boot()

return instance
