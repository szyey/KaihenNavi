// Unity の外で、明るさメニューの作り直しと同名のファイル・オブジェクトの扱いを確認する。
using System;
using System.IO;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using nadena.dev.modular_avatar.core;
using Jeni.KaihenNavi;
using Object = UnityEngine.Object;

internal static class LightMenuTests
{
    private static readonly Dictionary<string, Object> Assets = new Dictionary<string, Object>();
    private static readonly Dictionary<Object, string> Paths = new Dictionary<Object, string>();
    private static readonly Dictionary<Object, AnimationClip> Clips = new Dictionary<Object, AnimationClip>();
    private static readonly List<Object> Saved = new List<Object>();
    private static int checks;

    private static void Check(bool ok, string message)
    {
        checks++;
        if (!ok) throw new Exception(message);
    }

    private static void Register(Object obj, string path)
    {
        Assets.Add(path, obj);
        Paths.Add(obj, path);
    }

    private static string UniquePath(string path)
    {
        var candidate = path;
        for (int n = 1; Assets.ContainsKey(candidate); n++)
            candidate = path.Substring(0, path.LastIndexOf('.')) + " " + n + ".controller";
        return candidate;
    }

    private static FeatureContext Avatar(string name, int targets)
    {
        var root = new GameObject(name);
        var mat = new Material(new Shader());
        mat.SetFloat("_lilToonVersion", 1);
        for (int n = 0; n < targets; n++)
        {
            var part = new GameObject("Part" + n);
            part.transform.SetParent(root.transform, false);
            part.AddComponent<SkinnedMeshRenderer>().sharedMaterials = new[] { mat };
        }
        root.AddComponent<ParticleSystemRenderer>().sharedMaterials = new[] { mat };
        return new FeatureContext { Avatar = root.AddComponent<VRCAvatarDescriptor>(), Backup = new BackupService() };
    }

    private static AnimatorController Controller(FeatureContext ctx)
    {
        return (AnimatorController)LightMenu.Find(ctx.Avatar).GetComponent<ModularAvatarMergeAnimator>().animator;
    }

    private static void Rebuild()
    {
        var first = Avatar("Twins", 1);
        var second = Avatar("Twins", 3);
        LightMenu.Create(first, "Light", 0.2f, "create");
        var old = Controller(first);
        var go = LightMenu.Find(first.Avatar);
        var item = go.GetComponent<ModularAvatarMenuItem>();
        item.label = "Custom";
        LightMenu.Create(second, "Light", 0.4f, "create");
        var other = Controller(second);
        Check(old != other, "同名のアバターはコントローラーを共有しない");
        Check(Clips[old].CurveCountForTests == 1 && Clips[other].CurveCountForTests == 3, "対象ごとのカーブを維持");
        var state = other.layers[0].stateMachine.StateForTests;
        Check(state.motion == Clips[other] && state.timeParameter == LightMenu.Parameter &&
            state.timeParameterActive && !state.writeDefaultValues, "FX の再生設定");
        var recorded = new List<Object>();
        Undo.RecordForTests = recorded.Add;
        LightMenu.Create(first, "Light", 0.6f, "update");
        var current = Controller(first);
        Check(current != old && current != other && other == Controller(second), "更新対象のみ新規参照");
        Check(Assets[Paths[old]] == old && Clips[old].CurveCountForTests == 1, "取り消し先を保持");
        Check(go == LightMenu.Find(first.Avatar) && item.label == "Custom", "同じオブジェクトとラベルを維持");
        var config = go.GetComponent<ModularAvatarParameters>();
        Check(config.parameters[0].defaultValue == 0.6f, "初期値を更新");
        Check(recorded.Contains(config) && recorded.Contains(go.GetComponent<ModularAvatarMergeAnimator>()), "変更する部品を Undo に記録");
        Check(Saved.Count == 3 && Saved[0] == old && Saved[1] == other && Saved[2] == current, "新しいファイルだけ保存");
        LightMenu.Remove(first.Avatar, "remove");
        Check(go.transform.parent == null && LightMenu.Find(first.Avatar) == null, "生成したメニューは外せる");
        Check(Assets.Count == 3 && Controller(second) == other, "削除後もファイルと別アバターを維持");
    }

    private static void Occupied(bool hasClip)
    {
        var ctx = Avatar("Existing" + hasClip, 1);
        var path = WorkFolders.ForAvatar(ctx.Avatar.gameObject) + "/Animations/KaihenNavi_Light.controller";
        var file = new AnimatorController();
        var clip = new AnimationClip { CurveCountForTests = 9 };
        Register(file, path);
        if (hasClip) Clips.Add(file, clip);
        LightMenu.Create(ctx, "Light", 0, "create");
        Check(Assets[path] == file && Controller(ctx) != file, "同名のファイルを維持");
        Check(clip.CurveCountForTests == 9 && !Saved.Contains(file), "既存クリップと未保存状態を維持");
    }

    private static void Block(string name, Action<GameObject> change)
    {
        var ctx = Avatar(name, 1);
        LightMenu.Create(ctx, "Light", 0, "create");
        var go = LightMenu.Find(ctx.Avatar);
        change(go);
        var before = Assets.Count;
        Check(LightMenu.Find(ctx.Avatar) == null, name + " を更新対象にしない");
        LightMenu.Remove(ctx.Avatar, "remove");
        Check(go.transform.parent == ctx.Avatar.transform, name + " を削除しない");
        bool rejected = false;
        try { LightMenu.Create(ctx, "Light", 1, "update"); }
        catch (InvalidOperationException) { rejected = true; }
        Check(rejected && Assets.Count == before, name + " の競合をファイル作成前に検出");
    }

    private static void SameName()
    {
        var ctx = Avatar("Unrelated", 1);
        var existing = new GameObject(LightMenu.ObjectName);
        existing.transform.SetParent(ctx.Avatar.transform, false);
        LightMenu.Remove(ctx.Avatar, "remove");
        Check(existing.transform.parent == ctx.Avatar.transform, "同名のユーザーオブジェクトを残す");
        var count = Assets.Count;
        bool rejected = false;
        try { LightMenu.Create(ctx, "Light", 1, "create"); }
        catch (InvalidOperationException) { rejected = true; }
        Check(rejected && Assets.Count == count && existing.GetComponents<Component>().Length == 1, "同名の子に部品を足さない");
    }

    private static void FailedSave()
    {
        var ctx = Avatar("Failed", 1);
        LightMenu.Create(ctx, "Light", 0, "create");
        var old = Controller(ctx);
        var save = AssetDatabase.SaveForTests;
        AssetDatabase.SaveForTests = o => { throw new IOException("テスト"); };
        bool rejected = false;
        try { LightMenu.Create(ctx, "Light", 1, "update"); }
        catch (IOException) { rejected = true; }
        finally { AssetDatabase.SaveForTests = save; }
        Check(rejected && Controller(ctx) == old, "保存に失敗した場合は参照を変えない");
        rejected = false;
        EditorUtility.DirtyForTests = o => o is AnimatorController;
        try { LightMenu.Create(ctx, "Light", 1, "update"); }
        catch (IOException) { rejected = true; }
        finally { EditorUtility.DirtyForTests = null; }
        Check(rejected && Controller(ctx) == old, "未保存のままなら参照を変えない");
        rejected = false;
        AssetDatabase.SaveForTests = o => Paths.Remove(o);
        try { LightMenu.Create(ctx, "Light", 1, "update"); }
        catch (IOException) { rejected = true; }
        finally { AssetDatabase.SaveForTests = save; }
        Check(rejected && Controller(ctx) == old, "保存中にパスが変わった場合も元の参照を維持");
        LightMenu.Create(ctx, "Light", 1, "retry");
        Check(Controller(ctx) != old && Assets[Paths[old]] == old, "失敗後の再試行");
    }

    public static void Main()
    {
        AssetDatabase.PathForTests = o => Paths.ContainsKey(o) ? Paths[o] : "";
        AssetDatabase.LoadForTests = p => Assets.ContainsKey(p) ? Assets[p] : null;
        AssetDatabase.LoadAllForTests = p => Clips.ContainsKey(Assets[p]) ? new Object[] { Assets[p], Clips[Assets[p]] } : new[] { Assets[p] };
        AssetDatabase.CreateForTests = Register;
        AssetDatabase.AddObjectForTests = (clip, asset) => { Paths.Add(clip, Paths[asset]); Clips.Add(asset, (AnimationClip)clip); };
        AssetDatabase.DeleteForTests = p => { throw new Exception("ファイルを削除してはいけません"); };
        AssetDatabase.SaveForTests = Saved.Add;
        AssetDatabase.UniquePathForTests = UniquePath;

        Rebuild();
        Occupied(false);
        Occupied(true);
        Block("追加の子", go => new GameObject("User").transform.SetParent(go.transform, false));
        Block("追加の部品", go => go.AddComponent<SkinnedMeshRenderer>());
        Block("同名の兄弟", go => new GameObject(go.name).transform.SetParent(go.transform.parent, false));
        Block("別のメニュー", go => go.GetComponent<ModularAvatarMenuItem>().Control.subParameters[0].name = "Other");
        Block("追加の設定", go => go.GetComponent<ModularAvatarParameters>().parameters.Add(new ParameterConfig()));
        Block("別のファイル", go => go.GetComponent<ModularAvatarMergeAnimator>().animator = new AnimatorController());
        SameName();
        FailedSave();
        Console.WriteLine("Light menu checks passed (" + checks + "). Unity serialization and native Undo require Unity.");
    }
}
