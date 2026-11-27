import json
import os
import socket
import sys
import time
from urllib.parse import urlparse

import pytest

sys.path.insert(0, os.path.dirname(__file__))

BRIDGE_URL = os.environ.get("EWB_URL", "ws://127.0.0.1:19830/")
WARUDO_URL = os.environ.get("WARUDO_URL", "ws://127.0.0.1:19190/")


def _reachable(url):
    u = urlparse(url)
    try:
        with socket.create_connection((u.hostname, u.port), timeout=1):
            return True
    except OSError:
        return False


@pytest.fixture(scope="session")
def bridge_url():
    if not _reachable(BRIDGE_URL):
        pytest.skip(f"Warudo Event Bridge에 연결할 수 없음 ({BRIDGE_URL}). Warudo를 켜고 에셋을 추가한 뒤 실행하세요.")
    return BRIDGE_URL


@pytest.fixture(scope="session")
def warudo_url():
    if not _reachable(WARUDO_URL):
        pytest.skip(f"Warudo 기본 WebSocket에 연결할 수 없음 ({WARUDO_URL})")
    return WARUDO_URL


class Client:
    """테스트용 동기 클라이언트. 받은 메시지를 순서대로 보관한다."""

    def __init__(self, url):
        from websockets.sync.client import connect
        self._cm = connect(url, max_size=None, open_timeout=5)
        self.ws = self._cm.__enter__()
        self.received = []
        self._ids = 0

    def command(self, cmd, timeout=5.0):
        """명령을 보내고 같은 id 의 응답(result 또는 state)을 기다린다. 그 사이 받은 이벤트는 received 에 남는다."""
        self._ids += 1
        cmd = dict(cmd, id=f"t{self._ids}")
        self.send(cmd)
        msg = self.wait_for(lambda m: m.get("id") == cmd["id"], timeout=timeout)
        assert msg is not None, f"{cmd['type']} 응답이 {timeout}초 안에 오지 않음"
        return msg

    def send(self, text):
        self.ws.send(text if isinstance(text, str) else json.dumps(text))

    def recv(self, timeout=5.0):
        msg = json.loads(self.ws.recv(timeout=timeout))
        self.received.append(msg)
        return msg

    def wait_for(self, predicate, timeout=5.0):
        """조건을 만족하는 메시지가 올 때까지 받는다. 없으면 None."""
        end = time.time() + timeout
        while time.time() < end:
            try:
                msg = self.recv(timeout=max(0.05, end - time.time()))
            except TimeoutError:
                return None
            if predicate(msg):
                return msg
        return None

    def close(self):
        self._cm.__exit__(None, None, None)


@pytest.fixture
def client(bridge_url):
    c = Client(bridge_url)
    yield c
    c.close()
