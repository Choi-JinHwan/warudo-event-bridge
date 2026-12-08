"""라이브 테스트: 클라이언트 -> Warudo 명령 (트리거, 애니메이션, 표정, 춤, 설정값).
실행 중인 Warudo + Warudo Event Bridge 에셋이 필요하다. 없으면 skip.

    pytest tests/test_commands.py -v

- 씬을 바꾸는 테스트는 끝나면 원래 값으로 되돌린다.
- trigger 테스트는 테스트 키트(docs/DEVELOPMENT.md 3번, "테스트 세트 만들기")의 Legacy 블루프린트(ewb_trigger)가 있어야 한다. 없으면 skip.
- dance 테스트는 씬에 MMD Player 에셋이 있어야 한다. 없으면 '못 찾음' 오류만 확인한다.
"""
import time

import pytest

from schema import check_message


def first_character(client):
    st = client.command({"type": "get_state"})["data"]
    if not st["characters"]:
        pytest.skip("씬에 캐릭터가 없음")
    return st["characters"][0]


# ---------------- 공통 ----------------

def test_result_echoes_id_and_command(client):
    client.recv()
    msg = client.command({"type": "list_animations"})
    check_message(msg)
    assert msg["type"] == "result" and msg["command"] == "list_animations"
    assert msg["id"].startswith("t")


@pytest.mark.parametrize("cmd, needle", [
    ({"type": "play_animation"}, "'animation'"),
    ({"type": "invoke_flow", "node": "x"}, "'blueprint'"),
    ({"type": "set", "asset": "x"}, "'key'"),
    ({"type": "list_resources"}, "'query'"),
])
def test_missing_parameter_errors(client, cmd, needle):
    client.recv()
    msg = client.command(cmd)
    check_message(msg)
    assert msg["ok"] is False and needle in msg["error"]


# ---------------- 리소스 목록 ----------------

def test_list_animations(client):
    client.recv()
    msg = client.command({"type": "list_animations"})
    assert msg["ok"]
    anims = msg["data"]
    assert len(anims) > 10
    for a in anims[:20]:
        assert a["uri"].startswith("character-animation://")
        assert a["name"]


def test_list_resources_environment(client):
    client.recv()
    msg = client.command({"type": "list_resources", "query": "Environment"})
    assert msg["ok"]
    assert all("://" in r["uri"] for r in msg["data"])


# ---------------- 애니메이션 ----------------

def test_play_oneshot_animation_and_end_event(client):
    client.recv()
    ch = first_character(client)
    anims = client.command({"type": "list_animations"})["data"]
    wave = next((a["name"] for a in anims if "wave" in a["name"].lower()), anims[0]["name"])

    msg = client.command({"type": "play_animation", "character": ch["name"], "animation": wave, "mode": "oneshot"})
    check_message(msg)
    assert msg["ok"], msg.get("error")
    assert msg["data"]["animation"] == wave and msg["data"]["mode"] == "oneshot"
    length = msg["data"]["length"]

    ended = client.wait_for(lambda m: m["type"] == "animation_ended" and m["data"]["animation"] == wave,
                            timeout=length + 5)
    assert ended is not None, "animation_ended 이벤트가 오지 않음"
    check_message(ended)
    assert any(m["type"] == "character_animation_changed" for m in client.received), \
        "원샷 재생 중 character_animation_changed 가 와야 함"


def test_play_animation_by_partial_name(client):
    client.recv()
    msg = client.command({"type": "play_animation", "animation": "wave_hand", "mode": "oneshot"})
    assert msg["ok"], msg.get("error")
    assert "wave_hand" in msg["data"]["animation"]


def test_play_unknown_animation_fails(client):
    client.recv()
    msg = client.command({"type": "play_animation", "animation": "___no_such_animation___"})
    assert msg["ok"] is False and "찾을 수 없음" in msg["error"]


def test_play_idle_animation_and_restore(client):
    client.recv()
    ch = first_character(client)
    original = ch["defaultIdleAnimation"]
    anims = client.command({"type": "list_animations"})["data"]
    other = next(a for a in anims if "Idle" in a["name"] and a["uri"] != original)
    try:
        msg = client.command({"type": "play_animation", "character": ch["name"], "animation": other["name"], "mode": "idle"})
        assert msg["ok"], msg.get("error")
        changed = client.wait_for(lambda m: m["type"] == "character_animation_changed", timeout=5)
        assert changed is not None
        time.sleep(0.5)
        now = client.command({"type": "get_state"})["data"]["characters"][0]
        assert now["defaultIdleAnimation"] == other["uri"]
    finally:
        client.command({"type": "play_animation", "character": ch["name"], "animation": original, "mode": "idle"})
    restored = client.command({"type": "get_state"})["data"]["characters"][0]
    assert restored["defaultIdleAnimation"] == original


# ---------------- 표정 ----------------

def test_expression_unknown_lists_available(client):
    client.recv()
    msg = client.command({"type": "expression", "name": "___nope___"})
    assert msg["ok"] is False
    assert "표정을 찾을 수 없음" in msg["error"] and "가능:" in msg["error"]


# ---------------- 블루프린트 ----------------

def test_trigger_roundtrip_through_blueprint(client):
    client.recv()
    payload = {"from": "pytest", "n": 42}
    msg = client.command({"type": "trigger", "name": "ewb_trigger", "data": payload})
    check_message(msg)
    assert msg["ok"]
    if msg["data"]["fired"] == 0:
        pytest.skip("On Event Bridge Message(ewb_trigger) 노드가 있는 테스트용 블루프린트가 없음")
    echo = next((m for m in client.received if m["type"] == "custom" and m["data"]["name"] == "ewb_trigger"), None) \
        or client.wait_for(lambda m: m["type"] == "custom" and m["data"]["name"] == "ewb_trigger")
    assert echo is not None, "블루프린트가 Send WebSocket Event 로 되돌려 보내야 함"
    assert echo["data"]["data"] == payload, "노드의 '데이터' 출력으로 받은 JSON 이 그대로 돌아와야 함"


def test_trigger_with_no_matching_node(client):
    client.recv()
    msg = client.command({"type": "trigger", "name": "___nobody_listens___"})
    assert msg["ok"] and msg["data"]["fired"] == 0


def test_invoke_flow_on_existing_node(client):
    client.recv()
    st = client.command({"type": "get_state"})["data"]
    bp = next((b for b in st["blueprints"] if any(n["type"] == "SendEventBridgeEventNode" for n in b["nodes"])
               and any(n["type"] == "OnWebSocketActionNode" for n in b["nodes"])), None)
    if bp is None:
        pytest.skip("테스트용 블루프린트(On WebSocket Action -> Send WebSocket Event) 없음")
    msg = client.command({"type": "invoke_flow", "blueprint": bp["name"], "node": "OnWebSocketActionNode", "port": "Exit"})
    assert msg["ok"], msg.get("error")
    echo = next((m for m in client.received if m["type"] == "custom"), None) \
        or client.wait_for(lambda m: m["type"] == "custom")
    assert echo is not None


def test_invoke_flow_unknown_blueprint(client):
    client.recv()
    msg = client.command({"type": "invoke_flow", "blueprint": "___none___", "node": "x"})
    assert msg["ok"] is False and "블루프린트를 찾을 수 없음" in msg["error"]


# ---------------- 춤 ----------------

def test_dance_control(client):
    client.recv()
    st = client.command({"type": "get_state"})["data"]
    if not st["mmdPlayers"]:
        msg = client.command({"type": "dance", "action": "play"})
        assert msg["ok"] is False and "MMDPlayerAsset" in msg["error"]
        return
    player = st["mmdPlayers"][0]
    req = {"type": "dance", "action": "play", "player": player["name"], "enable": True}
    if not player["motionSource"]:
        motions = client.command({"type": "list_resources", "query": "MMD.Motion"})["data"]
        if not motions:
            pytest.skip("MMD 모션(VMD) 파일이 없음 - tools/make_test_vmd.py 로 만들 수 있음")
        req["motion"] = motions[0]["name"]  # 이름으로 모션 지정 (URI 자동 변환)
    try:
        msg = client.command(req)
        check_message(msg)
        assert msg["ok"], msg.get("error")
        started = client.wait_for(lambda m: m["type"] in ("dance_started", "dance_resumed"), timeout=5)
        assert started is not None
        assert started["data"]["danceName"] == msg["data"]["danceName"]
        seek = client.command({"type": "dance", "action": "seek", "player": player["name"], "time": 2.0})
        assert seek["ok"], seek.get("error")
        paused = client.command({"type": "dance", "action": "pause", "player": player["name"]})
        assert paused["ok"]
        assert client.wait_for(lambda m: m["type"] == "dance_paused", timeout=5) is not None
    finally:
        client.command({"type": "dance", "action": "stop", "player": player["name"], "release": True})
    stopped = client.wait_for(lambda m: m["type"] in ("dance_stopped", "dance_finished"), timeout=5)
    assert stopped is not None


# ---------------- 설정값 ----------------

def test_set_property_and_restore(client):
    """브리지 에셋 자신의 '대기 중 상태 전송 간격'을 바꿨다가 되돌린다 (씬에 영향 없음)."""
    client.recv()
    st = client.command({"type": "get_state"})["data"]
    bridge = next(a for a in st["assets"] if a["type"] == "WarudoEventBridgeAsset")
    try:
        msg = client.command({"type": "set", "asset": bridge["name"], "key": "IdleStateInterval", "value": 4.5})
        check_message(msg)
        assert msg["ok"], msg.get("error")
        assert msg["data"]["value"] == 4.5
    finally:
        client.command({"type": "set", "asset": bridge["name"], "key": "IdleStateInterval", "value": 5})


def test_set_unknown_key_fails(client):
    client.recv()
    msg = client.command({"type": "set", "asset": "Character", "key": "___nope___", "value": 1})
    assert msg["ok"] is False and "설정이 없음" in msg["error"]
