"""라이브 테스트: 테스트 키트의 단축키 블루프린트 (Ctrl+Shift+F1~F12, Ctrl+Alt+F11~F12).

실제 키를 누르는 대신, 각 단축키 블루프린트의 키 노드(OnKeystrokePressedNode) 출력을 invoke_flow 로 실행한다.
키를 누른 것과 같은 흐름이 실행된다 (키 노드 -> Run Event Bridge Command -> 토스트).

    pytest tests/test_hotkeys.py -v

대기 애니메이션·표정·춤은 끝나면 원래대로 되돌린다.
"""
import time

import pytest

from conftest import Client
from schema import check_message

PREFIX = "[EB Test] Key "


@pytest.fixture(scope="module")
def keys(bridge_url):
    c = Client(bridge_url)
    c.recv()
    st = c.command({"type": "get_state"})["data"]
    c.close()
    found = {b["name"][len(PREFIX):].split(" · ")[0]: b["name"] for b in st["blueprints"] if b["name"].startswith(PREFIX)}
    if not found:
        pytest.skip("단축키 블루프린트 없음 - Event Bridge Test Kit 에서 '테스트 세트 만들기'를 누르세요")
    return found


def seen_or_wait(client, pred, timeout=5.0):
    """이미 받은 메시지에 있으면 그걸, 없으면 기다린다. (블루프린트는 명령 응답보다 먼저 이벤트를 보낼 수 있음)"""
    hit = next((m for m in client.received if pred(m)), None)
    return hit or client.wait_for(pred, timeout=timeout)


def press(client, keys, key):
    """단축키 하나를 누른 것처럼 실행하고, 그 블루프린트가 실행한 명령의 command_result 를 돌려준다."""
    if key not in keys:
        pytest.skip(f"{key} 블루프린트 없음")
    time.sleep(1.2)  # 같은 키 연속 실행 간격 (Warudo 실행 기록 갱신 주기)
    r = client.command({"type": "invoke_flow", "blueprint": keys[key], "node": "OnKeystrokePressedNode", "port": "Exit"})
    assert r["ok"], r.get("error")
    return seen_or_wait(client, lambda m: m["type"] == "command_result"
                        and m["data"].get("source", {}).get("blueprint") == keys[key], timeout=15)


def ok_result(res, command):
    assert res is not None, "command_result 이벤트가 와야 함"
    check_message(res)
    assert res["data"]["command"] == command
    assert res["data"]["ok"] is True, res["data"].get("error")
    return res["data"]


def test_all_keys_exist(keys):
    expected = ["Ctrl+Shift+F1", "Ctrl+Shift+F2", "Ctrl+Shift+F3", "Ctrl+Shift+F4", "Ctrl+Shift+F5", "Ctrl+Shift+F6", "Ctrl+Shift+F7", "Ctrl+Shift+F8", "Ctrl+Shift+F9", "Ctrl+Shift+F10", "Ctrl+Shift+F11", "Ctrl+Shift+F12", "Ctrl+Alt+F11", "Ctrl+Alt+F12"]
    missing = [k for k in expected if k not in keys]
    assert not missing, f"없는 단축키 블루프린트: {missing}"


# ---------------- 일반 애니메이션 ----------------

@pytest.mark.parametrize("key, animation", [("Ctrl+Shift+F1", "AGIA_Other_wave_hands_01"), ("Ctrl+Shift+F2", "KA_Idle44_GreetingBow")],
                         ids=["F1-wave", "F2-greeting-bow"])
def test_oneshot_keys(client, keys, key, animation):
    client.recv()
    d = ok_result(press(client, keys, key), "play_animation")
    assert d["data"]["animation"] == animation and d["data"]["mode"] == "oneshot"
    ended = client.wait_for(lambda m: m["type"] == "animation_ended" and m["data"]["animation"] == animation,
                            timeout=d["data"]["length"] + 5)
    assert ended is not None, "원샷이 끝나면 animation_ended 가 와야 함"


def test_idle_keys_then_restore(client, keys):
    client.recv()
    st = client.command({"type": "get_state"})["data"]
    original = st["characters"][0]["defaultIdleAnimation"]
    try:
        for key, clip in (("Ctrl+Shift+F3", "AGIA_Idle_cat_01"), ("Ctrl+Shift+F4", "AGIA_Idle_angry_01_hands_on_waist")):
            d = ok_result(press(client, keys, key), "play_animation")
            assert d["data"]["mode"] == "idle" and d["data"]["animation"] == clip
            assert client.wait_for(lambda m: m["type"] == "character_animation_changed", timeout=5) is not None
            now = client.command({"type": "get_state"})["data"]["characters"][0]
            assert now["idleAnimationName"] == clip
    finally:
        d = ok_result(press(client, keys, "Ctrl+Shift+F5"), "play_animation")
    assert d["data"]["uri"] == original, "Ctrl+Shift+F5 는 키트를 만들 때의 원래 대기 애니메이션으로 돌아가야 함"


# ---------------- 표정 ----------------

def test_expression_key_toggles_twice(client, keys):
    """표정 토글 키를 두 번 눌러 원래대로 돌린다. 실제로 캐릭터의 Expressions 설정이 바뀌는지로 확인한다.
    (이 블루프린트는 Warudo 실행 기록에 체인이 남지 않아 blueprint_flow 에는 키 노드만 보고될 수 있음)"""
    client.recv()
    for _ in range(2):
        time.sleep(1.2)
        r = client.command({"type": "invoke_flow", "blueprint": keys["Ctrl+Shift+F6"], "node": "OnKeystrokePressedNode", "port": "Exit"})
        assert r["ok"], r.get("error")
        changed = seen_or_wait(client, lambda m: m["type"] == "asset_property_changed" and m["data"]["key"] == "Expressions", timeout=5)
        assert changed is not None, "표정 토글 후 캐릭터의 Expressions 설정이 바뀌어야 함"
        client.received.clear()


# ---------------- MMD ----------------

def test_mmd_keys_full_cycle(client, keys):
    client.recv()
    try:
        ok_result(press(client, keys, "Ctrl+Shift+F7"), "dance")
        assert client.wait_for(lambda m: m["type"] in ("dance_started", "dance_resumed"), timeout=5) is not None

        ok_result(press(client, keys, "Ctrl+Shift+F8"), "dance")
        assert client.wait_for(lambda m: m["type"] == "dance_paused", timeout=5) is not None

        ok_result(press(client, keys, "Ctrl+Shift+F7"), "dance")
        assert client.wait_for(lambda m: m["type"] == "dance_resumed", timeout=5) is not None

        ok_result(press(client, keys, "Ctrl+Shift+F10"), "dance")  # 8.5초부터 재생 -> 곧 끝남 -> MMD Player 자동 해제
        assert client.wait_for(lambda m: m["type"] == "dance_finished", timeout=6) is not None

        ok_result(press(client, keys, "Ctrl+Shift+F7"), "dance")
        assert client.wait_for(lambda m: m["type"] == "dance_started", timeout=5) is not None
    finally:
        res = press(client, keys, "Ctrl+Shift+F9")
    ok_result(res, "dance")
    assert client.wait_for(lambda m: m["type"] in ("dance_stopped", "dance_finished"), timeout=5) is not None


# ---------------- 블루프린트 트리거 (블루프린트 -> 명령 -> 다른 블루프린트) ----------------

@pytest.mark.parametrize("key, event, data", [
    ("Ctrl+Shift+F11", "eb_branch_true", "yes"),
    ("Ctrl+Shift+F12", "eb_echo", {"from": "hotkey"}),
    ("Ctrl+Alt+F11", "eb_toast_done", "단축키 Ctrl+Alt+F11 토스트"),
    ("Ctrl+Alt+F12", "eb_delay_done", {"delay": 1}),
], ids=["ctrl-shift-F11-branch", "ctrl-shift-F12-echo", "ctrl-alt-F11-toast", "ctrl-alt-F12-delay"])
def test_trigger_keys(client, keys, key, event, data):
    client.recv()
    d = ok_result(press(client, keys, key), "trigger")
    assert d["data"]["fired"] >= 1
    hit = next((m for m in client.received if m["type"] == "custom" and m["data"]["name"] == event), None) \
        or client.wait_for(lambda m: m["type"] == "custom" and m["data"]["name"] == event, timeout=5)
    assert hit is not None, f"{key} -> {event} 이벤트가 와야 함"
    assert hit["data"]["data"] == data


# ---------------- 실패 경로 ----------------

def test_command_node_error_path(client, keys):
    """Run Event Bridge Command 가 실패하면 command_result ok=false 가 오고, 블루프린트는 '실패 시' 출력으로 간다.
    (키트의 [EB Test] Command Error 블루프린트: 없는 MMD Player 를 재생하려고 함)"""
    client.recv()
    r = client.command({"type": "trigger", "name": "eb_cmd_error"})
    if r["data"]["fired"] == 0:
        pytest.skip("[EB Test] Command Error 블루프린트 없음")
    res = seen_or_wait(client, lambda m: m["type"] == "command_result")
    assert res is not None
    check_message(res)
    assert res["data"]["ok"] is False and "찾을 수 없음" in res["data"]["error"]
    failed = next((m for m in client.received if m["type"] == "custom" and m["data"]["name"] == "eb_cmd_failed"), None)         or client.wait_for(lambda m: m["type"] == "custom" and m["data"]["name"] == "eb_cmd_failed", timeout=5)
    assert failed is not None, "'실패 시' 출력 -> eb_cmd_failed 가 와야 함"
    assert "찾을 수 없음" in failed["data"]["data"], "노드의 '오류' 출력이 데이터로 전달되어야 함"
