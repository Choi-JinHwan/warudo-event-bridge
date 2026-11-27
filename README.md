# warudo-event-bridge

Warudo 안에서 일어나는 일(춤, 캐릭터·배경 교체, 블루프린트 실행, 에셋 변경 등)을 **WebSocket으로 실시간 전송**하는 Warudo Playground 플러그인입니다.

OBS 오버레이, 방송 봇, 외부 프로그램이 "지금 무슨 춤을 추는지", "어떤 블루프린트가 실행됐는지"를 바로 받아볼 수 있습니다.

```
Warudo ──(WebSocket ws://127.0.0.1:19830/)──▶ OBS 오버레이 / 봇 / 스크립트
```

- Unity나 Warudo SDK 없이 `.cs` 파일 하나로 동작 (Playground 핫리로드)
- 싱글 인스턴스: 씬에 하나만 추가 가능, 재컴파일 시 이전 서버 자동 정리
- 블루프린트에서 직접 이벤트를 보내는 `Send WebSocket Event` 노드 포함
- Warudo 0.15.1에서 테스트

## 설치

1. [`src/WarudoEventBridge.cs`](src/WarudoEventBridge.cs)를 Warudo의 Playground 폴더에 복사합니다.
   ```
   <Steam>\steamapps\common\Warudo\Warudo_Data\StreamingAssets\Playground\
   ```
   Warudo가 켜져 있으면 자동으로 컴파일됩니다.
2. Warudo 편집기에서 **에셋 + → Integrations → Warudo Event Bridge**를 추가합니다.
3. 에셋 상단에 `🟢 실행 중: ws://127.0.0.1:19830/`이 보이면 완료입니다.

> 스크립트를 교체(핫리로드)한 뒤에는 편집기에서 **Ctrl+R**로 새로고침해야 속성 패널이 다시 보입니다. 서버는 계속 동작합니다.

### 설정 (에셋 속성)

| 항목 | 기본값 | 설명 |
|---|---|---|
| 포트 | `19830` | WebSocket 포트 |
| LAN 접속 허용 | 끔 | 끄면 이 PC(127.0.0.1)에서만 접속 가능 |
| 춤 중 상태 전송 간격 | `0.5`초 | 춤 재생 중 전체 상태(`state`) 전송 주기. 0이면 끔 |
| 대기 중 상태 전송 간격 | `5`초 | 춤이 없을 때 `state` 전송 주기. 0이면 끔 |
| 캐릭터 애니메이션 정보 포함 | 켬 | 재생 중인 애니메이션 클립·가중치 포함 |
| 블루프린트 실행 감지 | 켬 | `blueprint_flow` 이벤트 |
| 에셋 속성 변경 감지 | 켬 | `asset_property_changed` 이벤트 |
| 속성 변경 확인 간격 | `0.25`초 | |
| 위치/회전(Transform) 변경 포함 | 끔 | 카메라·캐릭터 이동 시 계속 발생하므로 기본은 끔 |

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

### 클라이언트 → 서버

| 보내는 것 | 응답 |
|---|---|
| `get_state` 또는 `{"type":"get_state"}` | 현재 전체 상태 (`state`) |
| `ping` 또는 `{"type":"ping"}` | `pong` |

## 블루프린트에서 직접 보내기

블루프린트 팔레트의 **Event Bridge → Send WebSocket Event** 노드를 흐름에 연결하면, 실행될 때 연결된 모든 클라이언트에 이렇게 전송됩니다.

```json
{ "type": "custom", "data": { "name": "my_event", "data": { "hello": "warudo" }, "blueprint": { "name": "..." } } }
```

데이터 칸에 JSON을 쓰면 객체로, 그 외는 문자열로 보냅니다.

## 예시

| 경로 | 내용 | 실행 |
|---|---|---|
| [`examples/browser/overlay.html`](examples/browser/overlay.html) | OBS 브라우저 소스용 오버레이 (현재 춤·진행 바·캐릭터·배경·최근 이벤트) | OBS → 브라우저 소스 → 로컬 파일 |
| [`examples/python/client.py`](examples/python/client.py) | 이벤트 요약 출력 + `on_event()`에 동작 연결, 자동 재연결 | `pip install websockets` → `python client.py` |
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

## 테스트 환경

- Warudo 0.15.1 (Steam), Windows 10
- 실제로 확인한 것: 춤 재생·일시정지·재개·끝·정지, 배경 교체(Classroom/Ruins/None), 캐릭터 추가·모델 로드·삭제, 블루프린트 실행 체인(If Branch 분기 포함)·켜기/끄기, `Send WebSocket Event` 노드, Python·PowerShell 예시, 브라우저 오버레이
- Node.js 예시는 이 환경에 Node가 없어 실행해 보지 못했습니다.
