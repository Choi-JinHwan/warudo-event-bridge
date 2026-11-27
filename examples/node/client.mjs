// Warudo Event Bridge - Node.js 예시 클라이언트
//
// 설치:  npm install ws
// 실행:  node client.mjs [ws://127.0.0.1:19830/]
//
// Node 22 이상이면 내장 WebSocket이 있어서 ws 패키지 없이도 동작한다.

const url = process.argv[2] ?? "ws://127.0.0.1:19830/";
const WS = globalThis.WebSocket ?? (await import("ws")).default;

function connect() {
  const ws = new WS(url);

  ws.onopen = () => {
    console.log(`connected: ${url}`);
    ws.send("get_state");
  };

  ws.onmessage = (ev) => {
    const msg = JSON.parse(typeof ev.data === "string" ? ev.data : ev.data.toString());
    const d = msg.data ?? {};
    switch (msg.type) {
      case "state":
        return; // 주기적 상태는 생략
      case "dance_started":
        console.log(`🕺 춤 시작: ${d.danceName} (${d.duration}s, ${d.character?.name})`);
        break;
      case "dance_finished":
      case "dance_stopped":
        console.log(`⏹  춤 끝: ${d.danceName} (${msg.type})`);
        break;
      case "character_changed":
        console.log(`👤 캐릭터 교체: ${d.previousModelName} -> ${d.modelName}`);
        break;
      case "environment_changed":
        console.log(`🏞  배경 교체: ${d.previousSourceName} -> ${d.sourceName}`);
        break;
      case "blueprint_flow":
        console.log(`🔷 [${d.blueprint.name}] ${d.executedNodes.map((n) => n.typeTitle ?? n.type).join(" -> ")}`);
        break;
      case "custom":
        console.log(`✉️  custom ${d.name}:`, d.data);
        break;
      default:
        console.log(msg.type, JSON.stringify(d).slice(0, 120));
    }
  };

  ws.onclose = () => {
    console.log("disconnected, retrying in 3s...");
    setTimeout(connect, 3000);
  };
  ws.onerror = () => {}; // onclose 에서 재연결
}

connect();
