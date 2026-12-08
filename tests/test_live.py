"""라이브 테스트: 실행 중인 Warudo + Warudo Event Bridge 에셋이 필요하다.
연결할 수 없으면 자동으로 skip 된다.

    pytest tests/test_live.py -v

블루프린트 테스트(test_blueprint_*)는 테스트 키트(docs/DEVELOPMENT.md 3번, "테스트 세트 만들기")의 Legacy 블루프린트를 만들어 두어야 한다.
없으면 skip 된다.
"""
import json
import time

import pytest

from conftest import Client
from schema import check_message, check_state


# ---------------- 연결 / 프로토콜 ----------------

def test_hello_on_connect(client):
    msg = client.recv()
    assert msg["type"] == "hello"
    check_message(msg)
    assert msg["data"]["server"] == "Warudo Event Bridge"
    assert msg["data"]["version"] >= 2


@pytest.mark.parametrize("command", ["get_state", {"type": "get_state"}], ids=["text", "json"])
def test_get_state(client, command):
    client.recv()  # hello
    client.send(command)
    msg = client.wait_for(lambda m: m["type"] == "state")
    assert msg is not None, "get_state 응답(state)이 오지 않음"
    check_state(msg["data"])


@pytest.mark.parametrize("command", ["ping", {"type": "ping"}], ids=["text", "json"])
def test_ping_pong(client, command):
    client.recv()
    client.send(command)
    msg = client.wait_for(lambda m: m["type"] == "pong")
    assert msg is not None, "pong 응답이 오지 않음"
    assert isinstance(msg["timestamp"], int)


def test_unknown_command_returns_error(client):
    client.recv()
    msg = client.command({"type": "this_command_does_not_exist"})
    check_message(msg)
    assert msg["type"] == "result" and msg["ok"] is False
    assert "unknown command" in msg["error"]


def test_invalid_json_returns_error(client):
    client.recv()
    client.send("{not json")
    msg = client.wait_for(lambda m: m["type"] == "error")
    assert msg is not None and "invalid JSON" in msg["data"]


def test_get_state_echoes_id(client):
    client.recv()
    msg = client.command({"type": "get_state"})
    assert msg["type"] == "state"
    check_state(msg["data"])


def test_state_lists_scene_contents(client):
    client.recv()
    st = client.command({"type": "get_state"})["data"]
    types = {a["type"] for a in st["assets"]}
    assert "WarudoEventBridgeAsset" in types, "브리지 에셋 자신이 assets 목록에 없음"
    assert st["clients"] >= 1


def test_clients_count_includes_second_connection(bridge_url):
    a, b = Client(bridge_url), Client(bridge_url)
    try:
        a.recv(); b.recv()
        st = a.command({"type": "get_state"})["data"]
        assert st["clients"] >= 2
    finally:
        a.close(); b.close()


def test_periodic_state_and_seq_increasing(client):
    """대기 중 상태 전송 간격(기본 5초) 안에 state가 오고, seq는 계속 증가해야 한다."""
    client.recv()
    msg = client.wait_for(lambda m: m["type"] == "state" and "seq" in m, timeout=7)
    assert msg is not None, "주기적 state가 7초 안에 오지 않음 (간격 설정이 0이면 실패할 수 있음)"
    seqs = [m["seq"] for m in client.received if "seq" in m]
    assert seqs == sorted(seqs) and len(set(seqs)) == len(seqs), f"seq가 증가하지 않음: {seqs}"


def test_all_received_messages_match_schema(client):
    client.recv()
    client.send("get_state")
    client.wait_for(lambda m: False, timeout=2)  # 2초간 들어오는 것 수집
    for m in client.received:
        check_message(m)


# ---------------- 블루프린트 (테스트용 블루프린트 필요) ----------------

def _trigger(warudo_url, action):
    """Warudo 기본 WebSocket(19190)으로 On WebSocket Action 노드를 실행.
    Warudo 는 같은 노드의 실행 기록을 짧은 간격(약 1초)으로만 갱신하므로, 연속 테스트 사이에 간격을 둔다."""
    from websockets.sync.client import connect
    time.sleep(1.5)
    with connect(warudo_url, open_timeout=5) as ws:
        ws.send(json.dumps({"action": action}))
        time.sleep(0.3)


def test_blueprint_custom_event(client, warudo_url):
    client.recv()
    _trigger(warudo_url, "ewb_test")
    msg = client.wait_for(lambda m: m["type"] == "custom" and m["data"].get("name") == "ewb_test")
    if msg is None:
        pytest.skip("custom 이벤트 없음 - 테스트용 블루프린트(ewb_test)가 씬에 없는 것 같음")
    check_message(msg)
    assert msg["data"]["data"] == {"hello": "warudo", "n": 1}, "데이터 칸의 JSON이 객체로 전달되어야 함"
    assert msg["data"]["blueprint"]["name"]


def test_blueprint_flow_chain(client, warudo_url):
    client.recv()
    _trigger(warudo_url, "ewb_test")
    msg = client.wait_for(
        lambda m: m["type"] == "blueprint_flow"
        and any(n.get("type") == "SendEventBridgeEventNode" for n in m["data"]["executedNodes"]),
        timeout=5,
    )
    if msg is None:
        pytest.skip("blueprint_flow 없음 - 테스트용 블루프린트(ewb_test)가 씬에 없는 것 같음")
    check_message(msg)
    d = msg["data"]
    assert d["node"]["type"] == "OnWebSocketActionNode"
    assert d["outputPort"] == "Exit"
    send = next(n for n in d["executedNodes"] if n["type"] == "SendEventBridgeEventNode")
    assert send["inputs"]["EventName"] == "ewb_test"
    step = d["steps"][0]
    assert step["kind"] == "flow"
    assert step["fromPort"] == "Exit" and step["toPort"] == "Enter"


def test_custom_event_comes_before_flow(client, warudo_url):
    """노드 실행(custom)은 같은 프레임의 실행 체인 보고(blueprint_flow)보다 먼저 나간다."""
    client.recv()
    _trigger(warudo_url, "ewb_test")
    custom = client.wait_for(lambda m: m["type"] == "custom" and m["data"]["name"] == "ewb_test", timeout=5)
    if custom is None:
        pytest.skip("테스트용 블루프린트 없음")
    is_flow = lambda m: m["type"] == "blueprint_flow" and any(n["type"] == "SendEventBridgeEventNode" for n in m["data"]["executedNodes"])         and m["data"]["node"]["type"] == "OnWebSocketActionNode"
    flow = next((m for m in client.received if is_flow(m)), None) or client.wait_for(is_flow, timeout=5)
    assert flow is not None
    # 다른 블루프린트(키 입력 등)의 보고는 무시하고, 이 실행의 custom 과 blueprint_flow 순서만 본다
    assert client.received.index(custom) < client.received.index(flow)
