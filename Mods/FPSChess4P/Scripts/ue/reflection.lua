-- Dynamic Blueprint class, UFunction path, piece-type, and material parameter resolution.
-- Avoids hardcoded `/Game/...` package folders so the mod survives classic & Ignition (v1.2+) updates.

local Compat = require("ue.compat")

local Reflection = {
    _class_cache = {},          -- short_name -> UClass
    _piece_enum_map = {},       -- "pawn" -> uint8 EPieceTypes (learned dynamically from live pieces)
    _detected_color_param = nil,
}

--- Reset cached pointers on map travel / unload.
function Reflection.clear_cache()
    Reflection._class_cache = {}
    Reflection._detected_color_param = nil
    Reflection._basic_mat = nil
    Reflection._basic_mat_tried = false
    Reflection._logged_tint_mode = false
end

--- Extract `/Package/Path.Class_C` from a UClass's `GetFullName()`.
function Reflection.get_class_path(uclass)
    if not Compat.is_valid(uclass) then return nil end
    local full = Compat.get_full_name(uclass)
    if not full then return nil end
    -- Example: "BlueprintGeneratedClass /Game/Chess/BP_ChessBoard.BP_ChessBoard_C"
    local path = full:match("^%S+%s+(.+)$")
    return path or full
end

--- Build a full UFunction path from a live UObject instance (or UClass) and function name.
function Reflection.make_func_path(obj_or_class, func_name)
    if not Compat.is_valid(obj_or_class) then return nil end
    local full = Compat.get_full_name(obj_or_class)
    local cls = obj_or_class
    if full and not full:match("^BlueprintGeneratedClass%s") and not full:match("^WidgetBlueprintGeneratedClass%s") and not full:match("^Class%s") then
        cls = Compat.get_class(obj_or_class)
    end
    local path = Reflection.get_class_path(cls)
    if not path then return nil end
    return path .. ":" .. func_name
end

--- Register a hook on a Blueprint instance's class UFunction once loaded.
function Reflection.hook_bp_func(obj_or_class, func_name, callback)
    local fpath = Reflection.make_func_path(obj_or_class, func_name)
    if not fpath then
        return false, "no_class_path"
    end
    return Compat.register_hook_once(fpath, callback)
end

--- Locate a UClass from a short class name (e.g. "BP_Square_C") using live instances or loaded classes.
function Reflection.find_class(short_name)
    local cached = Reflection._class_cache[short_name]
    if Compat.is_valid(cached) then
        return cached
    end

    -- 1. Try existing spawned instance with exact matching class name (fastest!)
    local inst = Compat.find_first(short_name)
    local fallback_cls = nil
    if Compat.is_valid(inst) then
        local cls = Compat.get_class(inst)
        if Compat.is_valid(cls) then
            if Compat.get_short_name(cls) == short_name then
                Reflection._class_cache[short_name] = cls
                return cls
            end
            fallback_cls = cls
        end
    end

    -- 2. Scan loaded BlueprintGeneratedClass / WidgetBlueprintGeneratedClass for exact short name
    if type(FindAllOf) == "function" then
        for _, meta in ipairs({ "BlueprintGeneratedClass", "WidgetBlueprintGeneratedClass" }) do
            local all = Compat.find_all(meta)
            for _, cls in ipairs(all) do
                local sn = Compat.get_short_name(cls)
                if sn == short_name then
                    Reflection._class_cache[short_name] = cls
                    return cls
                end
            end
        end
    end

    if Compat.is_valid(fallback_cls) then
        return fallback_cls
    end

    return nil
end

--- Resolve piece UClass for a logical piece type ("pawn", "rook", "knight", "bishop", "queen", "king").
function Reflection.find_piece_class(piece_type, overrides)
    local map = overrides and overrides.piece_class_names or {
        pawn = "BP_Pawn_C", rook = "BP_Rook_C", knight = "BP_Knight_C",
        bishop = "BP_Bishop_C", queen = "BP_Queen_C", king = "BP_King_C",
    }
    local primary = map[piece_type]
    if primary then
        local cls = Reflection.find_class(primary)
        if Compat.is_valid(cls) then return cls end
    end
    -- Fallback: scan existing BP_Piece_C instances for a matching subclass name
    local pieces = Compat.find_all((overrides and overrides.piece_class_short) or "BP_Piece_C")
    for _, p in ipairs(pieces) do
        if Reflection.detect_piece_type(p) == piece_type then
            local cls = Compat.get_class(p)
            if Compat.is_valid(cls) then
                if primary then Reflection._class_cache[primary] = cls end
                return cls
            end
        end
    end
    return nil
end

--- Resolve FPS combat character UClass (BP_PawnChar_C / BP_BSidePawnChar_C, etc.).
function Reflection.find_piece_char_class(piece_type, is_bside, overrides)
    local names = overrides and overrides.piece_char_class_names
    local bucket = is_bside and "bside" or "classic"
    local short = names and names[bucket] and names[bucket][piece_type]
    if short then
        local cls = Reflection.find_class(short)
        if Compat.is_valid(cls) then return cls end
    end
    -- Fallback to classic if bside wasn't loaded
    if is_bside and names and names.classic and names.classic[piece_type] then
        local cls = Reflection.find_class(names.classic[piece_type])
        if Compat.is_valid(cls) then return cls end
    end
    return nil
end

--- Infer logical piece type ("pawn"|"rook"|"knight"|"bishop"|"queen"|"king") from a BP_Piece_C or BP_PieceChar_C actor.
-- Works for Classic, B-Side (Shiny), AND Ignition (Wood) classes without assuming EPieceTypes integer values!
function Reflection.detect_piece_type(actor)
    if not Compat.is_valid(actor) then return nil end
    local cls = Compat.get_class(actor)
    local cname = (Compat.get_short_name(cls) or Compat.get_short_name(actor) or ""):lower()

    local detected = nil
    if cname:find("pawn", 1, true) then detected = "pawn"
    elseif cname:find("rook", 1, true) then detected = "rook"
    elseif cname:find("knight", 1, true) then detected = "knight"
    elseif cname:find("bishop", 1, true) then detected = "bishop"
    elseif cname:find("queen", 1, true) then detected = "queen"
    elseif cname:find("king", 1, true) then detected = "king"
    end

    if detected then
        local enum_val = Compat.get_prop(actor, "PieceType")
        if type(enum_val) == "number" then
            Reflection._piece_enum_map[detected] = enum_val
        end
        return detected
    end

    -- Fallback to learned EPieceTypes enum reverse map
    local enum_val = Compat.get_prop(actor, "PieceType")
    if type(enum_val) == "number" then
        for ptype, ev in pairs(Reflection._piece_enum_map) do
            if ev == enum_val then
                return ptype
            end
        end
    end
    return nil
end

function Reflection.get_learned_piece_enum(piece_type)
    return Reflection._piece_enum_map[piece_type]
end

Reflection._basic_mat = nil
Reflection._basic_mat_tried = false
Reflection._logged_tint_mode = false

local function get_basic_shape_material()
    if Compat.is_valid(Reflection._basic_mat) then
        return Reflection._basic_mat
    end
    if Reflection._basic_mat_tried then
        return nil
    end
    Reflection._basic_mat_tried = true
    local paths = {
        "/Engine/BasicShapes/BasicShapeMaterial.BasicShapeMaterial",
        "/Engine/EngineMaterials/WorldGridMaterial.WorldGridMaterial",
    }
    for _, p in ipairs(paths) do
        local m = Compat.static_find(p)
        if not Compat.is_valid(m) and type(LoadAsset) == "function" then
            pcall(LoadAsset, p)
            m = Compat.static_find(p)
        end
        if Compat.is_valid(m) and p:find("BasicShapeMaterial", 1, true) then
            Reflection._basic_mat = m
            Compat.info("Loaded UE4 BasicShapeMaterial for army/tile tinting")
            return m
        end
    end
    return nil
end

local function collect_material_vector_param_names(mat)
    local names = {}
    local seen = {}
    local cur = mat
    local depth = 0
    while Compat.is_valid(cur) and depth < 4 do
        depth = depth + 1
        local vp = Compat.get_prop(cur, "VectorParameterValues")
        if vp ~= nil then
            for _, item in ipairs(Compat.tarray_to_list(vp)) do
                if item ~= nil then
                    local ok_n, nstr = pcall(function()
                        local pi = item.ParameterInfo
                        local raw = (pi and pi.Name) or item.ParameterName
                        return raw and Compat.to_string(raw) or ""
                    end)
                    if ok_n and nstr and nstr ~= "" and not seen[nstr] then
                        seen[nstr] = true
                        names[#names + 1] = nstr
                    end
                end
            end
        end
        cur = Compat.get_prop(cur, "Parent")
    end
    return names
end

--- Apply an RGBA linear tint to all static/skeletal mesh material slots on an actor via MID.
-- When `allow_basic_fallback` is true and the actor's native material exposes no vector color
-- parameters, switches the slot to a MID of UE4's built-in BasicShapeMaterial ("Color").
function Reflection.tint_actor_meshes(actor, rgba, param_candidates, allow_basic_fallback)
    if not Compat.is_valid(actor) or not rgba then
        return false
    end
    local color = Compat.linear_color(rgba)
    local params = param_candidates or {
        "BaseColor", "Base Color", "Color", "Tint", "DiffuseColor",
        "Albedo", "AlbedoColor", "PrimaryColor", "PieceColor",
    }

    local comps = {}
    -- Check standard named components from FPS Chess SDK first
    for _, cname in ipairs({ "StaticMesh", "Mesh" }) do
        local c = Compat.get_prop(actor, cname)
        if Compat.is_valid(c) then
            comps[#comps + 1] = c
        end
    end

    -- Also try BP_Piece_C:GetRenderedComponent() if no direct mesh found
    if #comps == 0 then
        local ok, rendered = Compat.call(actor, "GetRenderedComponent")
        if ok and Compat.is_valid(rendered) then
            comps[#comps + 1] = rendered
        end
    end

    -- Fallback: actor's K2_GetComponentsByClass(MeshComponent)
    if #comps == 0 then
        local mesh_cls = Compat.static_find("/Script/Engine.MeshComponent")
        if Compat.is_valid(mesh_cls) then
            local ok, arr = Compat.call(actor, "K2_GetComponentsByClass", mesh_cls)
            if ok and arr then
                for _, c in ipairs(Compat.tarray_to_list(arr)) do
                    if Compat.is_valid(c) then
                        comps[#comps + 1] = c
                    end
                end
            end
        end
    end

    local applied_any = false
    for _, comp in ipairs(comps) do
        local ok_cnt, mat_count = Compat.call(comp, "GetNumMaterials")
        local n = (ok_cnt and type(mat_count) == "number" and mat_count > 0) and mat_count or 1
        for slot = 0, n - 1 do
            local ok_mat, cur_mat = Compat.call(comp, "GetMaterial", slot)
            local real_vec_params = (ok_mat and Compat.is_valid(cur_mat)) and collect_material_vector_param_names(cur_mat) or {}
            local use_basic = false
            local base_mat = cur_mat

            if allow_basic_fallback and #real_vec_params == 0 then
                local bm = get_basic_shape_material()
                if Compat.is_valid(bm) then
                    base_mat = bm
                    use_basic = true
                end
            end

            local mid = base_mat
            local is_mid = false
            if not use_basic and Compat.is_valid(base_mat) then
                local mcls = Compat.get_short_name(Compat.get_class(base_mat)) or ""
                is_mid = (mcls == "MaterialInstanceDynamic")
            end
            if not is_mid then
                local ok_dmi, created = Compat.call(comp, "CreateDynamicMaterialInstance", slot, base_mat, Compat.make_fname("None"))
                if not ok_dmi or not Compat.is_valid(created) then
                    ok_dmi, created = Compat.call(comp, "CreateDynamicMaterialInstance", slot, base_mat)
                end
                if ok_dmi and Compat.is_valid(created) then
                    mid = created
                    Compat.call(comp, "SetMaterial", slot, mid)
                end
            end

            if Compat.is_valid(mid) then
                local slot_applied = false
                if use_basic then
                    local ok_set = Compat.call(mid, "SetVectorParameterValue", Compat.make_fname("Color"), color)
                    if ok_set then
                        slot_applied = true
                        if not Reflection._logged_tint_mode then
                            Reflection._logged_tint_mode = true
                            Compat.info("Tint mode active: BasicShapeMaterial (Color)")
                        end
                    end
                elseif #real_vec_params > 0 then
                    for _, rp in ipairs(real_vec_params) do
                        local low = rp:lower()
                        if low:find("color", 1, true) or low:find("tint", 1, true) or low:find("albedo", 1, true) or low:find("diffuse", 1, true) then
                            local ok_set = Compat.call(mid, "SetVectorParameterValue", Compat.make_fname(rp), color)
                            if ok_set then
                                slot_applied = true
                                if not Reflection._logged_tint_mode then
                                    Reflection._logged_tint_mode = true
                                    Compat.info("Tint mode active: native material param '%s'", rp)
                                end
                            end
                        end
                    end
                end

                -- Also try configured candidate parameter names when neither branch above wrote yet
                if not slot_applied then
                    for _, pname in ipairs(params) do
                        if pname ~= "EmissiveColor" then
                            local fn = Compat.find_fname(pname)
                            if fn then
                                local ok_set = Compat.call(mid, "SetVectorParameterValue", fn, color)
                                if ok_set then
                                    slot_applied = true
                                end
                            end
                        end
                    end
                end
                if slot_applied then
                    applied_any = true
                end
            end
        end
    end
    return applied_any
end

--- Helper: get ULocalPlayer / primary local APlayerController.
function Reflection.get_local_player_controller()
    local pcs = Compat.find_all("PlayerController")
    for _, pc in ipairs(pcs) do
        local ok, is_local = Compat.call(pc, "IsLocalController")
        if ok and is_local == true then
            return pc
        end
    end
    return pcs[1]
end

--- Helper: get all connected APlayerState actors from active GameState.PlayerArray.
function Reflection.get_player_states()
    local gs = Compat.find_first("FPSChessGameState_C") or Compat.find_first("GameStateBase")
    if not Compat.is_valid(gs) then return {} end
    local arr = Compat.get_prop(gs, "PlayerArray")
    local list = {}
    for _, ps in ipairs(Compat.tarray_to_list(arr)) do
        if Compat.is_valid(ps) then
            list[#list + 1] = ps
        end
    end
    return list
end

return Reflection
