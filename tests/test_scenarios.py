"""라이브 시나리오 테스트: Event Bridge Test Kit 이 만든 "[EB Test]" 블루프린트들을 하나씩 실행해 본다.

준비: src/EventBridgeTestKit.cs 를 Playground 에 넣고, 씬에 "Event Bridge Test Kit" 에셋을 추가해
     "테스트 세트 만들기" 를 누른다. 테스트 세트가 없으면 이 파일의 테스트는 전부 skip 된다.

    pytest tests/test_scenarios.py -v

씬을 바꾸는 시나리오(대기 애니메이션, 표정)는 끝나면 원래대로 되돌린다.
"""
import json
import time

import pytest

from conftest import Client
from schema import check_message

PREFIX = "[EB Test] "


@pytest.fixture(scope="module")
def kit(bridge_url):
    c = Client(bridge_url)
    c.recv()
    st = c.command({"type": "get_state"})["data"]
    c.close()
    names = {b["name"] for b in st["blueprints"]}
    if not any(n.startswith(PREFIX) for n in names):
        pytest.skip("테스트 세트 없음 - Event Bridge Test Kit 에서 '테스트 세트 만들기'를 누르세요")
    return st


def trigger(client, name, data=None):
    cmd = {"type": "trigger", "name": name}
    if data is not None:
        cmd["data"] = data
    return client.command(cmd)


def wait_custom(client, name, timeout=5.0):
    seen = next((m for m in client.received if m["type"] == "custom" and m["data"]["name"] == name), None)
    return seen or client.wait_for(lambda m: m["type"] == "custom" and m["data"]["name"] == name, timeout=timeout)


def flows_for(client, blueprint_suffix):
    return [m for m in client.received
            if m["type"] == "blueprint_flow" and m["data"]["blueprint"]["name"] == PREFIX + blueprint_suffix]


# ---------------- 데이터 왕복 ----------------

@pytest.mark.parametrize("data", [
    {"user": "viewer1", "amount": 1000, "nested": {"a": [1, 2, 3]}},
    "plain text 한글 😀",
    [1, "two", {"three": 3}],
    "",
], ids=["object", "string-unicode", "array", "empty"])
def test_echo_roundtrip(client, kit, data):
    client.recv()
    r = trigger(client, "eb_echo", data)
    assert r["ok"] and r["data"]["fired"] == 1
    echo = wait_custom(client, "eb_echo")
    assert echo is not None
    check_message(echo)
    assert echo["data"]["data"] == data


def test_ws_action_via_warudo_port(client, kit, warudo_url):
    """Warudo 기본 WebSocket(19190)의 On WebSocket Action 으로 들어온 문자열이 그대로 나와야 한다."""
    from websockets.sync.client import connect
    client.recv()
    time.sleep(1.2)
    with connect(warudo_url) as ws:
        ws.send(json.dumps({"action": "eb_ws", "data": "hello from 19190"}))
        time.sleep(0.3)
    echo = wait_custom(client, "eb_ws")
    assert echo is not None and echo["data"]["data"] == "hello from 19190"


# ---------------- 비동기 흐름 ----------------

def test_wave_oneshot_then_done(client, kit):
    client.recv()
    t0 = time.time()
    r = trigger(client, "eb_wave")
    assert r["ok"] and r["data"]["fired"] == 1
    done = wait_custom(client, "eb_wave_done", timeout=6)
    assert done is not None, "원샷 애니메이션이 끝나면 OnAnimationEnd -> eb_wave_done 이 와야 함"
    assert time.time() - t0 >= 0.3, "애니메이션 길이만큼은 기다린 뒤에 와야 함"
    assert any(m["type"] == "character_animation_changed" for m in client.received)
    flows = flows_for(client, "Wave")
    assert flows, "Wave 블루프린트 실행이 blueprint_flow 로 보고되어야 함"
    play = next((n for f in flows for n in f["data"]["executedNodes"] if n["type"] == "PlayOneShotCharacterAnimationNode"), None)
    assert play is not None
    assert play["inputs"]["Animation"]["name"] == "AGIA_Other_wave_hands_01"


def test_delay_one_second(client, kit):
    client.recv()
    t0 = time.time()
    trigger(client, "eb_delay")
    done = wait_custom(client, "eb_delay_done", timeout=5)
    assert done is not None
    assert 0.8 <= time.time() - t0 <= 3.0, f"Delay 1s 인데 {time.time() - t0:.2f}s 걸림"
    assert done["data"]["data"] == {"delay": 1}


def test_idle_from_data_and_restore(client, kit):
    client.recv()
    st = client.command({"type": "get_state"})["data"]
    ch = st["characters"][0]
    original = ch["defaultIdleAnimation"]
    target = "character-animation://resources/Animations/AGIA/01_Idles/AGIA_Idle_cat_01"
    try:
        trigger(client, "eb_idle", target)
        done = wait_custom(client, "eb_idle_done", timeout=6)
        assert done is not None and done["data"]["data"] == target
        flows = flows_for(client, "Idle (data = animation URI)")
        idle = next(n for f in flows for n in f["data"]["executedNodes"] if n["type"] == "PlayCharacterIdleAnimationNode")
        assert "connectedFrom" in idle["inputs"]["Animation"], "Animation 입력은 메시지 데이터에서 연결된 값으로 보고되어야 함"
        now = client.command({"type": "get_state"})["data"]["characters"][0]
        assert any(a["clip"] == "AGIA_Idle_cat_01" for a in now["playingAnimations"])
    finally:
        client.command({"type": "play_animation", "character": ch["name"], "animation": original, "mode": "idle"})


# ---------------- 분기 / 여러 리스너 / 꺼진 블루프린트 ----------------

@pytest.mark.parametrize("data, expected", [("yes", "eb_branch_true"), ("YES ", "eb_branch_true"), ("no", "eb_branch_false"), ("", "eb_branch_false")])
def test_branch(client, kit, data, expected):
    client.recv()
    time.sleep(1.2)  # 같은 트리거 연속 실행 간격 (Warudo 실행 기록 갱신 주기)
    trigger(client, "eb_branch", data)
    hit = wait_custom(client, expected)
    assert hit is not None, f"data={data!r} 이면 {expected} 가 와야 함"
    other = "eb_branch_false" if expected == "eb_branch_true" else "eb_branch_true"
    assert not any(m["type"] == "custom" and m["data"]["name"] == other for m in client.received)
    flow = client.wait_for(lambda m: m["type"] == "blueprint_flow" and m["data"]["blueprint"]["name"].startswith(PREFIX + "Branch"), timeout=3) \
        or next((m for m in flows_for(client, "Branch (data == yes)")), None)
    assert flow is not None
    ports = [s["fromPort"] for s in flow["data"]["steps"] if s["kind"] == "flow"]
    assert ("IfTrue" if expected.endswith("true") else "IfFalse") in ports


def test_fanout_two_listeners(client, kit):
    client.recv()
    r = trigger(client, "eb_multi")
    assert r["data"]["fired"] == 2
    assert wait_custom(client, "eb_multi_a") is not None
    assert wait_custom(client, "eb_multi_b") is not None


def test_disabled_blueprint_does_not_fire(client, kit):
    client.recv()
    r = trigger(client, "eb_disabled")
    assert r["ok"] and r["data"]["fired"] == 0
    assert client.wait_for(lambda m: m["type"] == "custom" and m["data"]["name"] == "eb_disabled", timeout=1.5) is None


def test_unknown_trigger_fires_nothing(client, kit):
    client.recv()
    r = trigger(client, "eb_nobody")
    assert r["ok"] and r["data"]["fired"] == 0


# ---------------- 표정 / 토스트 ----------------

def test_expression_toggle_twice(client, kit):
    """같은 표정을 두 번 토글해서 원래 상태로 돌려놓는다."""
    client.recv()
    exprs = client.command({"type": "expression", "name": "___list___"})
    names = exprs["error"].split("가능:")[-1].strip(" )").split(", ") if not exprs["ok"] else []
    if not names:
        pytest.skip("캐릭터에 표정이 없음")
    name = names[0]
    for _ in range(2):
        time.sleep(1.2)
        trigger(client, "eb_expr", name)
        done = wait_custom(client, "eb_expr_done")
        assert done is not None and done["data"]["data"] == name
        client.received.clear()


def test_toast(client, kit):
    client.recv()
    trigger(client, "eb_toast", "pytest 토스트 테스트")
    done = wait_custom(client, "eb_toast_done")
    assert done is not None and done["data"]["data"] == "pytest 토스트 테스트"


# ---------------- 춤 (테스트 MMD Player) ----------------

def test_kit_dance_full_cycle(client, kit):
    client.recv()
    player = PREFIX + "MMD Player"
    st = client.command({"type": "get_state"})["data"]
    if not any(p["name"] == player for p in st["mmdPlayers"]):
        pytest.skip("테스트 MMD Player 없음")
    try:
        r = client.command({"type": "dance", "player": player, "action": "play", "motion": "EBTestDance", "enable": True}, timeout=15)
        assert r["ok"], r.get("error")
        started = client.wait_for(lambda m: m["type"] in ("dance_started", "dance_resumed"), timeout=5)
        assert started is not None and started["data"]["danceName"] == "EBTestDance"
        assert started["data"]["duration"] == pytest.approx(10.0, abs=0.2)

        client.command({"type": "dance", "player": player, "action": "seek", "time": 9.0})
        fin = client.wait_for(lambda m: m["type"] == "dance_finished", timeout=5)
        assert fin is not None, "끝 근처로 이동하면 곧 dance_finished 가 와야 함"

        client.command({"type": "dance", "player": player, "action": "play"})
        assert client.wait_for(lambda m: m["type"] == "dance_started", timeout=5) is not None
        client.command({"type": "dance", "player": player, "action": "pause"})
        assert client.wait_for(lambda m: m["type"] == "dance_paused", timeout=5) is not None
        client.command({"type": "dance", "player": player, "action": "play"})
        assert client.wait_for(lambda m: m["type"] == "dance_resumed", timeout=5) is not None
    finally:
        client.command({"type": "dance", "player": player, "action": "stop", "release": True})
    assert client.wait_for(lambda m: m["type"] in ("dance_stopped", "dance_finished"), timeout=5) is not None
    state = client.command({"type": "get_state"})["data"]
    assert state["isDancing"] is False


def test_state_while_dancing(client, kit):
    client.recv()
    player = PREFIX + "MMD Player"
    if not any(p["name"] == player for p in kit["mmdPlayers"]):
        pytest.skip("테스트 MMD Player 없음")
    try:
        client.command({"type": "dance", "player": player, "action": "play", "enable": True}, timeout=15)
        time.sleep(1.5)
        st = client.command({"type": "get_state"})["data"]
        assert st["isDancing"] is True
        cur = st["currentDance"]
        assert cur["danceName"] == "EBTestDance" and 0 < cur["progress"] < 1
        assert cur["character"] is not None
    finally:
        client.command({"type": "dance", "player": player, "action": "stop", "release": True})
