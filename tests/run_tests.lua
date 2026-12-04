-- Minimal zero-dependency Lua 5.4 test runner for FPSChess4P

package.path = "Mods/FPSChess4P/Scripts/?.lua;Mods/FPSChess4P/Scripts/?/init.lua;tests/?.lua;" .. package.path

local T = {
    passed = 0,
    failed = 0,
    errors = {},
}

function T.assert_true(val, msg)
    if not val then
        error((msg or "expected truthy value") .. " (got: " .. tostring(val) .. ")", 2)
    end
end

function T.assert_false(val, msg)
    if val then
        error((msg or "expected falsy value") .. " (got: " .. tostring(val) .. ")", 2)
    end
end

function T.assert_eq(actual, expected, msg)
    if actual ~= expected then
        error(string.format("%s: expected %s, got %s",
            msg or "assert_eq failed", tostring(expected), tostring(actual)), 2)
    end
end

function T.assert_neq(actual, not_expected, msg)
    if actual == not_expected then
        error(string.format("%s: did not expect %s",
            msg or "assert_neq failed", tostring(actual)), 2)
    end
end

function T.assert_near(actual, expected, eps, msg)
    eps = eps or 1e-4
    if math.abs(actual - expected) > eps then
        error(string.format("%s: expected %.6f (+/- %.6f), got %.6f",
            msg or "assert_near failed", expected, eps, actual), 2)
    end
end

function T.test(name, fn)
    local ok, err = pcall(fn)
    if ok then
        T.passed = T.passed + 1
        print(string.format("  [PASS] %s", name))
    else
        T.failed = T.failed + 1
        T.errors[#T.errors + 1] = { name = name, err = tostring(err) }
        print(string.format("  [FAIL] %s -> %s", name, tostring(err)))
    end
end

-- 1. Syntax-check every Lua source file in Mods/FPSChess4P/Scripts
print("=== Suite: syntax_check ===")
local mod_files = {
    "Mods/FPSChess4P/Scripts/main.lua",
    "Mods/FPSChess4P/Scripts/config.lua",
    "Mods/FPSChess4P/Scripts/controller.lua",
    "Mods/FPSChess4P/Scripts/core/constants.lua",
    "Mods/FPSChess4P/Scripts/core/board_geometry.lua",
    "Mods/FPSChess4P/Scripts/core/chess_rules.lua",
    "Mods/FPSChess4P/Scripts/core/combat_rules.lua",
    "Mods/FPSChess4P/Scripts/core/bot_ai.lua",
    "Mods/FPSChess4P/Scripts/core/net_protocol.lua",
    "Mods/FPSChess4P/Scripts/ue/compat.lua",
    "Mods/FPSChess4P/Scripts/ue/reflection.lua",
    "Mods/FPSChess4P/Scripts/ue/session_manager.lua",
    "Mods/FPSChess4P/Scripts/ue/net_transport.lua",
    "Mods/FPSChess4P/Scripts/ue/board_bridge.lua",
    "Mods/FPSChess4P/Scripts/ue/combat_bridge.lua",
    "Mods/FPSChess4P/Scripts/ue/umg_overlay.lua",
    "Mods/FPSChess4P/Scripts/ue/hud_overlay.lua",
    "Mods/FPSChess4P/Scripts/ue/diagnostics.lua",
}
for _, fpath in ipairs(mod_files) do
    T.test("loadfile " .. fpath, function()
        local chunk, err = loadfile(fpath)
        T.assert_true(chunk ~= nil, "syntax error: " .. tostring(err))
    end)
end

-- 2. Run modular unit & integration test suites
local suites = {
    "test_board_geometry",
    "test_chess_rules",
    "test_combat_rules",
    "test_bot_ai",
    "test_net_protocol",
    "test_ue_integration",
}

for _, sname in ipairs(suites) do
    print(string.format("\n=== Suite: %s ===", sname))
    local suite = require(sname)
    suite.run(T)
end

print(string.format("\n========================================"))
print(string.format("TOTAL: %d passed, %d failed", T.passed, T.failed))
print(string.format("========================================"))

if T.failed > 0 then
    os.exit(1)
end
