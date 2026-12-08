# warudo-event-bridge

Warudo와 외부 프로그램을 **WebSocket으로 양방향 연결**하는 Warudo Playground 플러그인입니다.

- **Warudo → 밖**: 춤, 캐릭터·배경 교체, 애니메이션, 블루프린트 실행(실행된 노드와 설정값까지), 에셋 변경을 실시간 전송
- **밖 → Warudo**: 애니메이션 재생, 표정, 춤 재생/정지, 블루프린트 트리거, 아무 노드 실행, 설정값 변경

```
                 ┌──── 이벤트 (dance_started, blueprint_flow, ...) ────▶
Warudo ◀── ws://127.0.0.1:19830/ ──▶ OBS 오버레이 / 방송 봇 / 스크립트
                 ◀──── 명령 (play_animation, trigger, dance, ...) ─────
```

- Unity나 Warudo SDK 없이 `.cs` 파일 하나로 동작 (Playground 핫리로드)
- 싱글 인스턴스: 씬에 하나만 추가 가능, 재컴파일 시 이전 서버 자동 정리
- 블루프린트 노드 2개: `Send WebSocket Event`(블루프린트 → 클라이언트), `On Event Bridge Message`(클라이언트 → 블루프린트)
- Warudo 0.15.1에서 테스트, 자동 테스트 포함

## 문서

| 문서 | 내용 |
|---|---|
| [**설치 매뉴얼**](docs/INSTALL.md) | 그림으로 보는 설치·확인·설정·문제 해결 |
| [**개발자 가이드**](docs/DEVELOPMENT.md) | 접속 확인·블루프린트 노드·테스트 키트·자동 테스트 |
| [**예시 응답**](docs/RESPONSES.md) | 이벤트와 명령의 실제 요청/응답 |
| [`docs/samples/`](docs/samples) | 이벤트 타입별 실제 메시지 (JSON) |
| [`docs/samples/commands/`](docs/samples/commands) | 명령별 요청 + 받은 메시지 순서 (JSON) |

## 빠른 시작

1. [`src/WarudoEventBridge.cs`](src/WarudoEventBridge.cs)를 `<Steam>\steamapps\common\Warudo\Warudo_Data\StreamingAssets\Playground\` 에 복사
2. Warudo 편집기 **+ → Integrations → Warudo Event Bridge** 추가
3. 에셋에 `🟢 실행 중: ws://127.0.0.1:19830/` 이 보이면 완료

![에셋](docs/images/02-asset-running.jpg)

자세한 내용과 설정 설명은 [설치 매뉴얼](docs/INSTALL.md)을 보세요.

## 메시지 형식

모든 메시지는 JSON입니다.

```json
{ "type": "dance_started", "timestamp": 1795779689565, "seq": 4, "data": { ... } }
```

- `seq`: 서버가 보낸 순서 (1씩 증가)
- 이벤트가 먼저 나가고, 같은 프레임의 `state`는 그 뒤에 나갑니다.

### 이벤트 목록

실제 수신한 예시는 [`docs/samples/`](docs/samples)에 타입별로 있습니다.

| 분류 | type | 언제 |
|---|---|---|
| 연결 | `hello` | 접속 직후 (현재 전체 상태 포함) |
| | `state` | 주기적 전체 상태 / `get_state` 응답 |
| 춤 (MMD) | `dance_started` | 처음부터 재생 |
| | `dance_paused` / `dance_resumed` | 일시정지 / 이어서 재생 |
| | `dance_finished` | 끝까지 재생 |
| | `dance_stopped` | 정지 버튼 |
| | `dance_looped` / `dance_seeked` | 반복 / 위치 이동 |
| | `dance_changed` | 모션(VMD) 파일 교체 |
| | `player_added` / `player_removed` | MMD Player 에셋 추가·삭제 |
| 캐릭터 | `character_added` / `character_removed` | 캐릭터 에셋 추가·삭제 |
| | `character_changed` | 모델 교체 (`previousModelName` → `modelName`) |
| | `character_animation_changed` | 재생 중 애니메이션 변경 (대기·원샷·블루프린트 등 출처 무관) |
| 배경 | `environment_changed` | 배경 교체 |
| | `environment_loaded` / `environment_unloaded` | 배경 로드 완료 / 해제 |
| | `environment_added` / `environment_removed` | 배경 에셋 추가·삭제 |
| 블루프린트 | `blueprint_flow` | 블루프린트 실행. 실행된 노드 순서·각 노드 설정값·연결 단계 포함 |
| | `blueprint_enabled` / `blueprint_disabled` | 켜기 / 끄기 |
| | `blueprint_added` / `blueprint_removed` / `blueprint_renamed` / `blueprint_modified` | 추가·삭제·이름변경·노드 수 변경 |
| 커스텀 | `custom` | `Send WebSocket Event` 노드 실행 |
| 에셋 공통 | `asset_added` / `asset_removed` / `asset_renamed` | |
| | `asset_activated` / `asset_deactivated` | |
| | `asset_source_changed` / `prop_changed` | 소스(모델·배경·프롭 파일) 교체 |
| | `asset_property_changed` | 아무 설정값 변경 (`key`, `oldValue`, `newValue`) |
| | `scene_changed` | 씬 전환 |

### 주요 데이터

**춤** (`dance_*`, `state.currentDance`)

```json
{
  "danceName": "TestDance",
  "motionSource": "mmdmotion://data/MMD/TestDance.vmd",
  "isPlaying": true,
  "currentTime": 0.017, "duration": 10.0, "progress": 0.002, "remaining": 9.983,
  "currentFrame": 0.51, "totalFrames": 300, "fps": 30, "loop": false,
  "music": { "name": null, "source": null, "offset": 0.0 },
  "camera": { "name": null, "cameraAsset": "Camera 1" },
  "character": { "id": "...", "name": "Character 1" }
}
```

**블루프린트 실행** (`blueprint_flow`)

```json
{
  "blueprint": { "name": "Expression Key Bindings", "enabled": true },
  "node": { "typeTitle": "ON_WEBSOCKET_ACTION" },
  "outputPort": "Exit",
  "executedNodes": [
    { "typeTitle": "ON_WEBSOCKET_ACTION", "inputs": { "Action": "asdf" } },
    { "typeTitle": "IF_BRANCH", "inputs": { "Condition": { "connectedFrom": { "port": "BooleanData" }, "value": "true" } } },
    { "typeTitle": "PLAY_CHARACTER_IDLE_ANIMATION",
      "inputs": {
        "Character": { "name": "Character 1" },
        "Animation": { "name": "AGIA_Idle_sexy_02_pose", "value": "character-animation://resources/..." },
        "TransitionTime": "1.2"
      } }
  ],
  "steps": [
    { "kind": "flow", "from": { "typeTitle": "ON_WEBSOCKET_ACTION" }, "fromPort": "Exit", "to": { "typeTitle": "IF_BRANCH" }, "toPort": "Enter" },
    { "kind": "data", "fromPort": "BooleanData", "toPort": "Condition" },
    { "kind": "flow", "fromPort": "IfTrue", "toPort": "Enter" }
  ]
}
```

- `inputs`: 노드의 설정값. 에셋 ID는 `{id, name}`으로, 리소스 경로는 `{value, name}`으로 풀어서 보냅니다.
- `connectedFrom`: 다른 노드에서 값이 연결된 입력. 이때 `value`는 노드에 저장된 기본값이고, 실제 값은 연결된 노드에서 옵니다.

### 이벤트 추가 (명령 관련)

| type | 언제 |
|---|---|
| `animation_ended` | `play_animation`(oneshot)으로 재생한 애니메이션이 끝남. 다른 애니메이션에 끊겼으면 `"interrupted": true` |
| `command_result` | 블루프린트의 **Run Event Bridge Command** 노드가 명령을 실행함 (모든 클라이언트에게) |
| `key_pressed` | Warudo가 받은 키 입력 (`{"key":"F3","ctrl":true,"shift":true,"combo":"Ctrl+Shift+F3"}`) |
| `result` | 명령에 대한 응답 (보낸 클라이언트에게만) |

## 명령 (클라이언트 → Warudo)

`{"type": "명령", "id": "아무값", ...}` 을 보내면 `{"type":"result","id":"같은값","command":"명령","ok":true,"data":{...}}` 로 응답합니다.
실패하면 `"ok": false, "error": "이유"`. 실제 요청/응답은 [예시 응답](docs/RESPONSES.md)에 있습니다.

| 명령 | 예시 | 하는 일 |
|---|---|---|
| `get_state` | `{"type":"get_state"}` | 현재 전체 상태 (`state` 로 응답) |
| `ping` | `{"type":"ping"}` | `pong` |
| `play_animation` | `{"type":"play_animation","animation":"AGIA_Other_wave_hands_01"}` | 원샷 애니메이션 재생. 끝나면 `animation_ended` |
| | `{"type":"play_animation","animation":"AGIA_Idle_cat_01","mode":"idle"}` | 기본 대기 애니메이션 변경 (씬에 저장됨) |
| `expression` | `{"type":"expression","name":"Joy"}` / `"action":"exit"` / `"exit_all"` | 표정 켜기/끄기 |
| `dance` | `{"type":"dance","action":"play","motion":"MyDance","enable":true}` | 춤 재생·`pause`·`stop`·`seek`(`time`, `"play":true`면 이동 후 재생)·`load`. `enable`: MMD Player 를 켜고 재생, 춤이 끝나거나 정지되면 자동으로 끔. `release`: `stop` 후 MMD Player 끄기 |
| `trigger` | `{"type":"trigger","name":"my_trigger","data":{...}}` | **On Event Bridge Message** 노드가 있는 블루프린트 실행 |
| `invoke_flow` | `{"type":"invoke_flow","blueprint":"BP 이름","node":"노드 id/타입","port":"Exit"}` | 기존 블루프린트의 아무 노드 출력을 직접 실행 |
| `set` | `{"type":"set","asset":"Environment","key":"Source","value":"Ruins"}` | 아무 에셋 설정값 변경 (편집기에서 바꾸는 것과 같음) |
| `invoke_trigger` | `{"type":"invoke_trigger","asset":"Character 1","trigger":"..."}` | 에셋의 버튼 누르기 |
| `list_animations` | `{"type":"list_animations"}` | 사용 가능한 캐릭터 애니메이션 목록 |
| `list_resources` | `{"type":"list_resources","query":"Environment"}` | 리소스 목록 (`CharacterAnimation`, `Environment`, `MMD.Motion` 등) |

- `character` / `player` / `asset` 은 이름 또는 id. 생략하면 그 종류의 첫 번째 에셋.
- `animation`, `motion`, 리소스 `value` 는 파일 이름·라벨·일부 이름·전체 URI 모두 됩니다.
- 명령은 에셋 설정 **외부 명령 허용**이 켜져 있을 때만 동작합니다 (기본 켬). LAN 접속을 켤 때는 주의하세요.

## 블루프린트 노드

블루프린트 팔레트의 **Event Bridge** 카테고리 ([그림 포함 설명](docs/DEVELOPMENT.md#2-블루프린트-노드)).

| 노드 | 방향 | 설명 |
|---|---|---|
| **Send WebSocket Event** | 블루프린트 → 클라이언트 | 실행되면 `{"type":"custom","data":{"name":이벤트 이름,"data":데이터}}` 전송. 데이터가 JSON이면 객체로 |
| **Run Event Bridge Command** | 블루프린트 → Warudo | 클라이언트 명령과 같은 JSON(`play_animation`, `dance`, `trigger` …)을 블루프린트에서 실행. 출력: `성공`, `오류`, `결과`, 흐름 `Exit` / `실패 시`. 단축키 → 이 노드로 무엇이든 실행 가능 |
| **On Event Bridge Message** | 클라이언트 → 블루프린트 | `trigger` 명령을 받으면 실행. 출력: `받은 이름`, `데이터` |

## 예시

| 경로 | 내용 | 실행 |
|---|---|---|
| [`examples/browser/overlay.html`](examples/browser/overlay.html) | OBS 브라우저 소스용 오버레이 (현재 춤·진행 바·캐릭터·배경·최근 이벤트) | OBS → 브라우저 소스 → 로컬 파일 |
| [`examples/python/client.py`](examples/python/client.py) | 이벤트 요약 출력 + `on_event()`에 동작 연결, 자동 재연결 | `pip install websockets` → `python client.py` |
| [`examples/python/send_command.py`](examples/python/send_command.py) | 명령 보내고 결과·이벤트 출력 | `python send_command.py '{"type":"play_animation","animation":"wave_hands"}'` |
| [`examples/node/client.mjs`](examples/node/client.mjs) | Node.js 클라이언트 | `npm install ws` → `node client.mjs` |
| [`examples/powershell/listen.ps1`](examples/powershell/listen.ps1) | 설치 없이 Windows에서 바로 확인, JSONL 로그 저장 | `powershell -ExecutionPolicy Bypass -File listen.ps1` |
| [`tools/make_test_vmd.py`](tools/make_test_vmd.py) | 테스트용 10초짜리 VMD 춤 파일 생성 | `python make_test_vmd.py <Warudo>\...\StreamingAssets\MMD\TestDance.vmd` |

오버레이 주소 뒤에 `?url=ws://IP:19830/`을 붙이면 다른 PC에 연결하고, `?log=0`이면 이벤트 로그를 숨깁니다.

## 동작 방식과 한계

- **춤·캐릭터·배경·에셋**: 매 프레임 씬 상태를 읽어 이전 프레임과 비교합니다. 설정값 변경은 `속성 변경 확인 간격`마다 비교합니다.
- **블루프린트 실행**: Warudo가 편집기에 실행 표시를 보내려고 기록하는 정보(트리거 시각, 실행된 연결 목록)를 읽습니다. Warudo 내부 비공개 필드를 쓰므로 Warudo 업데이트 시 동작이 바뀔 수 있습니다.
  - 같은 트리거를 아주 짧은 간격으로 연달아 실행하면 일부가 하나로 합쳐질 수 있습니다.
- 배경 로드 직후 카메라 Transform 변경이 연속으로 발생하므로 Transform은 기본으로 제외합니다.
- 노드 `typeTitle`은 Warudo 내부 표기(`ON_WEBSOCKET_ACTION` 등)로 나옵니다.
- **켜진 MMD Player 는 춤을 재생하지 않을 때도 캐릭터 자세를 춤 프레임에 고정합니다.** 그동안은 대기·원샷 애니메이션, 블루프린트의 애니메이션 노드가 화면에 반영되지 않습니다. `dance` 명령에 `enable` 을 쓰면 춤이 끝나거나 정지될 때 자동으로 꺼집니다.

## 테스트

```powershell
pip install -r tests/requirements.txt
pytest -v
```

| 파일 | Warudo 필요 | 내용 |
|---|---|---|
| `tests/test_samples.py` | 아니오 | `docs/samples/` 의 이벤트·명령 예시가 형식을 지키는지 |
| `tests/test_live.py` | 예 | 연결·`hello`·`get_state`·`ping`·오류 응답·`seq` 순서·블루프린트 실행 체인 |
| `tests/test_commands.py` | 예 | 애니메이션(원샷·대기)·`trigger` 왕복·`invoke_flow`·표정·춤·`set`·오류 처리 |
| `tests/test_hotkeys.py` | 예 + 테스트 키트 | 단축키 블루프린트 14개: 원샷·대기 애니메이션, 표정, MMD 재생/일시정지/이동/정지, 블루프린트 트리거, 명령 실패 경로 |
| `tests/test_scenarios.py` | 예 + 테스트 키트 | 데이터 왕복(객체·유니코드·배열·빈 값)·원샷/지연 비동기 흐름·데이터로 대기 애니메이션 변경·분기(4가지)·리스너 여러 개·꺼진 블루프린트·표정·토스트·춤 전체 주기 |

Warudo가 꺼져 있으면 라이브 테스트는 skip 됩니다. 블루프린트 테스트는 **[테스트 키트](docs/DEVELOPMENT.md#3-테스트-키트)**(`src/EventBridgeTestKit.cs`)로 버튼 한 번에 준비할 수 있습니다. 씬을 바꾸는 테스트는 끝나면 원래대로 되돌립니다.

## 테스트 환경

- Warudo 0.15.1 (Steam), Windows 10, Python 3.13
- 자동 테스트 100개 (오프라인 46 + 라이브 54), 테스트 키트를 만든 씬에서 실행
- 테스트 키트 단축키(Ctrl+Shift+F1~F12 등)는 실제 키 입력으로도 확인했습니다 (`key_pressed` → 블루프린트 → 명령 실행)
- 직접 확인한 것: 춤 재생·일시정지·재개·끝·정지, 배경 교체(Classroom/Ruins/None), 캐릭터 추가·모델 로드·삭제, 블루프린트 실행 체인(If Branch 분기 포함)·켜기/끄기, 두 블루프린트 노드, 모든 명령, Python·PowerShell 예시, 브라우저 오버레이
- Node.js 예시는 이 환경에 Node가 없어 실행해 보지 못했습니다.
- `dance` 명령은 모션 지정(비동기 로딩 대기)·재생·이동·일시정지·정지까지 확인했습니다. MMD Player가 없는 씬에서는 "찾을 수 없음" 오류 경로만 테스트됩니다.
