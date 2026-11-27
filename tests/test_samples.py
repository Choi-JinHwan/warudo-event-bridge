"""오프라인 테스트: docs/samples/ 의 예시 응답이 문서화된 형식을 지키는지 검사.
Warudo 없이 실행된다.   pytest tests/test_samples.py
"""
import json
import pathlib

import pytest

from schema import check_message

SAMPLES = sorted((pathlib.Path(__file__).parent.parent / "docs" / "samples").glob("*.json"))


def test_samples_exist():
    assert len(SAMPLES) >= 20


@pytest.mark.parametrize("path", SAMPLES, ids=[p.stem for p in SAMPLES])
def test_sample_matches_schema(path):
    msg = json.loads(path.read_text(encoding="utf-8"))
    t = check_message(msg)
    assert t == path.stem, f"파일 이름({path.stem})과 type({t})이 다름"


COMMAND_SAMPLES = sorted((pathlib.Path(__file__).parent.parent / "docs" / "samples" / "commands").glob("*.json"))


@pytest.mark.parametrize("path", COMMAND_SAMPLES, ids=[p.stem for p in COMMAND_SAMPLES])
def test_command_sample(path):
    """docs/samples/commands/*.json : {"request": 명령, "responses": [받은 메시지...]}"""
    sample = json.loads(path.read_text(encoding="utf-8"))
    req = sample["request"]
    assert "type" in req and "id" in req
    replies = [m for m in sample["responses"] if m.get("id") == req["id"]]
    assert len(replies) == 1, "요청 id 에 대한 응답이 정확히 하나여야 함"
    for m in sample["responses"]:
        check_message(m)
    reply = replies[0]
    if req["type"] == "get_state":
        assert reply["type"] == "state"
    elif req["type"] == "ping":
        assert reply["type"] == "pong"
    else:
        assert reply["type"] == "result" and reply["command"] == req["type"]
        assert reply["ok"] == (not path.stem.endswith("_error"))


def test_blueprint_flow_sample_has_chain():
    msg = json.loads((pathlib.Path(__file__).parent.parent / "docs" / "samples" / "blueprint_flow.json").read_text(encoding="utf-8"))
    kinds = [s["kind"] for s in msg["data"]["steps"]]
    assert "flow" in kinds and "data" in kinds
    types = [n["type"] for n in msg["data"]["executedNodes"]]
    assert types[0] == "OnWebSocketActionNode"
    assert "IfBranchNode" in types
