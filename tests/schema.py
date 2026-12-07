"""메시지 형식 검증 헬퍼 (외부 의존성 없음). 샘플 테스트와 라이브 테스트가 같이 쓴다."""

ENVELOPE_TYPES = {
    "hello", "state", "pong", "error", "result", "command_result", "key_pressed", "custom", "scene_changed", "animation_ended",
    "dance_started", "dance_stopped", "dance_paused", "dance_resumed", "dance_finished",
    "dance_looped", "dance_changed", "dance_seeked", "player_added", "player_removed",
    "character_added", "character_removed", "character_changed", "character_animation_changed",
    "environment_added", "environment_removed", "environment_changed",
    "environment_loaded", "environment_unloaded",
    "blueprint_flow", "blueprint_enabled", "blueprint_disabled", "blueprint_added",
    "blueprint_removed", "blueprint_renamed", "blueprint_modified",
    "asset_added", "asset_removed", "asset_renamed", "asset_activated", "asset_deactivated",
    "asset_source_changed", "asset_property_changed", "prop_changed",
}

DANCE_FIELDS = {
    "id": str, "name": str, "isPlaying": bool, "danceName": (str, type(None)),
    "motionSource": (str, type(None)), "currentTime": (int, float), "duration": (int, float),
    "progress": (int, float), "remaining": (int, float), "totalFrames": int, "fps": int,
    "music": dict, "camera": dict, "character": (dict, type(None)),
}

ASSET_FIELDS = {"id": str, "name": str, "type": str, "active": bool}

STATE_FIELDS = {
    "isDancing": bool, "currentDance": (dict, type(None)), "scene": (str, type(None)),
    "clients": int, "mmdPlayers": list, "characters": list, "environments": list,
    "blueprints": list, "assets": list,
}

NODE_FIELDS = {"id": str, "name": (str, type(None)), "type": (str, type(None))}


def check_fields(obj, spec, where):
    assert isinstance(obj, dict), f"{where}: dict가 아님: {type(obj).__name__}"
    for key, typ in spec.items():
        assert key in obj, f"{where}: '{key}' 필드 없음 (있는 필드: {sorted(obj)})"
        assert isinstance(obj[key], typ), f"{where}.{key}: 타입 {type(obj[key]).__name__}, 기대 {typ}"


def check_state(data, where="state"):
    check_fields(data, STATE_FIELDS, where)
    for i, p in enumerate(data["mmdPlayers"]):
        check_fields(p, DANCE_FIELDS, f"{where}.mmdPlayers[{i}]")
        assert 0.0 <= p["progress"] <= 1.0, f"{where}.mmdPlayers[{i}].progress 범위 밖: {p['progress']}"
    for i, a in enumerate(data["assets"]):
        check_fields(a, ASSET_FIELDS, f"{where}.assets[{i}]")
    for i, c in enumerate(data["characters"]):
        check_fields(c, {"id": str, "name": str, "active": bool}, f"{where}.characters[{i}]")
    for i, b in enumerate(data["blueprints"]):
        check_fields(b, {"id": str, "name": str, "enabled": bool, "nodeCount": int, "nodes": list}, f"{where}.blueprints[{i}]")
    if data["isDancing"]:
        assert data["currentDance"] is not None, f"{where}: isDancing인데 currentDance가 null"


def check_message(msg):
    """메시지 하나를 type에 맞게 검증."""
    assert isinstance(msg, dict), "메시지가 JSON 객체가 아님"
    t = msg.get("type")
    assert t in ENVELOPE_TYPES, f"알 수 없는 type: {t}"
    if t == "result":
        assert isinstance(msg.get("ok"), bool), "result: ok 없음"
        assert isinstance(msg.get("command"), str), "result: command 없음"
        if msg["ok"]:
            assert "data" in msg, "result(ok): data 없음"
        else:
            assert isinstance(msg.get("error"), str) and msg["error"], "result(실패): error 없음"
        return t
    if t == "pong":
        assert isinstance(msg.get("timestamp"), int)
        return t
    assert "data" in msg, f"{t}: data 없음"
    d = msg["data"]

    if t == "command_result":
        check_fields(d, {"command": str, "source": dict}, "command_result.data")
        assert isinstance(d.get("ok"), bool) or d.get("pending") is True, "command_result: ok 또는 pending 필요"
        if d.get("ok") is False:
            assert isinstance(d.get("error"), str) and d["error"]
        return t
    if t == "animation_ended":
        check_fields(d, {"character": str, "animation": str, "uri": str}, "animation_ended.data")
        return t
    if t not in ("hello", "error"):
        assert isinstance(msg.get("timestamp"), int), f"{t}: timestamp 없음"

    if t == "hello":
        check_fields(d, {"server": str, "version": int}, "hello.data")
        if d.get("state") is not None:
            check_state(d["state"], "hello.data.state")
    elif t == "state":
        check_state(d)
    elif t.startswith("dance_"):
        check_fields(d, DANCE_FIELDS, f"{t}.data")
    elif t == "custom":
        check_fields(d, {"name": str}, "custom.data")
        assert "data" in d, "custom.data.data 없음"
    elif t == "blueprint_flow":
        check_fields(d, {"blueprint": dict, "node": dict, "outputPort": (str, type(None)),
                         "executedNodes": list, "steps": list}, "blueprint_flow.data")
        check_fields(d["blueprint"], {"id": str, "name": str, "enabled": bool}, "blueprint_flow.data.blueprint")
        assert d["executedNodes"], "blueprint_flow: executedNodes 비어 있음"
        for i, n in enumerate(d["executedNodes"]):
            check_fields(n, NODE_FIELDS, f"blueprint_flow.executedNodes[{i}]")
            if "inputs" in n:
                assert isinstance(n["inputs"], dict)
        for i, s in enumerate(d["steps"]):
            check_fields(s, {"from": dict, "to": dict}, f"blueprint_flow.steps[{i}]")
            if "kind" in s:
                assert s["kind"] in ("flow", "data"), f"steps[{i}].kind: {s['kind']}"
    elif t.startswith("blueprint_"):
        check_fields(d, {"id": str, "name": str}, f"{t}.data")
    elif t == "asset_property_changed":
        check_fields(d, ASSET_FIELDS, f"{t}.data")
        assert "key" in d and "oldValue" in d and "newValue" in d, f"{t}: key/oldValue/newValue 없음"
    elif t in ("character_changed",):
        check_fields(d, {"id": str, "name": str}, f"{t}.data")
        assert "modelName" in d, f"{t}: modelName 없음"
    elif t in ("asset_added", "asset_activated", "asset_deactivated", "asset_source_changed",
               "asset_renamed", "character_added", "environment_changed", "environment_added"):
        check_fields(d, {"id": str, "name": str}, f"{t}.data")
    elif t in ("asset_removed", "character_removed", "environment_removed", "player_removed"):
        check_fields(d, {"id": str}, f"{t}.data")
    return t
