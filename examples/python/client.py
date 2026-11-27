"""
Warudo Event Bridge - Python 예시 클라이언트

설치:  pip install websockets
실행:  python client.py                 # 모든 이벤트 출력 (state 제외)
       python client.py --state         # state 메시지도 출력
       python client.py --url ws://127.0.0.1:19830/

춤이 시작/끝날 때, 캐릭터/배경이 바뀔 때, 블루프린트가 실행될 때 한 줄씩 요약해서 출력한다.
on_event() 안을 고쳐서 원하는 동작(OBS 장면 전환, 디스코드 알림 등)을 붙이면 된다.
"""
import argparse
import asyncio
import json

import websockets


def summarize(msg: dict) -> str:
    t = msg.get("type")
    d = msg.get("data") or {}

    if t == "hello":
        st = d.get("state") or {}
        dance = (st.get("currentDance") or {}).get("danceName")
        return f"연결됨: {d.get('server')} v{d.get('version')} / 씬={st.get('scene')} / 현재 춤={dance}"
    if t == "state":
        cur = d.get("currentDance")
        if cur:
            return f"춤 중: {cur['danceName']} {cur['currentTime']:.1f}/{cur['duration']:.1f}s ({cur['progress']*100:.0f}%)"
        return "대기 중"
    if t.startswith("dance_"):
        return f"{d.get('danceName')} @ {d.get('currentTime')}/{d.get('duration')}s (캐릭터: {(d.get('character') or {}).get('name')})"
    if t == "character_changed":
        return f"{d.get('name')}: {d.get('previousModelName')} -> {d.get('modelName')}"
    if t == "character_animation_changed":
        clips = ", ".join(f"{a['clip']}({a['weight']})" for a in d.get("playingAnimations", []))
        return f"{d.get('name')}: {clips}"
    if t.startswith("environment_"):
        env = d.get("environment") or d
        return f"배경: {d.get('previousSourceName')} -> {d.get('sourceName') or env.get('sourceName')}"
    if t == "blueprint_flow":
        nodes = " -> ".join(n.get("typeTitle") or n.get("type") or "?" for n in d.get("executedNodes", []))
        return f"[{d['blueprint']['name']}] {nodes}"
    if t.startswith("blueprint_"):
        return f"블루프린트 {d.get('name')} (enabled={d.get('enabled')})"
    if t == "asset_property_changed":
        return f"{d.get('name')}.{d.get('key')}: {json.dumps(d.get('oldValue'), ensure_ascii=False)[:60]} -> {json.dumps(d.get('newValue'), ensure_ascii=False)[:60]}"
    if t.startswith("asset_"):
        return f"{d.get('name')} ({d.get('type')})"
    if t == "custom":
        return f"{d.get('name')}: {json.dumps(d.get('data'), ensure_ascii=False)}"
    return json.dumps(d, ensure_ascii=False)[:120]


def on_event(msg: dict) -> None:
    """여기에 원하는 동작을 붙이면 된다."""
    t = msg.get("type")
    d = msg.get("data") or {}
    if t == "dance_started":
        pass  # 예: OBS 장면을 '춤' 장면으로 전환
    elif t in ("dance_finished", "dance_stopped"):
        pass  # 예: 원래 장면으로 복귀
    elif t == "custom" and d.get("name") == "my_event":
        pass  # 블루프린트의 Send WebSocket Event 노드에서 보낸 이벤트


async def main() -> None:
    ap = argparse.ArgumentParser()
    ap.add_argument("--url", default="ws://127.0.0.1:19830/")
    ap.add_argument("--state", action="store_true", help="주기적인 state 메시지도 출력")
    args = ap.parse_args()

    while True:  # Warudo를 재시작해도 자동 재연결
        try:
            async with websockets.connect(args.url, max_size=None) as ws:
                await ws.send("get_state")
                async for raw in ws:
                    msg = json.loads(raw)
                    if msg.get("type") == "state" and not args.state:
                        continue
                    print(f"{msg.get('seq', '-'):>6} {msg['type']:<28} {summarize(msg)}", flush=True)
                    on_event(msg)
        except (OSError, websockets.ConnectionClosed) as e:
            print(f"연결 끊김/실패 ({e}). 3초 후 재시도...", flush=True)
            await asyncio.sleep(3)


if __name__ == "__main__":
    try:
        asyncio.run(main())
    except KeyboardInterrupt:
        pass
