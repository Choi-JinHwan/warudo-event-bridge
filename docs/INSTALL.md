# 설치 매뉴얼

Warudo Event Bridge를 설치하고 동작을 확인하는 방법입니다.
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
| 애니메이션이 화면에 전혀 반영되지 않음 (Warudo 내부에서는 재생 중) | 켜진 **MMD Player** 가 캐릭터 자세를 고정하고 있는지 확인. MMD Player 를 끄면 반영됨 |

---

블루프린트 노드 사용법, 접속 확인, 테스트 키트, 자동 테스트는 [개발자 가이드](DEVELOPMENT.md)에 있습니다.
