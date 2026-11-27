# 예시 응답

아래 내용은 전부 Warudo 0.15.1에서 **실제로 받은 메시지**입니다. ID·시각 등은 환경마다 다릅니다.
전체 원본은 [`samples/`](samples)(이벤트)와 [`samples/commands/`](samples/commands)(명령: 요청 + 받은 메시지 순서)에 있습니다.

- 모든 메시지: `{"type": "...", "timestamp": <unix ms>, "seq": <번호>, "data": {...}}`
- 명령 응답: `{"type": "result", "id": <요청 id>, "command": "...", "ok": true, "data": {...}}`
  실패하면 `{"ok": false, "error": "이유"}`
- 명령 응답(`result`, `pong`, `get_state`의 `state`)은 **보낸 클라이언트에게만** 가고, 이벤트는 **모든 클라이언트에게** 갑니다.

---

## 연결

접속하자마자 `hello`가 옵니다. 현재 전체 상태가 들어 있습니다.

```json
{"type":"hello","timestamp":1795781132300,"data":{
  "server":"Warudo Event Bridge","version":2,
  "state":{"isDancing":false,"currentDance":null,"scene":"asd","clients":0,
           "mmdPlayers":[...],"characters":[...],"environments":[...],"blueprints":[...],"assets":[...]}}}
```

| 보낸 것 | 받는 것 |
|---|---|
| `{"type":"get_state","id":"a9"}` | `{"type":"state","id":"a9","data":{현재 전체 상태}}` |
| `{"type":"ping","id":"a10"}` | `{"type":"pong","id":"a10","timestamp":...}` |
| `{not json` | `{"type":"error","data":"invalid JSON: ..."}` |

---

## 이벤트 (Warudo → 클라이언트)

### 춤 재생 → 일시정지 → 이어서 → 끝 → 정지

순서대로 받은 이벤트입니다 (사이사이 0.5초마다 `state`).

```
dance_started    seq=4   TestDance 0.017/10.0
dance_finished   seq=25  9.974/10.0
dance_started    seq=26  0.017/10.0     ← 끝난 뒤 다시 재생은 started
dance_paused     seq=34  3.237/10.0
dance_resumed    seq=35  3.254/10.0
dance_stopped    seq=41  0.0/10.0
```

```json
{"type":"dance_started","seq":4,"data":{
  "name":"MMD Player","isPlaying":true,
  "danceName":"TestDance","motionSource":"mmdmotion://data/MMD/TestDance.vmd","vmdMotionName":"TestModel",
  "currentTime":0.017,"currentFrame":0.51,"totalFrames":300,"duration":10.0,"progress":0.002,"remaining":9.983,
  "fps":30,"loop":false,"volume":0.5,
  "music":{"name":null,"source":null,"offset":0.0,"usingMusic":false,"musicPlayer":null},
  "camera":{"name":null,"source":null,"cameraAsset":"Camera 1"},
  "character":{"id":"29399e49-...","name":"Character 1"}}}
```

### 배경 교체 (None → Classroom → Ruins → None)

```
asset_source_changed  Environment  None -> Classroom
environment_changed   Environment  None -> Classroom
environment_loaded    Classroom
asset_source_changed  Environment  Classroom -> Ruins
environment_changed   Environment  Classroom -> Ruins
environment_loaded    Ruins
asset_source_changed  Environment  Ruins -> None
environment_changed   Environment  Ruins -> None
environment_unloaded
```

```json
{"type":"environment_changed","data":{"name":"Environment","type":"EnvironmentAsset",
  "source":"environment://data/Environments/Ruins.warudo","sourceName":"Ruins",
  "previousSource":"environment://data/Environments/Classroom.warudo","previousSourceName":"Classroom"}}
```

### 캐릭터 추가 → 모델 로드 → 삭제

```
asset_added           Character 2 (CharacterAsset)
character_added       Character 2
asset_activated       Character 2
asset_source_changed  Character 2  -> Shipilka
character_changed     Character 2  model=Shipilka
character_animation_changed  Character 2
asset_removed         Character 2
character_removed     Character 2
```

### 대기 애니메이션이 바뀔 때 (블루프린트·명령·편집기 무관)

```json
{"type":"character_animation_changed","data":{"name":"Character 1",
  "playingAnimations":[
    {"layer":0,"clip":"AGIA_Idle_cat_01","weight":0.959,"isPlaying":true,"isLooping":true},
    {"layer":0,"clip":"AGIA_Idle_sexy_02_pose","weight":0.041,"isPlaying":true,"isLooping":true}]}}
```

전환 중에는 두 클립이 섞여 나오고(가중치 합 1), 전환이 끝나면 하나만 남습니다.

### 블루프린트 실행

`If Branch`를 거쳐 `Play Character Idle Animation`이 실행된 경우:

```json
{"type":"blueprint_flow","data":{
  "blueprint":{"name":"Expression Key Bindings","enabled":true},
  "node":{"type":"OnWebSocketActionNode","typeTitle":"ON_WEBSOCKET_ACTION"},"outputPort":"Exit",
  "executedNodes":[
    {"type":"OnWebSocketActionNode","inputs":{"Action":"asdf","DataType":{"label":"Boolean","value":1}}},
    {"type":"IfBranchNode","inputs":{"Condition":{"connectedFrom":{"node":{"type":"OnWebSocketActionNode"},"port":"BooleanData"},"value":"true"}}},
    {"type":"PlayCharacterIdleAnimationNode","inputs":{
       "Character":{"id":"29399e49-...","name":"Character 1"},
       "Animation":{"value":"character-animation://resources/Animations/AGIA/01_Idles/AGIA_Idle_sexy_02_pose","name":"AGIA_Idle_sexy_02_pose"},
       "TransitionTime":"1.2"}}],
  "steps":[
    {"kind":"flow","from":{"type":"OnWebSocketActionNode"},"fromPort":"Exit","to":{"type":"IfBranchNode"},"toPort":"Enter"},
    {"kind":"data","from":{"type":"OnWebSocketActionNode"},"fromPort":"BooleanData","to":{"type":"IfBranchNode"},"toPort":"Condition"},
    {"kind":"flow","from":{"type":"IfBranchNode"},"fromPort":"IfTrue","to":{"type":"PlayCharacterIdleAnimationNode"},"toPort":"Enter"}]}}
```

### 에셋 설정값 변경

```json
{"type":"asset_property_changed","data":{"name":"Character 2","type":"CharacterAsset","key":"Meshes","oldValue":null,"newValue":[...]}}
```

---

## 명령 (클라이언트 → Warudo)

### 원샷 애니메이션 재생

```json
→ {"type":"play_animation","id":"a2","character":"Character 1","animation":"AGIA_Other_wave_hands_01","mode":"oneshot"}
```
```json
← {"type":"result","command":"play_animation","id":"a2","ok":true,"data":{
     "character":"Character 1","animation":"AGIA_Other_wave_hands_01",
     "uri":"character-animation://resources/Animations/AGIA/03_Others/AGIA_Other_wave_hands_01",
     "mode":"oneshot","length":0.733}}
← {"type":"character_animation_changed","seq":81,"data":{"name":"Character 1","playingAnimations":[...]}}
← {"type":"animation_ended","seq":82,"data":{"character":"Character 1","animation":"AGIA_Other_wave_hands_01","uri":"..."}}
```

`animation`은 파일 이름, 라벨(`Wave Hands`), 일부(`wave_hand`), 전체 URI 모두 됩니다. 목록은 `list_animations`로 확인합니다.

### 대기 애니메이션 변경

```json
→ {"type":"play_animation","id":"a3","character":"Character 1","animation":"AGIA_Idle_generic_01","mode":"idle"}
← {"type":"character_animation_changed","seq":83,"data":{...}}
← {"type":"result","command":"play_animation","id":"a3","ok":true,"data":{"animation":"AGIA_Idle_generic_01","mode":"idle",...}}
```

`idle`은 캐릭터의 **기본 대기 애니메이션 설정을 바꿉니다** (편집기에서 바꾸는 것과 같고 씬에 저장됨).

### 블루프린트 트리거 (On Event Bridge Message 노드)

```json
→ {"type":"trigger","id":"a4","name":"ewb_trigger","data":{"from":"client","n":1}}
← {"type":"custom","seq":84,"data":{"name":"ewb_trigger","data":{"from":"client","n":1},"blueprint":{"name":"New Blueprint"}}}
← {"type":"result","command":"trigger","id":"a4","ok":true,"data":{"name":"ewb_trigger","fired":1,"nodes":[{"blueprint":"New Blueprint","nodeId":"ca753e64-..."}]}}
← {"type":"blueprint_flow","seq":85,"data":{"node":{"type":"OnEventBridgeMessageNode"},...}}
```

`fired`는 실행된 노드 수입니다. 0이면 그 이름을 받는 노드가 없다는 뜻입니다 (오류 아님).

### 기존 블루프린트 노드 직접 실행

```json
→ {"type":"invoke_flow","id":"a5","blueprint":"New Blueprint","node":"OnWebSocketActionNode","port":"Exit"}
← {"type":"custom","seq":87,"data":{"name":"ewb_test","data":{"hello":"warudo","n":1},...}}
← {"type":"result","command":"invoke_flow","id":"a5","ok":true,"data":{"blueprint":"New Blueprint","node":{...},"port":"Exit"}}
← {"type":"blueprint_flow","seq":88,...}
```

`node`는 노드 id, 타입 이름(`OnWebSocketActionNode`), 노드 이름 중 하나. 블루프린트·노드 id 는 `state.blueprints[].nodes[]` 에 있습니다.

### 춤 재생 (모션 지정)

```json
→ {"type":"dance","id":"d1","action":"play","motion":"TestDance"}
← {"type":"dance_changed","data":{"danceName":"TestDance","previousMotionSource":"",...}}
← {"type":"result","command":"dance","id":"d1","ok":true,"data":{"player":"MMD Player","action":"play","danceName":"TestDance","duration":10.0}}
← {"type":"dance_started","data":{"danceName":"TestDance","currentTime":0.017,"duration":10.0,...}}
```

모션을 바꾸면 VMD 로딩이 끝난 뒤에 재생하고 응답합니다 (테스트에서 약 0.25초). `action`: `play` / `pause` / `stop` / `seek`(`"time":초`) / `load`(모션만 바꿈).

### 설정값 변경

```json
→ {"type":"set","id":"a8","asset":"Warudo Event Bridge","key":"IdleStateInterval","value":5}
← {"type":"result","command":"set","id":"a8","ok":true,"data":{"asset":"Warudo Event Bridge","key":"IdleStateInterval","value":5.0}}
```

리소스 설정(`Source` 등)은 이름만 줘도 됩니다: `{"type":"set","asset":"Environment","key":"Source","value":"Ruins"}`

### 실패 예시

```json
→ {"type":"expression","id":"a6","character":"Character 1","name":"Smile"}
← {"type":"result","command":"expression","id":"a6","ok":false,
   "error":"표정을 찾을 수 없음: Smile (가능: Joy, Angry, Sorrow, Fun, Gao, Wink, Cry, Doya, ...)"}

→ {"type":"dance","id":"a7","action":"play"}
← {"type":"result","command":"dance","id":"a7","ok":false,"error":"MMDPlayerAsset '' 을(를) 찾을 수 없음"}

→ {"type":"play_animation"}
← {"type":"result","command":"play_animation","ok":false,"error":"'animation' 가 필요함"}
```
