// Warudo Event Bridge (warudo-event-bridge) - Warudo Playground script
// 이 파일을 Warudo 데이터 폴더의 Playground 폴더에 넣으면 자동 컴파일됩니다.
// 씬에 "Warudo Event Bridge" 에셋을 하나 추가하면 WebSocket 서버가 뜹니다 (싱글 인스턴스).
//
// 접속: ws://127.0.0.1:<Port>/
// 서버 -> 클라이언트 메시지 (JSON):
//   { "type": "...", "timestamp": <unix ms>, "seq": <n>, "data": {...} }
//   type: hello | state | pong | error
//   춤:      dance_started | dance_stopped | dance_paused | dance_resumed | dance_finished
//            | dance_looped | dance_changed | dance_seeked | player_added | player_removed
//   캐릭터:  character_added | character_removed | character_changed (모델 교체)
//            | character_animation_changed
//   배경:    environment_added | environment_removed | environment_changed
//            | environment_loaded | environment_unloaded
//   블루프린트: blueprint_flow (노드 실행) | blueprint_enabled | blueprint_disabled
//            | blueprint_added | blueprint_removed | blueprint_renamed | blueprint_modified
//   커스텀:  custom  (블루프린트 노드 Event Bridge > Send WebSocket Event)
//   에셋 공통: asset_added | asset_removed | asset_renamed | asset_activated | asset_deactivated
//            | asset_source_changed | asset_property_changed | prop_changed | scene_changed
// 클라이언트 -> 서버: "get_state" 또는 {"type":"get_state"}, "ping" 또는 {"type":"ping"}

using System;
using System.Collections;
using System.Collections.Generic;
using System.Net;
using System.Reflection;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;
using Warudo.Core;
using Warudo.Core.Attributes;
using Warudo.Core.Scenes;
using Warudo.Plugins.Core.Assets.Character;
using Warudo.Plugins.Core.Events;
using Warudo.Plugins.MMD.Assets;
using WebSocketSharp;
using WebSocketSharp.Server;

[AssetType(Id = "8a3d6c52-7f1e-4b9a-9c2d-5e0f1a2b3c4d", Title = "Warudo Event Bridge", Category = "Integrations", Singleton = true)]
public class WarudoEventBridgeAsset : Asset
{
    // ---------------- UI ----------------
    [Markdown]
    public string Status = "시작 중...";

    [DataInput]
    [Label("포트")]
    public int Port = 19830;

    [DataInput]
    [Label("LAN 접속 허용")]
    [Description("끄면 이 PC(127.0.0.1)에서만 접속 가능")]
    public bool AllowLan = false;

    [DataInput]
    [Label("춤 중 상태 전송 간격(초)")]
    [Description("춤 재생 중 전체 상태를 주기적으로 보냄. 0이면 끔")]
    public float PlayingStateInterval = 0.5f;

    [DataInput]
    [Label("대기 중 상태 전송 간격(초)")]
    [Description("춤이 없을 때 전체 상태를 주기적으로 보냄. 0이면 끔")]
    public float IdleStateInterval = 5f;

    [DataInput]
    [Label("캐릭터 애니메이션 정보 포함")]
    public bool IncludeCharacterAnimations = true;

    [DataInput]
    [Label("블루프린트 실행 감지")]
    [Description("블루프린트 노드의 플로우가 실행될 때마다 blueprint_flow 이벤트 전송")]
    public bool DetectBlueprintFlows = true;

    [DataInput]
    [Label("에셋 속성 변경 감지")]
    [Description("모든 에셋의 설정값 변경을 asset_property_changed 이벤트로 전송")]
    public bool DetectPropertyChanges = true;

    [DataInput]
    [Label("위치/회전(Transform) 변경 포함")]
    [Description("카메라·캐릭터 이동 시 계속 발생하므로 기본은 끔")]
    public bool IncludeTransformChanges = false;

    [DataInput]
    [Label("외부 명령 허용")]
    [Description("클라이언트가 블루프린트 트리거·애니메이션 재생·춤 제어·속성 변경 명령을 보낼 수 있게 함")]
    public bool AllowCommands = true;

    [DataInput]
    [Label("속성 변경 확인 간격(초)")]
    public float PropertyPollInterval = 0.25f;

    [Trigger]
    [Label("서버 재시작")]
    public void RestartTrigger() { RestartServer(); }

    [Trigger]
    [Label("지금 상태 전송")]
    public void SendNowTrigger() { BroadcastState(); }

    // ---------------- 싱글 인스턴스 가드 ----------------
    // Playground 재컴파일 시 정적 필드가 초기화되므로 AppDomain 슬롯에 서버를 보관해 이전 서버를 확실히 정리한다.
    private const string SlotKey = "Warudo.EventBridge.Instance";
    private static readonly string[] LegacySlotKeys = { "Warudo.DanceWebSocketServer.Instance" };
    private const string ServicePath = "/";

    private WebSocketServer server;
    private static volatile string lastStateJson;
    private static volatile bool stateRequested;
    private static readonly System.Collections.Concurrent.ConcurrentQueue<KeyValuePair<EventBridgeSocketBehavior, JObject>> commandQueue
        = new System.Collections.Concurrent.ConcurrentQueue<KeyValuePair<EventBridgeSocketBehavior, JObject>>();
    private static WarudoEventBridgeAsset current;

    private long seq;
    private float stateTimer;
    private readonly Dictionary<Guid, PlayerSnapshot> prevPlayers = new Dictionary<Guid, PlayerSnapshot>();
    private readonly Dictionary<Guid, string> prevCharacterAnims = new Dictionary<Guid, string>();

    // play_animation(oneshot) 으로 재생 중인 것. 끝까지 재생되면 Warudo 콜백이 animation_ended 를 보내고,
    // 중간에 다른 애니메이션 때문에 끊기면 콜백이 오지 않으므로 직접 감지해 interrupted=true 로 보낸다.
    private class RunningOneShot { public string Character; public string Animation; public string Uri; public float Started; }
    private readonly Dictionary<string, RunningOneShot> runningOneShots = new Dictionary<string, RunningOneShot>();

    // dance 명령의 enable 로 켠 MMD Player. 춤이 끝나거나 정지되면 자동으로 꺼서 캐릭터를 놓아준다.
    // (켜진 MMD Player 는 재생 중이 아니어도 캐릭터 자세를 춤 프레임에 고정함)
    private readonly HashSet<Guid> autoReleasePlayers = new HashSet<Guid>();

    // 씬 전체 감시용
    private object prevScene;
    private bool sceneSeeded;
    private float propTimer;
    private readonly Dictionary<Guid, AssetSnapshot> prevAssets = new Dictionary<Guid, AssetSnapshot>();
    private readonly Dictionary<Guid, Dictionary<string, string>> prevProps = new Dictionary<Guid, Dictionary<string, string>>();
    private readonly Dictionary<Guid, GraphSnapshot> prevGraphs = new Dictionary<Guid, GraphSnapshot>();
    private readonly Dictionary<Guid, Dictionary<string, float>> prevFlowTimes = new Dictionary<Guid, Dictionary<string, float>>();
    private readonly List<KeyValuePair<System.Type, Guid>> eventBusHandles = new List<KeyValuePair<System.Type, Guid>>();
    private static FieldInfo flowTimestampsField;

    private class AssetSnapshot
    {
        public string Name;
        public string Type;
        public string Category;
        public bool Active;
        public string Source;
    }

    private class GraphSnapshot
    {
        public string Name;
        public bool Enabled;
        public int NodeCount;
    }

    private class PlayerSnapshot
    {
        public bool Playing;
        public string Motion;
        public float Time;
        public float Duration;
    }

    protected override void OnCreate()
    {
        base.OnCreate();
        current = this;
        Watch(nameof(Port), () => RestartServer());
        Watch(nameof(AllowLan), () => RestartServer());
        StartServer();
        SubscribeEventBus();
        SetActive(true);
    }

    protected override void OnDestroy()
    {
        foreach (var h in eventBusHandles) { try { Context.EventBus.Unsubscribe(h.Key, h.Value); } catch (Exception) { } }
        eventBusHandles.Clear();
        StopServer(false);
        if (current == this) current = null;
        base.OnDestroy();
    }

    private void StartServer()
    {
        StopServer(false);
        StopOrphanServer();
        try
        {
            var addr = AllowLan ? IPAddress.Any : IPAddress.Loopback;
            server = new WebSocketServer(addr, Port);
            server.KeepClean = true;
            server.AddWebSocketService<EventBridgeSocketBehavior>(ServicePath);
            server.Start();
            AppDomain.CurrentDomain.SetData(SlotKey, server);
            SetStatus("🟢 실행 중: `ws://" + (AllowLan ? "<PC IP>" : "127.0.0.1") + ":" + Port + "/`");
            BroadcastState();
        }
        catch (Exception e)
        {
            server = null;
            SetStatus("🔴 서버 시작 실패 (포트 " + Port + " 사용 중일 수 있음): " + e.Message);
            Debug.LogError("[WarudoEventBridge] " + e);
        }
    }

    private void StopServer(bool updateStatus = true)
    {
        if (server == null) return;
        try { if (server.IsListening) server.Stop(); } catch (Exception) { }
        if (ReferenceEquals(AppDomain.CurrentDomain.GetData(SlotKey), server))
            AppDomain.CurrentDomain.SetData(SlotKey, null);
        server = null;
        if (updateStatus) SetStatus("⚪ 중지됨");
    }

    private static void StopOrphanServer()
    {
        // 재컴파일/재생성 이전 인스턴스(이전 이름 버전 포함)가 남긴 서버가 있으면 종료
        var keys = new List<string>(LegacySlotKeys) { SlotKey };
        foreach (var key in keys)
        {
            var orphan = AppDomain.CurrentDomain.GetData(key);
            if (orphan == null) continue;
            try
            {
                var stop = orphan.GetType().GetMethod("Stop", System.Type.EmptyTypes);
                if (stop != null) stop.Invoke(orphan, null);
            }
            catch (Exception) { }
            AppDomain.CurrentDomain.SetData(key, null);
        }
    }

    private void RestartServer() { StartServer(); }

    private void SetStatus(string s)
    {
        Status = s;
        try { BroadcastDataInput(nameof(Status)); } catch (Exception) { }
    }

    // ---------------- 메인 루프 (Unity 메인 스레드) ----------------
    public override void OnUpdate()
    {
        base.OnUpdate();
        if (server == null || !server.IsListening) return;

        JObject state;
        try { state = BuildState(); }
        catch (Exception e) { Debug.LogError("[WarudoEventBridge] " + e); return; }

        // 이벤트를 먼저 보내고, 그 다음 상태를 보낸다 (seq 순서 보장)
        try { DetectSceneEvents(); }
        catch (Exception e) { Debug.LogError("[WarudoEventBridge] scene watch: " + e); }
        DetectEvents(state);
        lastStateJson = state.ToString(Formatting.None);
        ProcessCommands(state);

        if (stateRequested)
        {
            stateRequested = false;
            Broadcast(Envelope("state", state));
        }

        var anyPlaying = state.Value<bool>("isDancing");
        var interval = anyPlaying ? PlayingStateInterval : IdleStateInterval;
        if (interval > 0f)
        {
            stateTimer += UnityEngine.Time.unscaledDeltaTime;
            if (stateTimer >= interval)
            {
                stateTimer = 0f;
                Broadcast(Envelope("state", state));
            }
        }
    }

    private void BroadcastState()
    {
        try { Broadcast(Envelope("state", BuildState())); } catch (Exception) { }
    }

    private string Envelope(string type, JToken data)
    {
        var o = new JObject
        {
            ["type"] = type,
            ["timestamp"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            ["seq"] = ++seq,
            ["data"] = data
        };
        return o.ToString(Formatting.None);
    }

    private void Emit(string type, JToken data) { Broadcast(Envelope(type, data)); }

    private void Broadcast(string json)
    {
        var s = server;
        if (s == null || !s.IsListening) return;
        try
        {
            var host = s.WebSocketServices[ServicePath];
            if (host != null && host.Sessions.Count > 0) host.Sessions.Broadcast(json);
        }
        catch (Exception e) { Debug.LogWarning("[WarudoEventBridge] broadcast failed: " + e.Message); }
    }

    // ---------------- 상태 수집 ----------------
    private JObject BuildState()
    {
        var scene = Context.OpenedScene;
        var players = new JArray();
        var characters = new JArray();
        var environments = new JArray();
        var assets = new JArray();
        var graphs = new JArray();
        JObject activeDance = null;

        if (scene != null)
        {
            foreach (var g in scene.GetGraphList()) graphs.Add(GraphInfo(g));
            foreach (var asset in scene.GetAssetList())
            {
                assets.Add(AssetInfo(asset));
                if (asset.GetType().Name == "EnvironmentAsset")
                {
                    var env = AssetInfo(asset);
                    env["sourceName"] = FileStem(SafeString(() => GetMember(asset, "Source")));
                    env["loadedScene"] = SafeString(() => GetMember(GetMember(asset, "LoadedScene"), "name"));
                    environments.Add(env);
                    continue;
                }
                var p = asset as MMDPlayerAsset;
                if (p != null)
                {
                    var pj = BuildPlayer(p);
                    players.Add(pj);
                    if (activeDance == null && pj.Value<bool>("isPlaying")) activeDance = pj;
                    continue;
                }
                var c = asset as CharacterAsset;
                if (c != null) characters.Add(BuildCharacter(c));
            }
        }

        return new JObject
        {
            ["isDancing"] = activeDance != null,
            ["currentDance"] = activeDance != null ? (JToken)activeDance.DeepClone() : JValue.CreateNull(),
            ["scene"] = scene != null ? (JToken)SafeString(() => GetMember(scene, "Name")) : JValue.CreateNull(),
            ["clients"] = ClientCount(),
            ["mmdPlayers"] = players,
            ["characters"] = characters,
            ["environments"] = environments,
            ["blueprints"] = graphs,
            ["assets"] = assets,
        };
    }

    private JObject BuildPlayer(MMDPlayerAsset p)
    {
        float time = Safe(() => p.CurrentTime, 0f);
        float frame = Safe(() => p.CurrentFrame, 0f);
        int fps = Safe(() => p.FPS, 30);
        int totalFrames = GetTotalFrames(p);
        float duration = 0f;
        if (totalFrames > 0)
        {
            var conv = CallPrivate(p, "FrameToTime", (float)totalFrames);
            duration = conv != null ? ToFloat(conv) : totalFrames / (float)Math.Max(fps, 1);
        }

        var charAsset = Safe<Asset>(() => p.Character, null);

        var playback = Safe<object>(() => p.Playback, null);

        return new JObject
        {
            ["id"] = p.Id.ToString(),
            ["name"] = p.Name,
            ["active"] = p.Active,
            ["enabled"] = Safe(() => p.Enabled, false),
            ["isPlaying"] = Safe(() => p.IsPlaying, false),
            ["danceName"] = FileStem(p.MotionVMDSource),
            ["motionSource"] = p.MotionVMDSource,
            ["vmdMotionName"] = SafeString(() => GetVmdMotionName(p)),
            ["currentTime"] = Round(time),
            ["currentFrame"] = Round(frame),
            ["totalFrames"] = totalFrames,
            ["duration"] = Round(duration),
            ["progress"] = duration > 0 ? Round(Mathf.Clamp01(time / duration)) : 0f,
            ["remaining"] = duration > 0 ? Round(Mathf.Max(0f, duration - time)) : 0f,
            ["fps"] = fps,
            ["loop"] = ToJ(GetMember(playback, "IsLooping")),
            ["volume"] = ToJ(GetMember(playback, "Volume")),
            ["manualPlayback"] = Safe(() => p.ManualPlayback, false),
            ["playFaceAnimation"] = Safe(() => p.PlayFaceAnimation, false),
            ["music"] = new JObject
            {
                ["name"] = FileStem(p.MusicSource),
                ["source"] = p.MusicSource,
                ["offset"] = Round(Safe(() => p.MusicOffset, 0f)),
                ["usingMusic"] = ToJ(CallPrivate(p, "IsUsingMusic")),
                ["musicPlayer"] = p.MusicPlayer != null ? p.MusicPlayer.Name : null,
            },
            ["camera"] = new JObject
            {
                ["name"] = FileStem(p.CameraVMDSource),
                ["source"] = p.CameraVMDSource,
                ["cameraAsset"] = p.Camera != null ? p.Camera.Name : null,
            },
            ["character"] = charAsset != null
                ? new JObject { ["id"] = charAsset.Id.ToString(), ["name"] = charAsset.Name }
                : (JToken)JValue.CreateNull(),
        };
    }

    private JObject BuildCharacter(CharacterAsset c)
    {
        var o = new JObject
        {
            ["id"] = c.Id.ToString(),
            ["name"] = c.Name,
            ["active"] = c.Active,
            ["source"] = SafeString(() => GetMember(c, "Source")),
            ["defaultIdleAnimation"] = c.DefaultIdleAnimation,
            ["idleAnimationName"] = FileStem(c.DefaultIdleAnimation),
        };
        if (IncludeCharacterAnimations)
        {
            o["overlappingAnimations"] = BuildOverlapping(c);
            o["playingAnimations"] = BuildAnimancerStates(Safe<object>(() => c.Animancer, null));
        }
        return o;
    }

    private static JArray BuildOverlapping(CharacterAsset c)
    {
        var arr = new JArray();
        var list = GetMember(c, "OverlappingAnimations") as IEnumerable;
        if (list == null) return arr;
        foreach (var a in list)
        {
            if (a == null) continue;
            var src = SafeString(() => GetMember(a, "Animation"));
            arr.Add(new JObject
            {
                ["animation"] = src,
                ["name"] = FileStem(src),
                ["enabled"] = ToJ(GetMember(a, "Enabled")),
                ["weight"] = ToJ(GetMember(a, "Weight")),
                ["speed"] = ToJ(GetMember(a, "Speed")),
                ["masked"] = ToJ(GetMember(a, "Masked")),
                ["loop"] = ToJ(GetMember(a, "Loop")),
            });
        }
        return arr;
    }

    private static JArray BuildAnimancerStates(object animancer)
    {
        var arr = new JArray();
        if (animancer == null) return arr;
        var layers = GetMember(animancer, "Layers") as IEnumerable;
        if (layers == null) return arr;
        int li = 0;
        foreach (var layer in layers)
        {
            var states = GetMember(layer, "ActiveStates") as IEnumerable
                         ?? GetMember(layer, "States") as IEnumerable;
            if (states == null)
            {
                var cur = GetMember(layer, "CurrentState");
                states = cur != null ? new[] { cur } : null;
            }
            if (states != null)
            {
                foreach (var st in states)
                {
                    if (st == null) continue;
                    var w = ToFloat(GetMember(st, "Weight"));
                    if (w <= 0.001f) continue;
                    var clip = GetMember(st, "Clip") as UnityEngine.Object;
                    arr.Add(new JObject
                    {
                        ["layer"] = li,
                        ["clip"] = clip != null ? clip.name : SafeString(() => GetMember(st, "Key")),
                        ["weight"] = Round(w),
                        ["time"] = Round(ToFloat(GetMember(st, "Time"))),
                        ["normalizedTime"] = Round(ToFloat(GetMember(st, "NormalizedTime"))),
                        ["length"] = Round(ToFloat(GetMember(st, "Length"))),
                        ["speed"] = Round(ToFloat(GetMember(st, "Speed"))),
                        ["isPlaying"] = ToJ(GetMember(st, "IsPlaying")),
                        ["isLooping"] = ToJ(GetMember(st, "IsLooping")),
                    });
                }
            }
            li++;
        }
        return arr;
    }

    private static int GetTotalFrames(MMDPlayerAsset p)
    {
        try
        {
            var player = p.UnityVMDPlayer;
            if (player == null) return 0;
            var reader = player.VMDReader;
            if (reader == null) return 0;
            foreach (var n in new[] { "FrameCount", "MaxFrame", "LastFrame", "FrameLength" })
            {
                var v = GetMember(reader, n);
                if (v != null) return Convert.ToInt32(v);
            }
            var vmd = GetMember(reader, "RawVMD") ?? GetMember(reader, "VMD") ?? GetMember(reader, "Vmd");
            var fc = GetMember(vmd, "FrameCount");
            if (fc != null) return Convert.ToInt32(fc);
        }
        catch (Exception) { }
        return 0;
    }

    private static string GetVmdMotionName(MMDPlayerAsset p)
    {
        var player = p.UnityVMDPlayer;
        if (player == null) return null;
        var reader = player.VMDReader;
        var vmd = GetMember(reader, "RawVMD") ?? GetMember(reader, "VMD") ?? GetMember(reader, "Vmd");
        var n = GetMember(vmd, "MotionName") ?? GetMember(reader, "MotionName");
        return n != null ? n.ToString() : null;
    }

    // ---------------- 이벤트 감지 ----------------
    private void DetectEvents(JObject state)
    {
        var seen = new HashSet<Guid>();
        foreach (JObject pj in (JArray)state["mmdPlayers"])
        {
            var id = Guid.Parse(pj.Value<string>("id"));
            seen.Add(id);
            var now = new PlayerSnapshot
            {
                Playing = pj.Value<bool>("isPlaying"),
                Motion = pj.Value<string>("motionSource"),
                Time = pj.Value<float>("currentTime"),
                Duration = pj.Value<float>("duration"),
            };

            PlayerSnapshot prev;
            if (!prevPlayers.TryGetValue(id, out prev))
            {
                prevPlayers[id] = now;
                Emit("player_added", pj);
                if (now.Playing) Emit("dance_started", pj);
                continue;
            }

            if (prev.Motion != now.Motion)
                Emit("dance_changed", WithPrev(pj, "previousMotionSource", prev.Motion));

            if (!prev.Playing && now.Playing)
            {
                // 같은 춤을 멈춘 지점 근처에서 이어서 재생하면 resumed, 처음부터 다시 틀면 started
                bool resumed = prev.Motion == now.Motion && prev.Time > 0.001f && Math.Abs(now.Time - prev.Time) < 0.5f;
                Emit(resumed ? "dance_resumed" : "dance_started", pj);
            }
            else if (prev.Playing && !now.Playing)
            {
                string type;
                if (prev.Duration > 0 && prev.Time >= prev.Duration - 0.25f) type = "dance_finished";
                else if (now.Time < 0.001f) type = "dance_stopped";  // 정지는 시간이 정확히 0으로 돌아감. 시작 직후 일시정지(0.0x초)와 구분
                else type = "dance_paused";
                Emit(type, pj);
                if (type != "dance_paused") ReleaseIfAuto(id);
            }
            else if (prev.Playing && now.Playing)
            {
                float dt = now.Time - prev.Time;
                if (dt < -0.5f)
                    Emit(prev.Duration > 0 && prev.Time >= prev.Duration - 1f && now.Time < 1f ? "dance_looped" : "dance_seeked", pj);
                else if (dt > 2f)
                    Emit("dance_seeked", pj);
            }
            else if (prev.Time > 0.001f && now.Time < 0.001f && prev.Motion == now.Motion)
            {
                Emit("dance_stopped", pj); // 일시정지 상태에서 정지
                ReleaseIfAuto(id);
            }
            else if (Math.Abs(now.Time - prev.Time) > 0.5f)
            {
                Emit("dance_seeked", pj);
            }

            prevPlayers[id] = now;
        }

        var removed = new List<Guid>();
        foreach (var id in prevPlayers.Keys) if (!seen.Contains(id)) removed.Add(id);
        foreach (var id in removed)
        {
            prevPlayers.Remove(id);
            Emit("player_removed", new JObject { ["id"] = id.ToString() });
        }

        if (!IncludeCharacterAnimations) return;
        foreach (JObject cj in (JArray)state["characters"])
        {
            var id = Guid.Parse(cj.Value<string>("id"));
            var sig = AnimSignature(cj);
            string prevSig;
            if (prevCharacterAnims.TryGetValue(id, out prevSig) && prevSig != sig)
                Emit("character_animation_changed", cj);
            prevCharacterAnims[id] = sig;
        }

        // 원샷이 콜백 없이 사라졌으면(다른 애니메이션에 끊김) animation_ended(interrupted) 로 알림
        if (runningOneShots.Count == 0) return;
        var nowTime = UnityEngine.Time.realtimeSinceStartup;
        var gone = new List<string>();
        foreach (var kv in runningOneShots)
        {
            if (nowTime - kv.Value.Started < 0.3f) continue; // 막 시작한 건 아직 레이어에 안 올라왔을 수 있음
            var stillPlaying = false;
            foreach (JObject cj in (JArray)state["characters"])
            {
                if (cj.Value<string>("name") != kv.Value.Character) continue;
                var playing = cj["playingAnimations"] as JArray;
                if (playing != null) foreach (var a in playing) if (a.Value<string>("clip") == kv.Value.Animation) stillPlaying = true;
            }
            if (!stillPlaying) gone.Add(kv.Key);
        }
        foreach (var k in gone)
        {
            var r = runningOneShots[k];
            runningOneShots.Remove(k);
            Emit("animation_ended", new JObject { ["character"] = r.Character, ["animation"] = r.Animation, ["uri"] = r.Uri, ["interrupted"] = true });
        }
    }

    private void ReleaseIfAuto(Guid playerId)
    {
        if (!autoReleasePlayers.Remove(playerId)) return;
        var p = Safe(() => Context.OpenedScene.GetAsset(playerId), null);
        if (p != null) { try { p.SetDataInput("Enabled", false, true); } catch (Exception) { } }
    }

    private static string AnimSignature(JObject cj)
    {
        var parts = new List<string> { cj.Value<string>("defaultIdleAnimation") ?? "" };
        var playing = cj["playingAnimations"] as JArray;
        if (playing != null) foreach (var a in playing) parts.Add(a.Value<string>("clip") ?? "");
        var ov = cj["overlappingAnimations"] as JArray;
        if (ov != null) foreach (var a in ov) parts.Add((a.Value<string>("animation") ?? "") + ":" + a["enabled"]);
        parts.Sort(StringComparer.Ordinal);
        return string.Join("|", parts.ToArray());
    }

    private static JObject WithPrev(JObject pj, string key, string value)
    {
        var o = (JObject)pj.DeepClone();
        o[key] = value;
        return o;
    }

    private int ClientCount()
    {
        try
        {
            var s = server;
            var host = s != null ? s.WebSocketServices[ServicePath] : null;
            return host != null ? host.Sessions.Count : 0;
        }
        catch (Exception) { return 0; }
    }

    // ---------------- 씬 전체 감시: 에셋 / 캐릭터 / 배경 / 블루프린트 ----------------
    private void SubscribeEventBus()
    {
        try
        {
            eventBusHandles.Add(new KeyValuePair<System.Type, Guid>(typeof(EnvironmentLoadedEvent), Context.EventBus.Subscribe<EnvironmentLoadedEvent>(e =>
            {
                var env = e.Environment;
                Emit("environment_loaded", new JObject
                {
                    ["environment"] = env != null ? (JToken)AssetInfo(env) : JValue.CreateNull(),
                    ["sourceName"] = env != null ? FileStem(env.Source) : null,
                    ["loadedScene"] = SafeString(() => GetMember(e.LoadedScene, "name")),
                });
            })));
            eventBusHandles.Add(new KeyValuePair<System.Type, Guid>(typeof(EnvironmentUnloadedEvent), Context.EventBus.Subscribe<EnvironmentUnloadedEvent>(e =>
            {
                Emit("environment_unloaded", new JObject());
            })));
            // Warudo 가 받은 키 입력 (단축키 블루프린트의 On Keystroke Pressed 와 같은 신호)
            eventBusHandles.Add(new KeyValuePair<System.Type, Guid>(typeof(KeystrokePressedEvent), Context.EventBus.Subscribe<KeystrokePressedEvent>(e =>
            {
                Emit("key_pressed", new JObject
                {
                    ["key"] = e.Keystroke.ToString(),
                    ["ctrl"] = e.Ctrl, ["shift"] = e.Shift, ["alt"] = e.Alt, ["meta"] = e.Meta,
                    ["combo"] = (e.Ctrl ? "Ctrl+" : "") + (e.Shift ? "Shift+" : "") + (e.Alt ? "Alt+" : "") + (e.Meta ? "Win+" : "") + e.Keystroke,
                });
            })));
        }
        catch (Exception ex) { Debug.LogWarning("[WarudoEventBridge] EventBus subscribe failed: " + ex.Message); }
    }

    private void DetectSceneEvents()
    {
        var scene = Context.OpenedScene;
        if (!ReferenceEquals(scene, prevScene))
        {
            // 씬이 바뀌면 기존 기록을 버리고 새로 시작 (추가/삭제 이벤트 폭주 방지)
            var hadScene = prevScene != null;
            prevScene = scene;
            prevAssets.Clear(); prevProps.Clear(); prevGraphs.Clear(); prevFlowTimes.Clear(); prevFlowChains.Clear(); lastChainByStart.Clear();
            prevPlayers.Clear(); prevCharacterAnims.Clear();
            sceneSeeded = false;
            if (hadScene || scene != null)
                Emit("scene_changed", new JObject { ["scene"] = scene != null ? (JToken)SafeString(() => GetMember(scene, "Name")) : JValue.CreateNull() });
        }
        if (scene == null) return;

        bool emit = sceneSeeded;
        WatchAssets(scene, emit);
        WatchGraphs(scene, emit);

        propTimer += UnityEngine.Time.unscaledDeltaTime;
        if (DetectPropertyChanges && (propTimer >= PropertyPollInterval || !sceneSeeded))
        {
            propTimer = 0f;
            WatchProperties(scene, emit);
        }
        sceneSeeded = true;
    }

    private void WatchAssets(Scene scene, bool emit)
    {
        var seen = new HashSet<Guid>();
        foreach (var asset in scene.GetAssetList())
        {
            if (asset == null) continue;
            seen.Add(asset.Id);
            var now = new AssetSnapshot
            {
                Name = asset.Name,
                Type = asset.GetType().Name,
                Category = AssetCategory(asset),
                Active = asset.Active,
                Source = SafeString(() => GetMember(asset, "Source")),
            };

            AssetSnapshot prev;
            if (!prevAssets.TryGetValue(asset.Id, out prev))
            {
                prevAssets[asset.Id] = now;
                if (emit)
                {
                    var info = AssetInfo(asset);
                    Emit("asset_added", info);
                    if (now.Type == "CharacterAsset") Emit("character_added", CharacterEventData(asset, null));
                    if (now.Type == "EnvironmentAsset") Emit("environment_added", info);
                }
                continue;
            }

            if (prev.Name != now.Name)
            {
                var d = AssetInfo(asset); d["previousName"] = prev.Name;
                Emit("asset_renamed", d);
            }
            if (prev.Active != now.Active)
                Emit(now.Active ? "asset_activated" : "asset_deactivated", AssetInfo(asset));

            if (prev.Source != now.Source)
            {
                var d = AssetInfo(asset);
                d["previousSource"] = prev.Source;
                d["previousSourceName"] = FileStem(prev.Source);
                d["sourceName"] = FileStem(now.Source);
                Emit("asset_source_changed", d);
                if (now.Type == "CharacterAsset") Emit("character_changed", CharacterEventData(asset, prev.Source));
                else if (now.Type == "EnvironmentAsset") Emit("environment_changed", d);
                else if (now.Type == "PropAsset") Emit("prop_changed", d);
            }
            prevAssets[asset.Id] = now;
        }

        var removed = new List<Guid>();
        foreach (var id in prevAssets.Keys) if (!seen.Contains(id)) removed.Add(id);
        foreach (var id in removed)
        {
            var p = prevAssets[id];
            prevAssets.Remove(id);
            prevProps.Remove(id);
            var d = new JObject
            {
                ["id"] = id.ToString(), ["name"] = p.Name, ["type"] = p.Type, ["category"] = p.Category,
                ["source"] = p.Source, ["sourceName"] = FileStem(p.Source),
            };
            Emit("asset_removed", d);
            if (p.Type == "CharacterAsset") Emit("character_removed", d);
            if (p.Type == "EnvironmentAsset") Emit("environment_removed", d);
        }
    }

    private JObject CharacterEventData(Asset asset, string previousSource)
    {
        var c = asset as CharacterAsset;
        var d = c != null ? BuildCharacter(c) : AssetInfo(asset);
        var src = SafeString(() => GetMember(asset, "Source"));
        d["source"] = src;
        d["modelName"] = FileStem(src);
        if (previousSource != null)
        {
            d["previousSource"] = previousSource;
            d["previousModelName"] = FileStem(previousSource);
        }
        return d;
    }

    private void WatchGraphs(Scene scene, bool emit)
    {
        var seen = new HashSet<Guid>();
        foreach (var g in scene.GetGraphList())
        {
            if (g == null) continue;
            seen.Add(g.Id);
            var nodes = Safe(() => g.GetNodes(), null);
            var now = new GraphSnapshot { Name = g.Name, Enabled = g.Enabled, NodeCount = nodes != null ? nodes.Count : 0 };

            GraphSnapshot prev;
            if (!prevGraphs.TryGetValue(g.Id, out prev))
            {
                prevGraphs[g.Id] = now;
                if (emit) Emit("blueprint_added", GraphInfo(g));
            }
            else
            {
                if (prev.Name != now.Name)
                {
                    var d = GraphInfo(g); d["previousName"] = prev.Name;
                    Emit("blueprint_renamed", d);
                }
                if (prev.Enabled != now.Enabled)
                    Emit(now.Enabled ? "blueprint_enabled" : "blueprint_disabled", GraphInfo(g));
                if (prev.NodeCount != now.NodeCount)
                {
                    var d = GraphInfo(g); d["previousNodeCount"] = prev.NodeCount;
                    Emit("blueprint_modified", d);
                }
                prevGraphs[g.Id] = now;
            }

            if (DetectBlueprintFlows) WatchFlows(g, emit);
        }

        var removed = new List<Guid>();
        foreach (var id in prevGraphs.Keys) if (!seen.Contains(id)) removed.Add(id);
        foreach (var id in removed)
        {
            var p = prevGraphs[id];
            prevGraphs.Remove(id);
            prevFlowTimes.Remove(id);
            Emit("blueprint_removed", new JObject { ["id"] = id.ToString(), ["name"] = p.Name });
        }
    }

    // 블루프린트 실행 감지 (두 가지 신호를 함께 사용)
    // 1) Graph.lastInvokeFlowBroadcastTimestamps: (노드ID, 출력포트) -> 마지막 실행시각. 트리거 노드가 실행될 때마다 갱신.
    // 2) Flow.GetSerializedActiveConnections(): 한 번의 실행에서 지나간 연결 전체 ("노드::포트->노드::포트" 줄 목록).
    //    이걸로 트리거 이후 If/Branch/동작 노드까지 실행 체인 전체를 알 수 있다.
    private static readonly string[] FlowFieldNames = { "invokedFlow", "eventHandlerFlow" };
    private static readonly Dictionary<string, FieldInfo> flowFields = new Dictionary<string, FieldInfo>();
    private readonly Dictionary<string, string> prevFlowChains = new Dictionary<string, string>();
    private readonly Dictionary<string, List<FlowStep>> lastChainByStart = new Dictionary<string, List<FlowStep>>();

    private class FlowStep
    {
        public string FromId, FromPort, ToId, ToPort;
    }

    private void WatchFlows(Warudo.Core.Graphs.Graph g, bool emit)
    {
        // --- 1) 트리거 시각 ---
        if (flowTimestampsField == null)
            flowTimestampsField = typeof(Warudo.Core.Graphs.Graph).GetField("lastInvokeFlowBroadcastTimestamps", BindingFlags.NonPublic | BindingFlags.Instance);
        var fired = new List<KeyValuePair<string, float>>(); // "nodeId|port" -> time
        var dict = flowTimestampsField != null ? flowTimestampsField.GetValue(g) as IDictionary : null;
        if (dict != null)
        {
            Dictionary<string, float> prev;
            if (!prevFlowTimes.TryGetValue(g.Id, out prev))
            {
                prev = new Dictionary<string, float>();
                prevFlowTimes[g.Id] = prev;
            }
            foreach (DictionaryEntry de in dict)
            {
                var key = de.Key;
                var nodeId = SafeString(() => GetMember(key, "Item1"));
                var port = SafeString(() => GetMember(key, "Item2"));
                var k = nodeId + "|" + port;
                var t = ToFloat(de.Value);
                float old;
                if (!prev.TryGetValue(k, out old) || Math.Abs(old - t) > 0.0001f)
                {
                    prev[k] = t;
                    if (emit) fired.Add(new KeyValuePair<string, float>(k, t));
                }
            }
        }

        // --- 2) 실행 체인 ---
        var chains = new List<List<FlowStep>>();
        foreach (var fname in FlowFieldNames)
        {
            FieldInfo fi;
            if (!flowFields.TryGetValue(fname, out fi))
            {
                fi = typeof(Warudo.Core.Graphs.Graph).GetField(fname, BindingFlags.NonPublic | BindingFlags.Instance);
                flowFields[fname] = fi;
            }
            if (fi == null) continue;
            var flow = fi.GetValue(g);
            var s = CallPrivate(flow, "GetSerializedActiveConnections") as string ?? "";
            var ckey = g.Id + ":" + fname;
            string prevS;
            prevFlowChains.TryGetValue(ckey, out prevS);
            if (s.Length > 0 && s != prevS && emit)
            {
                var steps = ParseFlowChain(s);
                if (steps.Count > 0) chains.Add(steps);
            }
            prevFlowChains[ckey] = s;
        }

        // 체인 + 트리거 시각을 합쳐서, 같은 실행은 한 번만 보낸다
        var covered = new HashSet<string>();
        foreach (var steps in chains)
        {
            var start = steps[0].FromId + "|" + steps[0].FromPort;
            covered.Add(start);
            lastChainByStart[g.Id + "|" + start] = steps;
            EmitFlow(g, steps[0].FromId, steps[0].FromPort, steps);
        }
        fired.Sort((a, b) => a.Value.CompareTo(b.Value));
        foreach (var f in fired)
        {
            if (covered.Contains(f.Key)) continue;
            var sep = f.Key.IndexOf('|');
            // 같은 실행이 반복되면 Warudo의 체인 기록이 바뀌지 않으므로, 이 트리거의 마지막 체인을 재사용한다
            List<FlowStep> known;
            lastChainByStart.TryGetValue(g.Id + "|" + f.Key, out known);
            EmitFlow(g, f.Key.Substring(0, sep), f.Key.Substring(sep + 1), known);
        }
    }

    private static List<FlowStep> ParseFlowChain(string s)
    {
        var steps = new List<FlowStep>();
        // Warudo는 줄 구분을 실제 개행 또는 문자 그대로의 "\n"(두 글자)으로 저장한다
        foreach (var raw in s.Replace("\\n", "\n").Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            var arrow = line.IndexOf("->", StringComparison.Ordinal);
            if (arrow < 0) continue;
            var a = line.Substring(0, arrow);
            var b = line.Substring(arrow + 2);
            var ai = a.IndexOf("::", StringComparison.Ordinal);
            var bi = b.IndexOf("::", StringComparison.Ordinal);
            steps.Add(new FlowStep
            {
                FromId = ai >= 0 ? a.Substring(0, ai) : a,
                FromPort = ai >= 0 ? a.Substring(ai + 2) : null,
                ToId = bi >= 0 ? b.Substring(0, bi) : b,
                ToPort = bi >= 0 ? b.Substring(bi + 2) : null,
            });
        }
        return steps;
    }

    private static bool IsFlowPort(Warudo.Core.Graphs.Graph g, string nodeId, string port)
    {
        Guid gid;
        if (port == null || !Guid.TryParse(nodeId, out gid)) return false;
        var node = Safe(() => g.GetNode(gid), null);
        if (node == null) return false;
        var outs = Safe<object>(() => g.GetOutputFlowConnections(node), null) as IEnumerable;
        if (outs != null)
            foreach (var kv in outs)
                if (SafeString(() => GetMember(kv, "Key")) == port) return true;
        return false;
    }

    private static JObject NodeJson(Warudo.Core.Graphs.Graph g, string nodeId)
    {
        Warudo.Core.Graphs.Node node = null;
        Guid gid;
        if (Guid.TryParse(nodeId, out gid)) node = Safe(() => g.GetNode(gid), null);
        return new JObject
        {
            ["id"] = nodeId,
            ["name"] = node != null ? Safe(() => node.Name, null) : null,
            ["type"] = node != null ? node.GetType().Name : null,
            ["typeTitle"] = node != null ? EntityTypeTitle(node) : null,
        };
    }

    // 노드의 설정값(데이터 입력) 전체. 에셋 ID는 에셋 이름으로, 리소스 경로는 파일 이름도 같이 풀어준다.
    // 다른 노드에서 값이 연결된 입력은 connectedFrom 으로 표시 (이 경우 value 는 노드에 저장된 기본값).
    private static JObject NodeInputs(Warudo.Core.Graphs.Graph g, string nodeId, Dictionary<string, JObject> dataLinks)
    {
        var inputs = new JObject();
        Guid gid;
        if (!Guid.TryParse(nodeId, out gid)) return inputs;
        var node = Safe(() => g.GetNode(gid), null);
        if (node == null) return inputs;
        Dictionary<string, Warudo.Core.Serializations.SerializedDataInputPort> ser;
        try { ser = node.DataInputPortCollection.Serialize(); } catch (Exception) { return inputs; }
        if (ser == null) return inputs;
        var scene = Context.OpenedScene;
        foreach (var kv in ser)
        {
            var raw = kv.Value != null ? kv.Value.value : null;
            if (raw != null && raw.Length > 4000) raw = raw.Substring(0, 4000) + "...";
            JToken val = ParseValue(raw);

            var str = val.Type == JTokenType.String ? (string)val : null;
            Guid assetId;
            if (str != null && scene != null && Guid.TryParse(str, out assetId))
            {
                var a = Safe(() => scene.GetAsset(assetId), null);
                if (a != null) val = new JObject { ["id"] = str, ["name"] = a.Name, ["type"] = a.GetType().Name };
            }
            else if (str != null && System.Text.RegularExpressions.Regex.IsMatch(str, @"^[a-z][a-z0-9+\-.]*://\S+$"))
            {
                val = new JObject { ["value"] = str, ["name"] = FileStem(str) };
            }

            JObject link;
            if (dataLinks != null && dataLinks.TryGetValue(nodeId + "|" + kv.Key, out link))
                val = new JObject { ["connectedFrom"] = link, ["value"] = val };
            inputs[kv.Key] = val;
        }
        return inputs;
    }

    private void EmitFlow(Warudo.Core.Graphs.Graph g, string startNodeId, string startPort, List<FlowStep> steps)
    {
        var stepArr = new JArray();
        var executed = new JArray();
        var order = new List<string>();
        var seenNodes = new HashSet<string>();
        var dataLinks = new Dictionary<string, JObject>();
        Action<string> addNode = id =>
        {
            if (id != null && seenNodes.Add(id)) order.Add(id);
        };
        if (steps != null)
            foreach (var st in steps)
                if (!IsFlowPort(g, st.FromId, st.FromPort))
                    dataLinks[st.ToId + "|" + st.ToPort] = new JObject { ["node"] = NodeJson(g, st.FromId), ["port"] = st.FromPort };
        addNode(startNodeId);
        if (steps != null)
        {
            foreach (var st in steps)
            {
                stepArr.Add(new JObject
                {
                    ["kind"] = IsFlowPort(g, st.FromId, st.FromPort) ? "flow" : "data",
                    ["from"] = NodeJson(g, st.FromId),
                    ["fromPort"] = st.FromPort,
                    ["to"] = NodeJson(g, st.ToId),
                    ["toPort"] = st.ToPort,
                });
                addNode(st.FromId);
                addNode(st.ToId);
            }
        }
        foreach (var id in order)
        {
            var nj = NodeJson(g, id);
            nj["inputs"] = NodeInputs(g, id, dataLinks);
            executed.Add(nj);
        }
        Emit("blueprint_flow", new JObject
        {
            ["blueprint"] = new JObject { ["id"] = g.Id.ToString(), ["name"] = g.Name, ["enabled"] = g.Enabled },
            ["node"] = NodeJson(g, startNodeId),
            ["outputPort"] = startPort,
            ["executedNodes"] = executed,
            ["steps"] = stepArr,
        });
    }

    // 블루프린트의 "Send WebSocket Event" 노드에서 호출
    public static bool SendCustomEvent(string eventName, string data, Warudo.Core.Graphs.Node from)
    {
        var self = current;
        if (self == null || self.server == null || !self.server.IsListening) return false;
        var g = from != null ? Safe(() => from.Graph, null) : null;
        self.Emit("custom", new JObject
        {
            ["name"] = string.IsNullOrEmpty(eventName) ? "custom" : eventName,
            ["data"] = ParseValue(data),
            ["blueprint"] = g != null ? new JObject { ["id"] = g.Id.ToString(), ["name"] = g.Name } : (JToken)JValue.CreateNull(),
            ["nodeId"] = from != null ? from.Id.ToString() : null,
        });
        return true;
    }


    private void WatchProperties(Scene scene, bool emit)
    {
        foreach (var asset in scene.GetAssetList())
        {
            if (asset == null || asset == this) continue;
            Dictionary<string, string> now;
            try { now = SnapshotPorts(asset); } catch (Exception) { continue; }
            if (now == null) continue;

            Dictionary<string, string> prev;
            if (prevProps.TryGetValue(asset.Id, out prev) && emit)
            {
                foreach (var kv in now)
                {
                    string old;
                    if (!prev.TryGetValue(kv.Key, out old)) old = null;
                    if (old == kv.Value) continue;
                    // Source / SourceMeta 는 asset_source_changed / character_changed / environment_changed 에서 처리
                    if (kv.Key == "Source" || kv.Key == "SourceMeta") continue;
                    if (!IncludeTransformChanges && kv.Key == "Transform") continue;
                    var d = AssetInfo(asset);
                    d["key"] = kv.Key;
                    d["oldValue"] = ParseValue(old);
                    d["newValue"] = ParseValue(kv.Value);
                    Emit("asset_property_changed", d);
                }
            }
            prevProps[asset.Id] = now;
        }
    }

    private static Dictionary<string, string> SnapshotPorts(Asset asset)
    {
        var col = asset.DataInputPortCollection;
        if (col == null) return null;
        var ser = col.Serialize();
        var result = new Dictionary<string, string>();
        foreach (var kv in ser)
        {
            var v = kv.Value != null ? kv.Value.value : null;
            if (v != null && v.Length > 4000) v = v.Substring(0, 4000) + "...";
            result[kv.Key] = v;
        }
        return result;
    }

    private static JToken ParseValue(string s)
    {
        if (s == null) return JValue.CreateNull();
        var t = s.Trim();
        if (t.StartsWith("{") || t.StartsWith("[") || t.StartsWith("\""))
        {
            try { return JToken.Parse(t); } catch (Exception) { }
        }
        return s;
    }

    private static JObject AssetInfo(Asset a)
    {
        var src = SafeString(() => GetMember(a, "Source"));
        return new JObject
        {
            ["id"] = a.Id.ToString(),
            ["name"] = a.Name,
            ["type"] = a.GetType().Name,
            ["typeTitle"] = EntityTypeTitle(a),
            ["category"] = AssetCategory(a),
            ["active"] = a.Active,
            ["source"] = src,
            ["sourceName"] = FileStem(src),
        };
    }

    private static JObject GraphInfo(Warudo.Core.Graphs.Graph g)
    {
        var nodes = Safe(() => g.GetNodes(), null);
        var nodeArr = new JArray();
        if (nodes != null)
            foreach (var n in nodes.Values)
                if (n != null) nodeArr.Add(new JObject { ["id"] = n.Id.ToString(), ["name"] = Safe(() => n.Name, null), ["type"] = n.GetType().Name });
        return new JObject
        {
            ["id"] = g.Id.ToString(),
            ["name"] = g.Name,
            ["enabled"] = g.Enabled,
            ["nodeCount"] = nodeArr.Count,
            ["nodes"] = nodeArr,
        };
    }

    // [AssetType] / [NodeType] 어트리뷰트에서 제목·카테고리를 읽는다
    private static object TypeAttribute(object entity)
    {
        if (entity == null) return null;
        try
        {
            foreach (var a in entity.GetType().GetCustomAttributes(true))
            {
                var n = a.GetType().Name;
                if (n == "AssetTypeAttribute" || n == "NodeTypeAttribute") return a;
            }
        }
        catch (Exception) { }
        return null;
    }

    private static string EntityTypeTitle(object entity)
    {
        return SafeString(() => GetMember(TypeAttribute(entity), "Title"));
    }

    private static string AssetCategory(object entity)
    {
        return SafeString(() => GetMember(TypeAttribute(entity), "Category"));
    }

    // ---------------- 외부 명령 (클라이언트 -> Warudo) ----------------
    // 모든 명령은 {"type": "...", "id": (선택, 응답에 그대로 돌려줌), ...} 형식.
    // 응답: {"type":"result","id":...,"command":"...","ok":true,"data":...} 또는 {"ok":false,"error":"..."}
    // get_state 는 예외로 {"type":"state", "id":..., "data": 현재 상태} 로 응답.
    private readonly Warudo.Plugins.Core.Nodes.AnimationClipCache clipCache = new Warudo.Plugins.Core.Nodes.AnimationClipCache();

    // 다음 프레임 이후에 끝나는 명령(예: 모션 로딩 후 춤 재생). true 를 돌려주면 완료되어 목록에서 빠진다.
    private readonly List<Func<bool>> pendingTasks = new List<Func<bool>>();
    private EventBridgeSocketBehavior currentSession;
    private JObject currentResult;
    private bool currentDeferred;

    private void RunPendingTasks()
    {
        for (int i = pendingTasks.Count - 1; i >= 0; i--)
        {
            bool done;
            try { done = pendingTasks[i](); }
            catch (Exception e) { Debug.LogWarning("[WarudoEventBridge] pending task: " + e.Message); done = true; }
            if (done) pendingTasks.RemoveAt(i);
        }
    }

    // 명령 처리 중에 호출하면, 이 명령의 응답을 나중에 직접 보낸다는 뜻 (reply 콜백으로 응답)
    private Action<JToken, string> Defer()
    {
        currentDeferred = true;
        var session = currentSession;
        var result = currentResult;
        return (data, error) =>
        {
            if (error == null) { result["ok"] = true; result["data"] = data; }
            else { result["ok"] = false; result["error"] = error; }
            if (session != null) session.Reply(result.ToString(Formatting.None));
            else Emit("command_result", result); // 블루프린트에서 실행한 명령은 결과를 모두에게 알림
        };
    }

    // 블루프린트의 "Run Event Bridge Command" 노드에서 호출. 클라이언트가 보내는 명령과 같은 형식.
    // 결과는 노드 출력으로 돌려주고, 연결된 클라이언트에는 command_result 이벤트로 알린다.
    public static JObject RunLocalCommand(string json, Warudo.Core.Graphs.Node from)
    {
        var self = current;
        var result = new JObject { ["type"] = "command_result" };
        if (self == null) { result["ok"] = false; result["error"] = "Warudo Event Bridge 에셋이 씬에 없음"; return result; }

        JObject cmd;
        var text = (json ?? "").Trim();
        try { cmd = text.StartsWith("{") ? JObject.Parse(text) : new JObject { ["type"] = text }; }
        catch (Exception e) { result["ok"] = false; result["error"] = "invalid JSON: " + e.Message; self.Emit("command_result", result); return result; }

        var type = cmd.Value<string>("type") ?? "";
        result["command"] = type;
        result["request"] = cmd.DeepClone();
        var g = from != null ? Safe(() => from.Graph, null) : null;
        result["source"] = new JObject
        {
            ["blueprint"] = g != null ? g.Name : null,
            ["nodeId"] = from != null ? from.Id.ToString() : null,
        };

        // 클라이언트 명령(trigger 등) 처리 도중 블루프린트가 이 노드를 실행할 수 있으므로, 처리 중이던 상태를 보존한다
        var savedSession = self.currentSession; var savedResult = self.currentResult; var savedDeferred = self.currentDeferred;
        self.currentSession = null; self.currentResult = result; self.currentDeferred = false;
        try
        {
            var data = self.ExecuteCommand(type, cmd);
            if (self.currentDeferred) { result["pending"] = true; return result; } // 나중에 command_result 로 알림
            result["ok"] = true;
            result["data"] = data;
        }
        catch (Exception e)
        {
            var inner = e is TargetInvocationException && e.InnerException != null ? e.InnerException : e;
            result["ok"] = false;
            result["error"] = inner.Message;
        }
        finally
        {
            self.currentSession = savedSession; self.currentResult = savedResult; self.currentDeferred = savedDeferred;
        }
        self.Emit("command_result", result);
        return result;
    }

    private void ProcessCommands(JObject state)
    {
        RunPendingTasks();
        int budget = 32; // 한 프레임에 처리할 최대 명령 수
        KeyValuePair<EventBridgeSocketBehavior, JObject> item;
        while (budget-- > 0 && commandQueue.TryDequeue(out item))
        {
            var session = item.Key;
            var cmd = item.Value;
            var type = cmd.Value<string>("type") ?? "";

            if (type == "get_state" || type == "state")
            {
                var st = new JObject
                {
                    ["type"] = "state",
                    ["timestamp"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                    ["data"] = state.DeepClone(),
                };
                st["data"]["clients"] = ClientCount();
                if (cmd["id"] != null) st["id"] = cmd["id"];
                session.Reply(st.ToString(Formatting.None));
                continue;
            }

            var result = new JObject { ["type"] = "result", ["command"] = type };
            if (cmd["id"] != null) result["id"] = cmd["id"];
            currentSession = session; currentResult = result; currentDeferred = false;
            try
            {
                if (!AllowCommands && type != "list_resources" && type != "list_animations")
                    throw new InvalidOperationException("외부 명령이 꺼져 있음 (에셋 설정 '외부 명령 허용')");
                var data = ExecuteCommand(type, cmd);
                if (currentDeferred) continue; // 응답은 나중에
                result["data"] = data;
                result["ok"] = true;
            }
            catch (Exception e)
            {
                var inner = e is TargetInvocationException && e.InnerException != null ? e.InnerException : e;
                result["ok"] = false;
                result["error"] = inner.Message;
            }
            session.Reply(result.ToString(Formatting.None));
        }
    }

    private JToken ExecuteCommand(string type, JObject cmd)
    {
        switch (type)
        {
            case "trigger": return CmdTrigger(cmd);
            case "invoke_flow": return CmdInvokeFlow(cmd);
            case "play_animation": return CmdPlayAnimation(cmd);
            case "expression": return CmdExpression(cmd);
            case "dance": return CmdDance(cmd);
            case "set": return CmdSet(cmd);
            case "invoke_trigger": return CmdInvokeTrigger(cmd);
            case "list_animations": return ListResources("CharacterAnimation");
            case "list_resources": return ListResources(Required(cmd, "query"));
            default: throw new ArgumentException("unknown command: " + type);
        }
    }

    // {"type":"trigger","name":"my_trigger","data":...}
    // -> 블루프린트의 "On Event Bridge Message" 노드 중 메시지 이름이 같은 것(비어 있으면 전부)을 실행
    private JToken CmdTrigger(JObject cmd)
    {
        var name = cmd.Value<string>("name") ?? "";
        var data = cmd["data"];
        var dataStr = data == null ? "" : data.Type == JTokenType.String ? (string)data : data.ToString(Formatting.None);
        var fired = new JArray();
        foreach (var g in Context.OpenedScene.GetGraphList())
        {
            if (!g.Enabled) continue;
            foreach (var n in g.GetNodes().Values)
            {
                var node = n as OnEventBridgeMessageNode;
                if (node == null) continue;
                if (!string.IsNullOrEmpty(node.MessageName) && node.MessageName != name) continue;
                node.Fire(name, dataStr);
                fired.Add(new JObject { ["blueprint"] = g.Name, ["nodeId"] = node.Id.ToString() });
            }
        }
        return new JObject { ["name"] = name, ["fired"] = fired.Count, ["nodes"] = fired };
    }

    // {"type":"invoke_flow","blueprint":"이름 또는 id","node":"노드 id 또는 타입/이름","port":"Exit"}
    // -> 기존 블루프린트의 아무 노드 출력 포트를 직접 실행 (그 뒤에 연결된 노드들이 실행됨)
    private JToken CmdInvokeFlow(JObject cmd)
    {
        var bp = Required(cmd, "blueprint");
        var nodeKey = Required(cmd, "node");
        var port = cmd.Value<string>("port") ?? "Exit";
        Warudo.Core.Graphs.Graph graph = null;
        foreach (var g in Context.OpenedScene.GetGraphList())
            if (g.Id.ToString() == bp || string.Equals(g.Name, bp, StringComparison.OrdinalIgnoreCase)) { graph = g; break; }
        if (graph == null) throw new ArgumentException("블루프린트를 찾을 수 없음: " + bp);

        Warudo.Core.Graphs.Node target = null;
        foreach (var n in graph.GetNodes().Values)
        {
            if (n.Id.ToString() == nodeKey || string.Equals(n.GetType().Name, nodeKey, StringComparison.OrdinalIgnoreCase)
                || string.Equals(Safe(() => n.Name, null), nodeKey, StringComparison.OrdinalIgnoreCase))
            { target = n; break; }
        }
        if (target == null) throw new ArgumentException("노드를 찾을 수 없음: " + nodeKey);
        graph.InvokeFlow(target, port, false);
        return new JObject { ["blueprint"] = graph.Name, ["node"] = NodeJson(graph, target.Id.ToString()), ["port"] = port };
    }

    // {"type":"play_animation","character":"Character 1","animation":"AGIA_Idle_cat_01","mode":"idle"|"oneshot","weight":1,"speed":1}
    private JToken CmdPlayAnimation(JObject cmd)
    {
        var character = FindAsset<CharacterAsset>(cmd.Value<string>("character"));
        var uri = ResolveResourceUri("CharacterAnimation", Required(cmd, "animation"));
        var mode = (cmd.Value<string>("mode") ?? "oneshot").ToLowerInvariant();
        var info = new JObject { ["character"] = character.Name, ["animation"] = FileStem(uri), ["uri"] = uri, ["mode"] = mode };

        if (mode == "idle")
        {
            // 편집기에서 캐릭터의 기본 대기 애니메이션을 바꾸는 것과 같다 (씬에 저장됨).
            // 설정값이 이미 같으면(블루프린트 등으로 다른 대기 애니메이션이 재생 중인 경우) Warudo 의 대기 애니메이션
            // 재시작 함수(StartAnimation)를 직접 호출해 다시 적용한다. (빈 값으로 바꿨다 되돌리면 Warudo 가 빈 URI 오류를 낸다)
            if (character.DefaultIdleAnimation == uri)
            {
                var m = typeof(CharacterAsset).GetMethod("StartAnimation", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance, null, new[] { typeof(bool) }, null);
                if (m != null) m.Invoke(character, new object[] { false });
                info["reapplied"] = true;
            }
            else character.SetDataInput("DefaultIdleAnimation", uri, true);
            return info;
        }
        if (mode != "oneshot") throw new ArgumentException("mode 는 idle 또는 oneshot");

        var clip = clipCache.Get(uri);
        if (clip == null) throw new ArgumentException("애니메이션을 불러올 수 없음: " + uri);
        var weight = cmd["weight"] != null ? cmd.Value<float>("weight") : 1f;
        var speed = cmd["speed"] != null ? cmd.Value<float>("speed") : 1f;
        var charName = character.Name;
        var animName = FileStem(uri);
        var key = charName + "|" + animName;
        runningOneShots[key] = new RunningOneShot { Character = charName, Animation = animName, Uri = uri, Started = UnityEngine.Time.realtimeSinceStartup };
        character.PlayOneShotAnimation(clip, null, weight, speed, false, () =>
        {
            if (!runningOneShots.Remove(key)) return; // 이미 끊김으로 보고함
            Emit("animation_ended", new JObject { ["character"] = charName, ["animation"] = animName, ["uri"] = uri, ["interrupted"] = false });
        });
        info["length"] = Round(clip.length);
        return info;
    }

    // {"type":"expression","character":"Character 1","name":"Joy","action":"enter"|"exit"|"exit_all"}
    private JToken CmdExpression(JObject cmd)
    {
        var character = FindAsset<CharacterAsset>(cmd.Value<string>("character"));
        var action = (cmd.Value<string>("action") ?? "enter").ToLowerInvariant();
        if (action == "exit_all") { character.ExitAllExpressions(true); return new JObject { ["character"] = character.Name, ["action"] = action }; }
        var name = Required(cmd, "name");
        if (!character.HasExpression(name))
            throw new ArgumentException("표정을 찾을 수 없음: " + name + " (가능: " + string.Join(", ", new List<string>(character.ExpressionNames).ToArray()) + ")");
        if (action == "enter") character.EnterExpression(name, cmd.Value<bool?>("transient") ?? false);
        else if (action == "exit") character.ExitExpression(name);
        else throw new ArgumentException("action 은 enter / exit / exit_all");
        return new JObject { ["character"] = character.Name, ["name"] = name, ["action"] = action };
    }

    // {"type":"dance","action":"play"|"pause"|"stop"|"seek","player":"MMD Player","motion":"TestDance","time":3.5}
    private JToken CmdDance(JObject cmd)
    {
        var player = FindAsset<MMDPlayerAsset>(cmd.Value<string>("player"));
        var action = (cmd.Value<string>("action") ?? "play").ToLowerInvariant();
        if (action != "play" && action != "pause" && action != "stop" && action != "seek" && action != "load")
            throw new ArgumentException("action 은 play / pause / stop / seek / load");
        var time = cmd.Value<float?>("time") ?? 0f;

        // enable: 재생 전에 MMD Player 를 켠다. release: 정지 후 MMD Player 를 꺼서 캐릭터를 놓아준다.
        // (켜진 MMD Player 는 재생 중이 아니어도 캐릭터 자세를 춤의 현재 프레임에 고정해서 다른 애니메이션이 안 보이게 함)
        if (cmd.Value<bool?>("enable") == true)
        {
            if (!player.Enabled) player.SetDataInput("Enabled", true, true);
            autoReleasePlayers.Add(player.Id);
        }
        var release = cmd.Value<bool?>("release") == true;

        var motion = cmd.Value<string>("motion");
        bool changed = false;
        object oldReader = Safe<object>(() => player.UnityVMDPlayer != null ? player.UnityVMDPlayer.VMDReader : null, null);
        if (!string.IsNullOrEmpty(motion))
        {
            var uri = ResolveResourceUri("MMD.Motion", motion);
            if (player.MotionVMDSource != uri)
            {
                player.SetDataInput("MotionVMDSource", uri, true);
                changed = true;
            }
        }
        if (string.IsNullOrEmpty(player.MotionVMDSource))
            throw new ArgumentException(player.Name + " 에 모션(VMD)이 설정되지 않음 - motion 으로 지정하세요");

        Func<JToken> run = () =>
        {
            switch (action)
            {
                case "play": CallOrThrow(player, "Play"); break;
                case "pause": CallOrThrow(player, "Pause"); break;
                case "stop":
                    CallOrThrow(player, "Stop");
                    if (release) { player.SetDataInput("Enabled", false, true); autoReleasePlayers.Remove(player.Id); }
                    break;
                case "seek":
                    CallOrThrow(player, "Seek", time);
                    if (cmd.Value<bool?>("play") == true) CallOrThrow(player, "Play"); // 이동 후 바로 재생
                    break;
            }
            return new JObject
            {
                ["player"] = player.Name, ["action"] = action, ["danceName"] = FileStem(player.MotionVMDSource),
                ["duration"] = Round(GetTotalFrames(player) / (float)Math.Max(1, player.FPS)),
            };
        };

        if (!changed) return run();

        // 모션 파일은 비동기로 로딩된다. 새 모션이 준비되면 실행하고 그때 응답한다.
        var reply = Defer();
        var deadline = UnityEngine.Time.realtimeSinceStartup + 15f;
        pendingTasks.Add(() =>
        {
            var reader = Safe<object>(() => player.UnityVMDPlayer != null ? player.UnityVMDPlayer.VMDReader : null, null);
            if (reader != null && !ReferenceEquals(reader, oldReader) && GetTotalFrames(player) > 0)
            {
                try { reply(action == "load" ? new JObject { ["player"] = player.Name, ["action"] = "load", ["danceName"] = FileStem(player.MotionVMDSource) } : run(), null); }
                catch (Exception e) { reply(null, (e is TargetInvocationException && e.InnerException != null ? e.InnerException : e).Message); }
                return true;
            }
            if (UnityEngine.Time.realtimeSinceStartup > deadline)
            {
                reply(null, "모션 로딩 시간 초과: " + player.MotionVMDSource);
                return true;
            }
            return false;
        });
        return null;
    }

    // {"type":"set","asset":"Environment","key":"Source","value":"Ruins"}
    // -> 아무 에셋의 설정값 변경 (편집기에서 값을 바꾸는 것과 같음). 리소스 이름은 자동으로 URI로 변환 시도.
    private JToken CmdSet(JObject cmd)
    {
        var assetName = Required(cmd, "asset");
        var key = Required(cmd, "key");
        var asset = FindAsset<Asset>(assetName);
        var field = asset.GetType().GetField(key, BindingFlags.Public | BindingFlags.Instance);
        if (field == null) throw new ArgumentException(asset.Name + " 에 '" + key + "' 설정이 없음");
        var token = cmd["value"];
        object value;
        if (typeof(Asset).IsAssignableFrom(field.FieldType))
            value = token == null || token.Type == JTokenType.Null ? null : FindAssetOfType(field.FieldType, (string)token);
        else if (field.FieldType == typeof(string) && token != null && token.Type == JTokenType.String)
            value = ResolveStringValue(field, (string)token);
        else
            value = token == null ? null : token.ToObject(field.FieldType);
        asset.SetDataInput(key, value, true);
        return new JObject { ["asset"] = asset.Name, ["key"] = key, ["value"] = ToJ(value) };
    }

    // {"type":"invoke_trigger","asset":"Character 1","trigger":"ImportVRMExpressions"}  (편집기의 버튼 누르기)
    private JToken CmdInvokeTrigger(JObject cmd)
    {
        var assetName = Required(cmd, "asset");
        var trigger = Required(cmd, "trigger");
        var asset = FindAsset<Asset>(assetName);
        asset.InvokeTrigger(trigger);
        return new JObject { ["asset"] = asset.Name, ["trigger"] = trigger };
    }

    // {"type":"list_resources","query":"CharacterAnimation"|"Environment"|"MMD.Motion"|...}
    private static JToken ListResources(string query)
    {
        var arr = new JArray();
        var results = Context.ResourceManager.ProvideResources(query);
        if (results == null) return arr;
        foreach (var r in results)
        {
            if (r == null || r.resources == null) continue;
            foreach (var res in r.resources)
            {
                var uri = SafeString(() => GetMember(res, "uri"));
                arr.Add(new JObject
                {
                    ["label"] = SafeString(() => GetMember(res, "label")),
                    ["category"] = SafeString(() => GetMember(res, "category")),
                    ["name"] = FileStem(uri),
                    ["uri"] = uri,
                    ["provider"] = r.providerName,
                });
            }
        }
        return arr;
    }

    // 이름/라벨/파일이름/URI 중 무엇을 줘도 리소스 URI로 바꿔준다
    private static string ResolveResourceUri(string query, string nameOrUri)
    {
        if (nameOrUri.Contains("://")) return nameOrUri;
        string partial = null;
        foreach (JObject r in (JArray)ListResources(query))
        {
            var label = r.Value<string>("label");
            var name = r.Value<string>("name");
            var uri = r.Value<string>("uri");
            if (string.Equals(label, nameOrUri, StringComparison.OrdinalIgnoreCase) || string.Equals(name, nameOrUri, StringComparison.OrdinalIgnoreCase))
                return uri;
            if (partial == null && name != null && name.IndexOf(nameOrUri, StringComparison.OrdinalIgnoreCase) >= 0) partial = uri;
        }
        if (partial != null) return partial;
        throw new ArgumentException("'" + nameOrUri + "' 리소스를 찾을 수 없음 (list_resources query=" + query + " 로 목록 확인)");
    }

    private static string ResolveStringValue(FieldInfo field, string value)
    {
        if (value.Contains("://") || value.Length == 0) return value;
        foreach (var a in field.GetCustomAttributes(true))
        {
            if (a.GetType().Name != "AutoCompleteResourceAttribute") continue;
            var q = SafeString(() => GetMember(a, "Type") ?? GetMember(a, "Query") ?? GetMember(a, "ResourceType"));
            if (string.IsNullOrEmpty(q)) continue;
            try { return ResolveResourceUri(q, value); } catch (Exception) { }
        }
        return value;
    }

    private static T FindAsset<T>(string nameOrId) where T : Asset
    {
        return (T)FindAssetOfType(typeof(T), nameOrId);
    }

    private static Asset FindAssetOfType(System.Type type, string nameOrId)
    {
        Asset first = null;
        foreach (var a in Context.OpenedScene.GetAssetList())
        {
            if (a == null || !type.IsInstanceOfType(a)) continue;
            if (string.IsNullOrEmpty(nameOrId)) return a; // 이름을 안 주면 그 종류의 첫 번째 에셋
            if (a.Id.ToString() == nameOrId || string.Equals(a.Name, nameOrId, StringComparison.OrdinalIgnoreCase)) return a;
            if (first == null && a.Name.IndexOf(nameOrId, StringComparison.OrdinalIgnoreCase) >= 0) first = a;
        }
        if (first != null) return first;
        throw new ArgumentException(type.Name + " '" + nameOrId + "' 을(를) 찾을 수 없음");
    }

    private static void CallOrThrow(object obj, string method, params object[] args)
    {
        var m = obj.GetType().GetMethod(method, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
        if (m == null) throw new MissingMethodException(obj.GetType().Name, method);
        m.Invoke(obj, args);
    }

    private static string Required(JObject cmd, string key)
    {
        var v = cmd.Value<string>(key);
        if (string.IsNullOrEmpty(v)) throw new ArgumentException("'" + key + "' 가 필요함");
        return v;
    }

    // ---------------- WebSocket 세션 ----------------
    public class EventBridgeSocketBehavior : WebSocketBehavior
    {
        protected override void OnOpen()
        {
            var snap = lastStateJson;
            var hello = new JObject
            {
                ["type"] = "hello",
                ["timestamp"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                ["data"] = new JObject
                {
                    ["server"] = "Warudo Event Bridge",
                    ["version"] = 2,
                    ["state"] = snap != null ? (JToken)JObject.Parse(snap) : JValue.CreateNull(),
                }
            };
            Send(hello.ToString(Formatting.None));
        }

        public void Reply(string json)
        {
            try { Send(json); } catch (Exception) { }
        }

        protected override void OnMessage(MessageEventArgs e)
        {
            var text = e.Data != null ? e.Data.Trim() : "";
            JObject cmd;
            if (text.StartsWith("{"))
            {
                try { cmd = JObject.Parse(text); }
                catch (Exception ex)
                {
                    Reply(new JObject { ["type"] = "error", ["data"] = "invalid JSON: " + ex.Message }.ToString(Formatting.None));
                    return;
                }
            }
            else cmd = new JObject { ["type"] = text };

            // ping 은 바로 응답, 나머지는 Unity 메인 스레드(OnUpdate)에서 처리
            if (cmd.Value<string>("type") == "ping")
            {
                var pong = new JObject { ["type"] = "pong", ["timestamp"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() };
                if (cmd["id"] != null) pong["id"] = cmd["id"];
                Reply(pong.ToString(Formatting.None));
                return;
            }
            commandQueue.Enqueue(new KeyValuePair<EventBridgeSocketBehavior, JObject>(this, cmd));
        }
    }

    // ---------------- 유틸 ----------------
    private static object GetMember(object obj, string name)
    {
        if (obj == null) return null;
        try
        {
            var t = obj.GetType();
            const BindingFlags f = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
            var prop = t.GetProperty(name, f);
            if (prop != null && prop.GetIndexParameters().Length == 0) return prop.GetValue(obj, null);
            var field = t.GetField(name, f);
            if (field != null) return field.GetValue(obj);
        }
        catch (Exception) { }
        return null;
    }

    private static object CallPrivate(object obj, string name, params object[] args)
    {
        if (obj == null) return null;
        try
        {
            var m = obj.GetType().GetMethod(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            return m != null ? m.Invoke(obj, args) : null;
        }
        catch (Exception) { return null; }
    }

    private static T Safe<T>(Func<T> f, T fallback)
    {
        try { return f(); } catch (Exception) { return fallback; }
    }

    private static string SafeString(Func<object> f)
    {
        try { var v = f(); return v != null ? v.ToString() : null; } catch (Exception) { return null; }
    }

    private static JToken ToJ(object v)
    {
        if (v == null) return JValue.CreateNull();
        if (v is float) return Round((float)v);
        if (v is double) return Math.Round((double)v, 3);
        if (v is bool || v is int || v is long || v is string) return JToken.FromObject(v);
        if (v is UnityEngine.Object) return ((UnityEngine.Object)v).name;
        return v.ToString();
    }

    private static float ToFloat(object v)
    {
        try { return v != null ? Convert.ToSingle(v) : 0f; } catch (Exception) { return 0f; }
    }

    private static float Round(float v) { return (float)Math.Round(v, 3); }

    private static string FileStem(string source)
    {
        if (string.IsNullOrEmpty(source)) return null;
        var s = source.Replace('\\', '/');
        var slash = s.LastIndexOf('/');
        if (slash >= 0) s = s.Substring(slash + 1);
        var dot = s.LastIndexOf('.');
        if (dot > 0) s = s.Substring(0, dot);
        return Uri.UnescapeDataString(s);
    }
}

// ---------------- 블루프린트 노드: WebSocket으로 커스텀 이벤트 보내기 ----------------
[NodeType(Id = "5d1f9c3e-2a47-4e8b-b6c1-7f0a9e3d2b18", Title = "Send WebSocket Event", Category = "Event Bridge")]
public class SendEventBridgeEventNode : Warudo.Core.Graphs.Node
{
    [DataInput]
    [Label("이벤트 이름")]
    public string EventName = "custom";

    [DataInput]
    [Label("데이터 (문자열 또는 JSON)")]
    public string Data = "";

    [FlowInput]
    public Warudo.Core.Graphs.Continuation Enter()
    {
        WarudoEventBridgeAsset.SendCustomEvent(EventName, Data, this);
        return Exit;
    }

    [FlowOutput]
    public Warudo.Core.Graphs.Continuation Exit;
}

// ---------------- 블루프린트 노드: WebSocket 메시지로 블루프린트 실행 ----------------
// 클라이언트가 {"type":"trigger","name":"<메시지 이름>","data":...} 를 보내면 실행된다.
[NodeType(Id = "b3e8a1d4-6c2f-4f7a-9e15-2d4c8b7a6f30", Title = "On Event Bridge Message", Category = "Event Bridge")]
public class OnEventBridgeMessageNode : Warudo.Core.Graphs.Node
{
    [DataInput]
    [Label("메시지 이름")]
    [Description("비워두면 모든 trigger 메시지에 실행")]
    public string MessageName = "my_trigger";

    [DataOutput]
    [Label("받은 이름")]
    public string ReceivedName() { return receivedName; }

    [DataOutput]
    [Label("데이터")]
    public string Data() { return receivedData; }

    [FlowOutput]
    public Warudo.Core.Graphs.Continuation Exit;

    private string receivedName = "";
    private string receivedData = "";

    public void Fire(string name, string data)
    {
        receivedName = name ?? "";
        receivedData = data ?? "";
        InvokeFlow(nameof(Exit), false);
    }
}

// ---------------- 블루프린트 노드: Event Bridge 명령 실행 ----------------
// 클라이언트가 보내는 명령(play_animation, dance, trigger, set ...)을 블루프린트에서 바로 실행한다.
// 예: 단축키 -> Run Event Bridge Command {"type":"dance","action":"play"}
[NodeType(Id = "c9d2e4f6-1a3b-4c5d-8e7f-0a1b2c3d4e5f", Title = "Run Event Bridge Command", Category = "Event Bridge")]
public class RunEventBridgeCommandNode : Warudo.Core.Graphs.Node
{
    [DataInput]
    [Label("명령 (JSON)")]
    [Description("예: {\"type\":\"play_animation\",\"animation\":\"AGIA_Other_wave_hands_01\"}")]
    public string Command = "{\"type\":\"play_animation\",\"animation\":\"AGIA_Other_wave_hands_01\"}";

    [DataOutput]
    [Label("성공")]
    public bool Ok() { return lastOk; }

    [DataOutput]
    [Label("오류")]
    public string Error() { return lastError; }

    [DataOutput]
    [Label("결과 (JSON)")]
    public string Result() { return lastResult; }

    [FlowInput]
    public Warudo.Core.Graphs.Continuation Enter()
    {
        var r = WarudoEventBridgeAsset.RunLocalCommand(Command, this);
        lastOk = r.Value<bool?>("ok") ?? r.Value<bool?>("pending") ?? false;
        lastError = r.Value<string>("error") ?? "";
        lastResult = r["data"] != null ? r["data"].ToString(Newtonsoft.Json.Formatting.None) : "";
        return lastOk ? Exit : OnError;
    }

    [FlowOutput]
    public Warudo.Core.Graphs.Continuation Exit;

    [FlowOutput]
    [Label("실패 시")]
    public Warudo.Core.Graphs.Continuation OnError;

    private bool lastOk;
    private string lastError = "";
    private string lastResult = "";
}
