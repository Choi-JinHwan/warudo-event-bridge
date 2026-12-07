// Event Bridge Test Kit - Warudo Playground script (선택 설치)
// Warudo Event Bridge 를 여러 경우로 테스트하기 위한 블루프린트·에셋을 버튼 하나로 만들고 지운다.
// WarudoEventBridge.cs 와 같은 Playground 폴더에 넣고, 씬에 "Event Bridge Test Kit" 에셋을 추가한 뒤
// "테스트 세트 만들기" 버튼을 누른다. 만든 것은 모두 이름이 "[EB Test]" 로 시작하고 "Event Bridge Test" 그룹에 들어간다.
//
// 만드는 블루프린트 (클라이언트가 보내는 명령 -> 블루프린트가 돌려보내는 custom 이벤트):
//   Legacy      : 19190 {"action":"ewb_test"}          -> custom ewb_test {"hello":"warudo","n":1}
//                 trigger ewb_trigger (data)           -> custom ewb_trigger (같은 data)      (tests/ 의 자동 테스트용)
//   Echo        : trigger eb_echo (data)               -> custom eb_echo (같은 data)
//   WS Action   : 19190 {"action":"eb_ws","data":"x"}  -> custom eb_ws "x"
//   Wave        : trigger eb_wave                      -> 손 흔들기 원샷 -> 끝나면 custom eb_wave_done
//   Idle        : trigger eb_idle (data=애니메이션 URI) -> 대기 애니메이션 변경 -> 전환 끝나면 custom eb_idle_done
//   Branch      : trigger eb_branch (data="yes"/그 외)   -> custom eb_branch_true / eb_branch_false
//   Delay       : trigger eb_delay                     -> 1초 뒤 custom eb_delay_done
//   Expression  : trigger eb_expr (data=표정 이름)       -> 표정 토글 -> custom eb_expr_done
//   Toast       : trigger eb_toast (data=문구)           -> Warudo 화면에 토스트 -> custom eb_toast_done
//   Hotkey      : Ctrl+Alt+F9 키                      -> custom eb_hotkey
//   Fanout      : trigger eb_multi                     -> 노드 2개가 동시에: custom eb_multi_a, eb_multi_b
//   Disabled    : trigger eb_disabled                  -> (블루프린트가 꺼져 있어 아무 일도 없음, fired=0)
// 에셋: [EB Test] MMD Player (캐릭터 1 + 10초짜리 테스트 춤 EBTestDance.vmd)

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;
using Warudo.Core;
using Warudo.Core.Attributes;
using Warudo.Core.Data;
using Warudo.Core.Graphs;
using Warudo.Core.Scenes;
using Warudo.Plugins.Core.Assets.Character;
using Warudo.Plugins.Core.Nodes;
using Warudo.Plugins.Core.Nodes.External;
using Warudo.Plugins.MMD.Assets;

[AssetType(Id = "e7c41f20-5b8d-4a3e-9c6f-1d2a3b4c5d6e", Title = "Event Bridge Test Kit", Category = "Integrations", Singleton = true)]
public class EventBridgeTestKitAsset : Asset
{
    public const string Prefix = "[EB Test] ";
    public const string Group = "Event Bridge Test";
    public const string KeyGroup = "Event Bridge Test Keys";
    public const string DanceFile = "EBTestDance.vmd";

    [Markdown]
    public string Status = "\"테스트 세트 만들기\"를 누르면 테스트용 블루프린트 12개, 단축키 블루프린트 14개, MMD Player 를 만듭니다.";

    [Markdown]
    public string Keys = @"**단축키 (Warudo 실행 중 어디서나)** · 숫자 키는 기존 블루프린트(Expression Key Bindings)와 겹쳐서 F키 사용

| 키 | 동작 |
|---|---|
| Ctrl+Shift+F1 | 애니: 손 흔들기 (원샷) |
| Ctrl+Shift+F2 | 애니: 인사 (원샷) |
| Ctrl+Shift+F3 | 대기: 고양이 |
| Ctrl+Shift+F4 | 대기: 화남 |
| Ctrl+Shift+F5 | 대기: 원래대로 |
| Ctrl+Shift+F6 | 표정 토글 |
| Ctrl+Shift+F7 | MMD 재생 |
| Ctrl+Shift+F8 | MMD 일시정지 |
| Ctrl+Shift+F9 | MMD 정지 |
| Ctrl+Shift+F10 | MMD 끝 근처(8.5초)부터 재생 → 끝나면 자동 해제 |
| Ctrl+Shift+F11 | 트리거: Branch yes |
| Ctrl+Shift+F12 | 트리거: Echo |
| Ctrl+Alt+F11 | 트리거: Toast |
| Ctrl+Alt+F12 | 트리거: Delay 1s |
| Ctrl+Alt+F9 | custom eb_hotkey |";

    [DataInput]
    [Label("테스트 캐릭터")]
    [Description("비우면 씬의 첫 번째 캐릭터")]
    public CharacterAsset Character;

    [Trigger]
    [Label("테스트 세트 만들기 (기존 것은 지우고 새로)")]
    public void CreateTrigger() { RunSafe(Create); }

    [Trigger]
    [Label("테스트 세트 지우기")]
    public void RemoveTrigger() { RunSafe(() => SetStatus("삭제됨: " + Remove())); }

    protected override void OnCreate()
    {
        base.OnCreate();
        SetActive(true);
    }

    private void RunSafe(Action a)
    {
        try { a(); }
        catch (Exception e)
        {
            SetStatus("❌ 오류: " + e.Message);
            Debug.LogError("[EventBridgeTestKit] " + e);
        }
    }

    private void SetStatus(string s)
    {
        Status = s;
        try { BroadcastDataInput(nameof(Status)); } catch (Exception) { }
    }

    // ---------------- 삭제 ----------------
    private string Remove()
    {
        var scene = Context.OpenedScene;
        int graphs = 0, assets = 0;
        foreach (var g in new List<Graph>(scene.GetGraphList()))
            if (g.Name != null && g.Name.StartsWith(Prefix)) { scene.RemoveGraph(g.Id); graphs++; }
        foreach (var a in new List<Asset>(scene.GetAssetList()))
            if (a != this && a.Name != null && a.Name.StartsWith(Prefix)) { scene.RemoveAsset(a.Id); assets++; }
        var file = Path.Combine(Application.streamingAssetsPath, "MMD", DanceFile);
        var fileRemoved = false;
        if (File.Exists(file)) { File.Delete(file); fileRemoved = true; }
        return "블루프린트 " + graphs + "개, 에셋 " + assets + "개" + (fileRemoved ? ", " + DanceFile : "");
    }

    // ---------------- 생성 ----------------
    private void Create()
    {
        Remove();
        var scene = Context.OpenedScene;
        var ch = Character;
        if (ch == null)
            foreach (var a in scene.GetAssetList())
                if (a is CharacterAsset) { ch = (CharacterAsset)a; break; }
        if (ch == null) throw new InvalidOperationException("씬에 캐릭터가 없음");

        var made = new List<string>();
        var problems = new List<string>();

        // Legacy (tests/ 자동 테스트용)
        {
            var g = NewGraph("Legacy (ewb_test / ewb_trigger)");
            var ws = Add<OnWebSocketActionNode>(g, 0, 0, "Action", "ewb_test");
            var s1 = Send(g, 400, 0, "ewb_test", "{\"hello\":\"warudo\",\"n\":1}");
            Flow(g, ws, "Exit", s1, problems);
            var msg = Msg(g, 0, 300, "ewb_trigger");
            var s2 = Send(g, 400, 300, "ewb_trigger", "");
            Flow(g, msg, "Exit", s2, problems);
            Data(g, msg, "Data", s2, "Data", problems);
            made.Add(g.Name);
        }
        // Echo
        {
            var g = NewGraph("Echo");
            var msg = Msg(g, 0, 0, "eb_echo");
            var s = Send(g, 400, 0, "eb_echo", "");
            Flow(g, msg, "Exit", s, problems);
            Data(g, msg, "Data", s, "Data", problems);
            made.Add(g.Name);
        }
        // WS Action (Warudo 기본 19190 포트 -> 문자열 데이터)
        {
            var g = NewGraph("WS Action");
            var ws = Add<OnWebSocketActionNode>(g, 0, 0, "Action", "eb_ws", "DataType", "String");
            var s = Send(g, 400, 0, "eb_ws", "");
            Flow(g, ws, "Exit", s, problems);
            Data(g, ws, "StringData", s, "Data", problems);
            made.Add(g.Name);
        }
        // Wave: 원샷 애니메이션 -> 끝나면 알림
        {
            var g = NewGraph("Wave");
            var msg = Msg(g, 0, 0, "eb_wave");
            var play = Add<PlayOneShotCharacterAnimationNode>(g, 400, 0,
                "Character", ch,
                "Animation", "character-animation://resources/Animations/AGIA/03_Others/AGIA_Other_wave_hands_01");
            var s = Send(g, 800, 0, "eb_wave_done", "AGIA_Other_wave_hands_01");
            Flow(g, msg, "Exit", play, problems);
            Flow(g, play, "OnAnimationEnd", s, problems);
            made.Add(g.Name);
        }
        // Idle: 받은 데이터(애니메이션 URI)를 대기 애니메이션으로
        {
            var g = NewGraph("Idle (data = animation URI)");
            var msg = Msg(g, 0, 0, "eb_idle");
            var idle = Add<PlayCharacterIdleAnimationNode>(g, 400, 0, "Character", ch);
            var s = Send(g, 800, 0, "eb_idle_done", "");
            Flow(g, msg, "Exit", idle, problems);
            Data(g, msg, "Data", idle, "Animation", problems);
            Flow(g, idle, "OnTransitionEnd", s, problems);
            Data(g, msg, "Data", s, "Data", problems);
            made.Add(g.Name);
        }
        // Branch: data == "yes" ?
        {
            var g = NewGraph("Branch (data == yes)");
            var msg = Msg(g, 0, 0, "eb_branch");
            var eq = Add<StringEqualNode>(g, 0, 300, "B", "yes", "IgnoreCase", true, "TrimWhitespaces", true);
            var br = Add<IfBranchNode>(g, 400, 0);
            var t = Send(g, 800, 0, "eb_branch_true", "");
            var f = Send(g, 800, 300, "eb_branch_false", "");
            Data(g, msg, "Data", eq, "A", problems);
            Data(g, eq, "Result", br, "Condition", problems);
            Flow(g, msg, "Exit", br, problems);
            Flow(g, br, "IfTrue", t, problems);
            Flow(g, br, "IfFalse", f, problems);
            Data(g, msg, "Data", t, "Data", problems);
            Data(g, msg, "Data", f, "Data", problems);
            made.Add(g.Name);
        }
        // Delay: 1초 뒤
        {
            var g = NewGraph("Delay 1s");
            var msg = Msg(g, 0, 0, "eb_delay");
            var d = Add<DelayControlFlowNode>(g, 400, 0, "Delay", 1f);
            var s = Send(g, 800, 0, "eb_delay_done", "{\"delay\":1}");
            Flow(g, msg, "Exit", d, problems);
            Flow(g, d, "Exit", s, problems);
            made.Add(g.Name);
        }
        // Expression: 받은 이름의 표정 토글
        {
            var g = NewGraph("Expression (data = expression name)");
            var msg = Msg(g, 0, 0, "eb_expr");
            var ex = Add<ToggleCharacterExpressionNode>(g, 400, 0, "Character", ch, "Action", "Toggle");
            var s = Send(g, 800, 0, "eb_expr_done", "");
            Data(g, msg, "Data", ex, "Expression", problems);
            Flow(g, msg, "Exit", ex, problems);
            Flow(g, ex, "Exit", s, problems);
            Data(g, msg, "Data", s, "Data", problems);
            made.Add(g.Name);
        }
        // Toast: Warudo 화면에 알림
        {
            var g = NewGraph("Toast (data = caption)");
            var msg = Msg(g, 0, 0, "eb_toast");
            var t = Add<ShowToastNode>(g, 400, 0, "Header", "Event Bridge Test", "Severity", "Info");
            var s = Send(g, 800, 0, "eb_toast_done", "");
            Data(g, msg, "Data", t, "Caption", problems);
            Flow(g, msg, "Exit", t, problems);
            Flow(g, t, "Exit", s, problems);
            Data(g, msg, "Data", s, "Data", problems);
            made.Add(g.Name);
        }
        // Hotkey: Ctrl+Shift+F9
        {
            var g = NewGraph("Hotkey Ctrl+Alt+F9");
            var k = Add<OnKeystrokePressedNode>(g, 0, 0, "Keystroke", "F9", "RequireCtrl", true, "RequireAlt", true);
            var s = Send(g, 400, 0, "eb_hotkey", "ctrl+alt+F9");
            Flow(g, k, "Exit", s, problems);
            made.Add(g.Name);
        }
        // Fanout: 같은 이름을 받는 노드 2개
        {
            var g = NewGraph("Fanout (2 listeners)");
            var m1 = Msg(g, 0, 0, "eb_multi");
            var s1 = Send(g, 400, 0, "eb_multi_a", "");
            var m2 = Msg(g, 0, 300, "eb_multi");
            var s2 = Send(g, 400, 300, "eb_multi_b", "");
            Flow(g, m1, "Exit", s1, problems);
            Flow(g, m2, "Exit", s2, problems);
            made.Add(g.Name);
        }
        // Disabled: 꺼진 블루프린트는 실행되지 않아야 함
        {
            var g = NewGraph("Disabled");
            var msg = Msg(g, 0, 0, "eb_disabled");
            var s = Send(g, 400, 0, "eb_disabled", "should not fire");
            Flow(g, msg, "Exit", s, problems);
            g.Enabled = false;
            made.Add(g.Name);
        }

        // Command Error: Run Event Bridge Command 실패 경로
        {
            var g = NewGraph("Command Error (OnError path)");
            var msg = Msg(g, 0, 0, "eb_cmd_error");
            var run = Add<RunEventBridgeCommandNode>(g, 400, 0, "Command", "{\"type\":\"dance\",\"player\":\"___no_player___\",\"action\":\"play\"}");
            var ok = Send(g, 800, 0, "eb_cmd_ok", "unexpected");
            var fail = Send(g, 800, 300, "eb_cmd_failed", "");
            Flow(g, msg, "Exit", run, problems);
            Flow(g, run, "Exit", ok, problems);
            Flow(g, run, "OnError", fail, problems);
            Data(g, run, "Error", fail, "Data", problems);
            made.Add(g.Name);
        }

        // 단축키 (Ctrl+Shift+...): 일반 애니메이션 -> 대기 애니메이션 -> 표정 -> MMD 춤 -> 블루프린트 트리거
        var originalIdle = string.IsNullOrEmpty(ch.DefaultIdleAnimation)
            ? "character-animation://resources/Animations/AGIA/01_Idles/AGIA_Idle_generic_01" : ch.DefaultIdleAnimation;
        const string MMD = "[EB Test] MMD Player";
        var keyList = new List<object[]>
        {
            new object[] { "F1", "애니: 손 흔들기 (원샷)", "{\"type\":\"play_animation\",\"animation\":\"AGIA_Other_wave_hands_01\",\"mode\":\"oneshot\"}" },
            new object[] { "F2", "애니: 인사 (원샷)", "{\"type\":\"play_animation\",\"animation\":\"KA_Idle44_GreetingBow\",\"mode\":\"oneshot\"}" },
            new object[] { "F3", "대기: 고양이", "{\"type\":\"play_animation\",\"animation\":\"AGIA_Idle_cat_01\",\"mode\":\"idle\"}" },
            new object[] { "F4", "대기: 화남", "{\"type\":\"play_animation\",\"animation\":\"AGIA_Idle_angry_01_hands_on_waist\",\"mode\":\"idle\"}" },
            new object[] { "F5", "대기: 원래대로", "{\"type\":\"play_animation\",\"animation\":\"" + originalIdle + "\",\"mode\":\"idle\"}" },
            new object[] { "F6", "표정 토글", null },
            new object[] { "F7", "MMD: 재생", "{\"type\":\"dance\",\"player\":\"" + MMD + "\",\"action\":\"play\",\"enable\":true}" },
            new object[] { "F8", "MMD: 일시정지", "{\"type\":\"dance\",\"player\":\"" + MMD + "\",\"action\":\"pause\"}" },
            new object[] { "F9", "MMD: 정지", "{\"type\":\"dance\",\"player\":\"" + MMD + "\",\"action\":\"stop\",\"release\":true}" },
            new object[] { "F10", "MMD: 끝 근처(8.5초)부터 재생", "{\"type\":\"dance\",\"player\":\"" + MMD + "\",\"action\":\"seek\",\"time\":8.5,\"play\":true,\"enable\":true}" },
            new object[] { "F11", "트리거: Branch yes", "{\"type\":\"trigger\",\"name\":\"eb_branch\",\"data\":\"yes\"}" },
            new object[] { "F12", "트리거: Echo", "{\"type\":\"trigger\",\"name\":\"eb_echo\",\"data\":{\"from\":\"hotkey\"}}" },
            new object[] { "F11", "트리거: Toast", "{\"type\":\"trigger\",\"name\":\"eb_toast\",\"data\":\"단축키 Ctrl+Alt+F11 토스트\"}", true },
            new object[] { "F12", "트리거: Delay 1s", "{\"type\":\"trigger\",\"name\":\"eb_delay\"}", true },
        };
        string firstExpression = null;
        try { foreach (var e in ch.ExpressionNames) { firstExpression = e; break; } } catch (Exception) { }
        foreach (var k in keyList)
        {
            var keyName = (string)k[0];
            var label = (string)k[1];
            var json = (string)k[2];
            var useAlt = k.Length > 3 && k[3] is bool && (bool)k[3];  // Ctrl+Alt 조합 (없으면 Ctrl+Shift)
            var shortcut = (useAlt ? "Ctrl+Alt+" : "Ctrl+Shift+") + keyName;
            var g = NewGraph("Key " + shortcut + " · " + label, KeyGroup);
            var key = Add<OnKeystrokePressedNode>(g, 0, 0, "Keystroke", keyName, "RequireCtrl", true, "RequireShift", !useAlt, "RequireAlt", useAlt);
            var okToast = Add<ShowToastNode>(g, 800, 0, "Header", "Event Bridge 단축키", "Caption", shortcut + " · " + label, "Severity", "Info");
            if (json == null)
            {
                if (firstExpression == null) { problems.Add(g.Name + ": 캐릭터에 표정이 없음"); continue; }
                var ex = Add<ToggleCharacterExpressionNode>(g, 400, 0, "Character", ch, "Expression", firstExpression, "Action", "Toggle");
                SetInput(okToast, "Caption", shortcut + " · 표정 토글: " + firstExpression);
                Flow(g, key, "Exit", ex, problems);
                Flow(g, ex, "Exit", okToast, problems);
            }
            else
            {
                var run = Add<RunEventBridgeCommandNode>(g, 400, 0, "Command", json);
                var errToast = Add<ShowToastNode>(g, 800, 300, "Header", "Event Bridge 단축키 실패: " + shortcut, "Severity", "Error");
                Flow(g, key, "Exit", run, problems);
                Flow(g, run, "Exit", okToast, problems);
                Flow(g, run, "OnError", errToast, problems);
                Data(g, run, "Error", errToast, "Caption", problems);
            }
            made.Add(g.Name);
        }

        // MMD Player + 테스트 춤
        var dancePath = Path.Combine(Application.streamingAssetsPath, "MMD", DanceFile);
        Directory.CreateDirectory(Path.GetDirectoryName(dancePath));
        File.WriteAllBytes(dancePath, MakeTestVmd());
        var player = scene.AddAssetToGroup<MMDPlayerAsset>(Group);
        try { player.Name = Prefix + "MMD Player"; } catch (Exception) { }
        player.SetDataInput("Character", ch, true);
        player.SetDataInput("MotionVMDSource", "mmdmotion://data/MMD/" + DanceFile, true);
        // 켜 두면 재생 중이 아니어도 캐릭터 자세를 춤 첫 프레임에 고정해서 다른 애니메이션이 안 보인다. 춤 단축키가 켜고 끈다.
        player.SetDataInput("Enabled", false, true);
        made.Add(player.Name);

        SetStatus("✅ 만들었음 (" + made.Count + "개, 캐릭터: " + ch.Name + ")\n\n- " + string.Join("\n- ", made.ToArray())
                  + (problems.Count > 0 ? "\n\n⚠️ 연결 실패:\n- " + string.Join("\n- ", problems.ToArray()) : ""));
    }

    // ---------------- 그래프 헬퍼 ----------------
    private Graph NewGraph(string name, string group = Group)
    {
        var g = new Graph { Name = Prefix + name, Enabled = true };
        Context.OpenedScene.AddGraphToGroup(g, group);
        return g;
    }

    private static T Add<T>(Graph g, float x, float y, params object[] kv) where T : Node
    {
        var n = g.AddNode<T>();
        try { n.GraphPosition = new Vector2(x, y); } catch (Exception) { }
        for (int i = 0; i + 1 < kv.Length; i += 2) SetInput(n, (string)kv[i], kv[i + 1]);
        return n;
    }

    private static void SetInput(Entity e, string key, object value)
    {
        var f = e.GetType().GetField(key);
        if (f != null && f.FieldType.IsEnum && value is string) value = Enum.Parse(f.FieldType, (string)value);
        e.SetDataInput(key, value, true);
    }

    private static OnEventBridgeMessageNode Msg(Graph g, float x, float y, string name)
    {
        return Add<OnEventBridgeMessageNode>(g, x, y, "MessageName", name);
    }

    private static SendEventBridgeEventNode Send(Graph g, float x, float y, string name, string data)
    {
        return Add<SendEventBridgeEventNode>(g, x, y, "EventName", name, "Data", data);
    }

    private static void Flow(Graph g, Node a, string aPort, Node b, List<string> problems)
    {
        if (!g.AddFlowConnection(a, aPort, b, "Enter")) problems.Add(g.Name + ": " + a.GetType().Name + "." + aPort + " -> " + b.GetType().Name);
    }

    private static void Data(Graph g, Node a, string aPort, Node b, string bPort, List<string> problems)
    {
        if (!g.AddDataConnection(a, aPort, b, bPort)) problems.Add(g.Name + ": " + a.GetType().Name + "." + aPort + " -> " + b.GetType().Name + "." + bPort);
    }

    // ---------------- 테스트 춤 (10초, 팔 흔들기) ----------------
    private static byte[] MakeTestVmd()
    {
        var enc = Encoding.GetEncoding(932); // Shift-JIS
        var ms = new MemoryStream();
        var w = new BinaryWriter(ms);
        Action<string, int> fixedStr = (s, n) =>
        {
            var b = enc.GetBytes(s);
            var buf = new byte[n];
            Array.Copy(b, buf, Math.Min(b.Length, n));
            w.Write(buf);
        };
        var interp = new byte[64];
        for (int i = 0; i < 64; i++) interp[i] = (byte)((i % 16) < 8 ? 20 : 107);

        var frames = new List<object[]>();
        for (int i = 0, f = 0; f <= 300; i++, f += 30)
        {
            float a = (i % 2 == 0 ? 60f : 10f) * Mathf.Deg2Rad / 2f;
            frames.Add(new object[] { "左腕", f, 0f, Mathf.Sin(a), Mathf.Cos(a), 0f });
            frames.Add(new object[] { "右腕", f, 0f, -Mathf.Sin(a), Mathf.Cos(a), 0f });
            frames.Add(new object[] { "センター", f, (i % 2 == 1 ? 0.5f : 0f), 0f, 1f, 1f });
        }
        fixedStr("Vocaloid Motion Data 0002", 30);
        fixedStr("EBTestModel", 20);
        w.Write(frames.Count);
        foreach (var fr in frames)
        {
            fixedStr((string)fr[0], 15);
            w.Write((int)fr[1]);
            bool center = (string)fr[0] == "センター";
            w.Write(0f); w.Write(center ? (float)fr[2] : 0f); w.Write(0f);       // position
            w.Write(0f); w.Write(0f);                                            // quat x, y
            w.Write(center ? 0f : (float)fr[3]); w.Write(center ? 1f : (float)fr[4]); // quat z, w
            w.Write(interp);
        }
        for (int i = 0; i < 5; i++) w.Write(0); // face, camera, light, shadow, IK
        w.Flush();
        return ms.ToArray();
    }
}
