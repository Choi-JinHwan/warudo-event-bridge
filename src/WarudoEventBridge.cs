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
    private static WarudoEventBridgeAsset current;

    private long seq;
    private float stateTimer;
    private readonly Dictionary<Guid, PlayerSnapshot> prevPlayers = new Dictionary<Guid, PlayerSnapshot>();
    private readonly Dictionary<Guid, string> prevCharacterAnims = new Dictionary<Guid, string>();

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
                bool resumed = prev.Motion == now.Motion && prev.Time > 0.05f && Math.Abs(now.Time - prev.Time) < 0.5f;
                Emit(resumed ? "dance_resumed" : "dance_started", pj);
            }
            else if (prev.Playing && !now.Playing)
            {
                string type;
                if (prev.Duration > 0 && prev.Time >= prev.Duration - 0.25f) type = "dance_finished";
                else if (now.Time <= 0.05f) type = "dance_stopped";
                else type = "dance_paused";
                Emit(type, pj);
            }
            else if (prev.Playing && now.Playing)
            {
                float dt = now.Time - prev.Time;
                if (dt < -0.5f)
                    Emit(prev.Duration > 0 && prev.Time >= prev.Duration - 1f && now.Time < 1f ? "dance_looped" : "dance_seeked", pj);
                else if (dt > 2f)
                    Emit("dance_seeked", pj);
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
            prevAssets.Clear(); prevProps.Clear(); prevGraphs.Clear(); prevFlowTimes.Clear(); prevFlowChains.Clear();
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
            covered.Add(steps[0].FromId + "|" + steps[0].FromPort);
            EmitFlow(g, steps[0].FromId, steps[0].FromPort, steps);
        }
        fired.Sort((a, b) => a.Value.CompareTo(b.Value));
        foreach (var f in fired)
        {
            if (covered.Contains(f.Key)) continue;
            var sep = f.Key.IndexOf('|');
            EmitFlow(g, f.Key.Substring(0, sep), f.Key.Substring(sep + 1), null);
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

        protected override void OnMessage(MessageEventArgs e)
        {
            string type = null;
            var text = e.Data != null ? e.Data.Trim() : "";
            if (text.StartsWith("{"))
            {
                try { type = JObject.Parse(text).Value<string>("type"); } catch (Exception) { }
            }
            else type = text;

            switch (type)
            {
                case "get_state":
                case "state":
                    var snap = lastStateJson;
                    if (snap != null)
                        Send(new JObject
                        {
                            ["type"] = "state",
                            ["timestamp"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                            ["data"] = JObject.Parse(snap)
                        }.ToString(Formatting.None));
                    else stateRequested = true;
                    break;
                case "ping":
                    Send(new JObject { ["type"] = "pong", ["timestamp"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() }.ToString(Formatting.None));
                    break;
                default:
                    Send(new JObject { ["type"] = "error", ["data"] = "unknown command: " + type }.ToString(Formatting.None));
                    break;
            }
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
