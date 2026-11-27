"""
Warudo Event Bridge - 명령 보내기 예시

설치:  pip install websockets
사용:
  python send_command.py '{"type":"play_animation","animation":"AGIA_Other_wave_hands_01"}'
  python send_command.py '{"type":"play_animation","animation":"AGIA_Idle_cat_01","mode":"idle"}'
  python send_command.py '{"type":"trigger","name":"my_trigger","data":{"user":"viewer1"}}'
  python send_command.py '{"type":"dance","action":"play","motion":"MyDance"}'
  python send_command.py '{"type":"expression","name":"Joy"}'
  python send_command.py '{"type":"set","asset":"Environment","key":"Source","value":"Ruins"}'
  python send_command.py '{"type":"list_animations"}' --max 20

명령의 결과(result)와, 명령 때문에 생긴 이벤트를 몇 초 동안 출력한다.
PowerShell 에서는 작은따옴표 대신:  python send_command.py "{\"type\":\"list_animations\"}"
"""
import argparse
import json
import time

from websockets.sync.client import connect


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("command", help="보낼 JSON 명령")
    ap.add_argument("--url", default="ws://127.0.0.1:19830/")
    ap.add_argument("--wait", type=float, default=2.0, help="결과 뒤에 이벤트를 더 기다릴 시간(초)")
    ap.add_argument("--max", type=int, default=0, help="목록 결과를 이 개수만 출력")
    args = ap.parse_args()

    cmd = json.loads(args.command)
    cmd.setdefault("id", "cli")

    with connect(args.url, max_size=None) as ws:
        ws.recv()  # hello
        ws.send(json.dumps(cmd))
        deadline = time.time() + 10
        got_result = False
        while time.time() < deadline:
            try:
                msg = json.loads(ws.recv(timeout=deadline - time.time()))
            except TimeoutError:
                break
            if msg.get("type") == "state" and msg.get("id") != cmd["id"]:
                continue  # 주기적 상태는 생략
            if args.max and isinstance(msg.get("data"), list):
                msg["data"] = msg["data"][: args.max]
            print(json.dumps(msg, ensure_ascii=False, indent=2))
            if msg.get("id") == cmd["id"] and not got_result:
                got_result = True
                deadline = time.time() + args.wait
        if not got_result:
            print("응답 없음 - Warudo Event Bridge 에셋이 실행 중인지 확인하세요.")


if __name__ == "__main__":
    main()
