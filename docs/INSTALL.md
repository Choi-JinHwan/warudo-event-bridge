# 설치 매뉴얼

Warudo Event Bridge를 설치하고, 동작을 확인하고, 블루프린트와 연결하는 방법입니다.
Unity나 Warudo SDK는 필요 없습니다. `.cs` 파일 하나만 복사하면 됩니다.

- 테스트 환경: Warudo 0.15.1 (Steam), Windows 10
- 소요 시간: 약 5분

---

## 1. 스크립트 복사

[`src/WarudoEventBridge.cs`](../src/WarudoEventBridge.cs)를 Warudo의 **Playground** 폴더에 복사합니다.

```
C:\Program Files (x86)\Steam\steamapps\common\Warudo\Warudo_Data\StreamingAssets\Playground\
```

> Steam 라이브러리를 다른 드라이브에 두었다면 `<라이브러리>\steamapps\common\Warudo\...` 입니다.
> Steam에서 Warudo 우클릭 → 관리 → 로컬 파일 보기로 열 수 있습니다.

PowerShell로 복사하려면 (레포 폴더에서):

```powershell
Copy-Item .\src\WarudoEventBridge.cs "C:\Program Files (x86)\Steam\steamapps\common\Warudo\Warudo_Data\StreamingAssets\Playground\"
```

Warudo가 켜져 있으면 파일을 넣는 즉시 자동으로 컴파일됩니다 (핫리로드). 꺼져 있으면 다음에 켤 때 컴파일됩니다.

**컴파일 확인 (선택)**: Warudo 로그 `%USERPROFILE%\AppData\LocalLow\HakuyaLabs\Warudo\Player.log` 에 아래 줄이 보이면 성공입니다.

```
Registered Asset type WarudoEventBridgeAsset
Registered Node type SendEventBridgeEventNode
Registered Node type OnEventBridgeMessageNode
```

`error CS...` 가 보이면 컴파일 실패입니다. 오류 줄을 이슈로 남겨 주세요.

## 2. 에셋 추가

Warudo 편집기 왼쪽 아래의 **+** 버튼 → **Integrations** → **Warudo Event Bridge**

![에셋 추가](images/01-add-asset.jpg)

> 싱글 인스턴스 에셋이라 씬에 하나만 추가됩니다. 이미 있으면 목록에 나오지 않습니다.

## 3. 실행 확인

에셋을 선택하면 맨 위에 `🟢 실행 중: ws://127.0.0.1:19830/` 이 보입니다.

![실행 중](images/02-asset-running.jpg)

| 상태 표시 | 의미 |
|---|---|
| 🟢 실행 중 | 정상. 클라이언트가 접속할 수 있음 |
| 🔴 서버 시작 실패 | 포트가 이미 사용 중. `포트` 값을 바꾸면 바로 재시작됨 |
| ⚪ 중지됨 | 서버 꺼짐. `서버 재시작` 버튼으로 다시 켤 수 있음 |

### 접속 테스트

설치 없이 바로 확인하려면 (레포 폴더에서):

```powershell
powershell -ExecutionPolicy Bypass -File .\examples\powershell\listen.ps1
```

`connected: ws://127.0.0.1:19830/` 와 `hello` 가 나오면 성공입니다. 이 상태로 Warudo에서 배경을 바꾸거나 춤을 틀면 이벤트가 한 줄씩 찍힙니다. 끝내려면 Ctrl+C.

## 4. 설정

| 항목 | 기본값 | 설명 |
|---|---|---|
| 포트 | `19830` | 바꾸면 즉시 재시작 |
| LAN 접속 허용 | 끔 | 켜면 같은 네트워크의 다른 PC에서 접속 가능 (`ws://<이 PC IP>:19830/`). 방화벽에서 포트를 허용해야 할 수 있음 |
| 춤 중 / 대기 중 상태 전송 간격 | `0.5` / `5`초 | 전체 상태(`state`)를 주기적으로 보내는 간격. 0이면 끔 |
| 캐릭터 애니메이션 정보 포함 | 켬 | |
| 블루프린트 실행 감지 | 켬 | |
| 에셋 속성 변경 감지 | 켬 | |
| 위치/회전(Transform) 변경 포함 | 끔 | 켜면 카메라·캐릭터 이동마다 이벤트가 많이 옴 |
| 속성 변경 확인 간격 | `0.25`초 | |
| **외부 명령 허용** | 켬 | 클라이언트가 애니메이션 재생, 블루프린트 트리거, 춤 제어, 설정값 변경을 할 수 있음. **LAN 접속을 켤 때는 주의** |

## 5. 블루프린트 노드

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

## 6. 테스트 키트 (선택)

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

## 7. 테스트 실행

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

## 업데이트 / 제거

- **업데이트**: 새 `WarudoEventBridge.cs` 로 덮어쓰기 → 편집기에서 **Ctrl+R** (속성 패널 새로고침)
- **제거**: 씬에서 에셋 삭제 → Playground 폴더에서 `WarudoEventBridge.cs` 삭제

## 문제 해결

| 증상 | 해결 |
|---|---|
| 스크립트를 바꾼 뒤 편집기 속성 패널이 안 보임 / "Connecting" 에서 멈춤 | 편집기에서 **Ctrl+R** |
| 🔴 서버 시작 실패 | 다른 프로그램이 19830 포트 사용 중 → `포트` 변경 |
| 다른 PC에서 접속 안 됨 | `LAN 접속 허용` 켜기, Windows 방화벽에서 포트 허용 |
| 명령이 `외부 명령이 꺼져 있음` 오류 | 에셋 설정 `외부 명령 허용` 켜기 |
| 애니메이션이 화면에 전혀 반영되지 않음 (Warudo 내부에서는 재생 중) | 켜진 **MMD Player** 가 캐릭터 자세를 고정하고 있는지 확인. MMD Player 를 끄거나 Ctrl+Shift+F9(정지)를 누름. 테스트 키트의 MMD Player 는 꺼진 상태로 만들어지고, 춤이 끝나면 자동으로 꺼짐 |
| 단축키가 안 먹힘 | `key_pressed` 이벤트가 오는지 확인. 오면 키는 정상이고, 같은 키를 쓰는 다른 블루프린트가 동작을 덮어쓰는지 확인 |
| 블루프린트를 아주 빠르게 연달아 실행하면 `blueprint_flow` 가 일부 빠짐 | Warudo 가 실행 기록을 약 1초 간격으로만 갱신하기 때문 (알려진 한계) |
