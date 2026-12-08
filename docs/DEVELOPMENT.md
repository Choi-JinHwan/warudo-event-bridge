# 개발자 가이드

Event Bridge에 붙는 클라이언트나 블루프린트를 만들고, 플러그인을 테스트하는 방법입니다.
설치는 [설치 매뉴얼](INSTALL.md)을 먼저 보세요. 메시지 형식과 명령 목록은 [README](../README.md), 실제 요청/응답은 [예시 응답](RESPONSES.md)에 있습니다.

---

## 1. 접속 확인

설치 없이 바로 확인하려면 (레포 폴더에서):

```powershell
powershell -ExecutionPolicy Bypass -File .\examples\powershell\listen.ps1
```

`connected: ws://127.0.0.1:19830/` 와 `hello` 가 나오면 성공입니다. 이 상태로 Warudo에서 배경을 바꾸거나 춤을 틀면 이벤트가 한 줄씩 찍힙니다. 끝내려면 Ctrl+C.

## 2. 블루프린트 노드

블루프린트 팔레트에 **Event Bridge** 카테고리가 생깁니다.

![팔레트](images/03-palette-node.jpg)

### Send WebSocket Event: 블루프린트 → 클라이언트

실행되면 연결된 모든 클라이언트에 `custom` 이벤트를 보냅니다.

![Send WebSocket Event 예시](images/04-blueprint-example.jpg)

```json
{"type":"custom","data":{"name":"ewb_test","data":{"hello":"warudo","n":1},"blueprint":{"name":"..."}}}
```

- **이벤트 이름**: 클라이언트에서 구분할 이름
- **데이터**: 문자열 또는 JSON. JSON이면 객체로 풀어서 보냄

### On Event Bridge Message: 클라이언트 → 블루프린트

클라이언트가 `{"type":"trigger","name":"<메시지 이름>","data":...}` 를 보내면 실행됩니다.

![On Event Bridge Message 예시](images/05-trigger-node.jpg)

- **메시지 이름**: 이 이름의 trigger 에만 실행. 비워두면 모든 trigger 에 실행
- **출력 `받은 이름`, `데이터`**: 받은 trigger 이름과 data(JSON은 문자열로)

위 그림처럼 `데이터` 출력을 Send WebSocket Event 의 데이터에 연결하면, 보낸 값이 그대로 되돌아오는 에코 블루프린트가 됩니다.

## 3. 테스트 키트

여러 경우를 한 번에 테스트할 수 있도록, 테스트용 블루프린트와 에셋을 버튼 하나로 만들고 지우는 **Event Bridge Test Kit**가 있습니다.

1. [`src/EventBridgeTestKit.cs`](../src/EventBridgeTestKit.cs)도 Playground 폴더에 복사합니다.
2. **+ → Integrations → Event Bridge Test Kit**를 추가합니다.
3. **테스트 세트 만들기**를 누릅니다. 이름이 `[EB Test]`로 시작하는 것들이 `Event Bridge Test` 그룹에 생깁니다.
4. 다 쓰면 **테스트 세트 지우기**를 누릅니다. 만든 블루프린트, MMD Player, 테스트 춤 파일을 모두 지웁니다.

| 블루프린트 | 보내는 것 | 돌아오는 것 | 확인하는 것 |
|---|---|---|---|
| Legacy | 19190 `{"action":"ewb_test"}` / `trigger ewb_trigger` | `custom ewb_test` / 같은 data | 자동 테스트(`test_live`, `test_commands`)용 |
| Echo | `trigger eb_echo` + data | `custom eb_echo` (같은 data) | 객체·문자열·배열·빈 값 왕복 |
| WS Action | 19190 `{"action":"eb_ws","data":"..."}` | `custom eb_ws` | Warudo 기본 WebSocket 연동 |
| Wave | `trigger eb_wave` | 손 흔들기 → 끝나면 `custom eb_wave_done` | 원샷 애니메이션, 비동기 흐름 |
| Idle | `trigger eb_idle` + 애니메이션 URI | 대기 애니메이션 변경 → `custom eb_idle_done` | 데이터 연결로 노드 설정 |
| Branch | `trigger eb_branch` + `"yes"`/그 외 | `custom eb_branch_true` / `eb_branch_false` | If 분기, `blueprint_flow` 의 분기 표시 |
| Delay | `trigger eb_delay` | 1초 뒤 `custom eb_delay_done` | 지연 실행 |
| Expression | `trigger eb_expr` + 표정 이름 | 표정 토글 → `custom eb_expr_done` | 표정 |
| Toast | `trigger eb_toast` + 문구 | Warudo 화면 알림 → `custom eb_toast_done` | 화면 알림 |
| Hotkey | **Ctrl+Alt+F9** | `custom eb_hotkey` | 키 입력 트리거 |
| Command Error | `trigger eb_cmd_error` | `command_result` ok=false → `custom eb_cmd_failed` | Run Event Bridge Command 실패 경로 |
| Fanout | `trigger eb_multi` | `custom eb_multi_a` + `eb_multi_b` (`fired: 2`) | 같은 이름을 받는 노드 여러 개 |
| Disabled | `trigger eb_disabled` | 없음 (`fired: 0`) | 꺼진 블루프린트는 실행 안 됨 |
| (에셋) `[EB Test] MMD Player` | `dance` 명령 (`enable: true`) | `dance_*` 이벤트 | 10초짜리 테스트 춤 `EBTestDance.vmd`. 평소에는 꺼져 있고 춤 단축키가 켜고 끔 |

### 단축키 (Warudo 실행 중이면 어느 창에서든)

| 키 | 동작 |
|---|---|
| Ctrl+Shift+F1 / F2 | 원샷 애니메이션: 손 흔들기 / 인사 |
| Ctrl+Shift+F3 / F4 / F5 | 대기 애니메이션: 고양이 / 화남 / 원래대로 |
| Ctrl+Shift+F6 | 표정 토글 |
| Ctrl+Shift+F7 / F8 / F9 / F10 | MMD 재생 / 일시정지 / 정지 / 끝 근처(8.5초)부터 재생 |
| Ctrl+Shift+F11 / F12 | 트리거: Branch yes / Echo |
| Ctrl+Alt+F11 / F12 | 트리거: Toast / Delay 1s |

- 성공하면 Warudo 화면에 토스트 알림, 실패하면 빨간 오류 토스트가 뜹니다.
- 각 단축키는 `키 → Run Event Bridge Command → 토스트` 블루프린트라서, 클라이언트로 같은 명령을 보낸 것과 똑같이 동작합니다.
- **숫자 키를 쓰지 않는 이유**: Warudo 기본 `Expression Key Bindings` 블루프린트가 숫자 1, 2를 수정 키(Ctrl/Shift)와 상관없이 받아서, Ctrl+Shift+1을 눌러도 그쪽이 같이 실행되며 테스트 동작을 덮어씁니다.
- 노트북은 F키에 **Fn**이 필요할 수 있습니다.
- 키가 들어오는지는 `key_pressed` 이벤트로 확인할 수 있습니다 (`examples/powershell/listen.ps1`).

직접 눌러 보려면:

```powershell
python examples/python/send_command.py '{"type":"trigger","name":"eb_wave"}'
python examples/python/send_command.py '{"type":"trigger","name":"eb_branch","data":"yes"}'
python examples/python/send_command.py '{"type":"dance","player":"[EB Test] MMD Player","action":"play"}' --wait 12
```

## 4. 테스트 실행

```powershell
pip install -r tests/requirements.txt
pytest -v
```

- `tests/test_samples.py`: Warudo 없이 실행. `docs/samples/` 예시가 형식을 지키는지 검사
- `tests/test_live.py`, `tests/test_commands.py`: Warudo + 에셋이 켜져 있어야 실행 (꺼져 있으면 skip)
- `tests/test_scenarios.py`: 테스트 키트의 블루프린트를 하나씩 실행 (테스트 세트가 없으면 skip)
- `tests/test_hotkeys.py`: 단축키 블루프린트를 키 노드부터 실행 (실제 키 입력과 같은 흐름)
  - 씬을 바꾸는 테스트(대기 애니메이션 등)는 끝나면 원래대로 되돌립니다
  - 원샷 애니메이션 테스트는 캐릭터가 손 흔드는 동작을 한 번 합니다

## 문제 해결

| 증상 | 해결 |
|---|---|
| 단축키가 안 먹힘 | `key_pressed` 이벤트가 오는지 확인. 오면 키는 정상이고, 같은 키를 쓰는 다른 블루프린트가 동작을 덮어쓰는지 확인 |
| 블루프린트를 아주 빠르게 연달아 실행하면 `blueprint_flow` 가 일부 빠짐 | Warudo 가 실행 기록을 약 1초 간격으로만 갱신하기 때문 (알려진 한계) |
| 테스트 중 애니메이션이 화면에 반영되지 않음 | 켜진 MMD Player 가 자세를 고정 중. Ctrl+Shift+F9(정지)를 누름. 테스트 키트의 MMD Player 는 꺼진 상태로 만들어지고, 춤이 끝나면 자동으로 꺼짐 |
