// 同名オブジェクトと追加した部品を守り、古いメニューを引き続き扱えるかを確認する。
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Jeni.KaihenNavi;
using UnityEditor;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Avatars.ScriptableObjects;
using nadena.dev.modular_avatar.core;
using Control = VRC.SDK3.Avatars.ScriptableObjects.VRCExpressionsMenu.Control;

internal static class ToggleMenuTests
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private const BindingFlags Static = BindingFlags.Static | BindingFlags.NonPublic;
    private static int _checks;

    private static void Check(bool ok, string message)
    {
        _checks++;
        if (!ok) throw new Exception(message);
    }

    private static GameObject Child(GameObject root, string name)
    {
        var child = new GameObject(name);
        child.transform.SetParent(root.transform, false);
        return child;
    }

    private static object Call(string method, params object[] args)
    {
        return typeof(ToggleFeature).GetMethod(method, Static).Invoke(null, args);
    }

    private static VRCAvatarDescriptor Avatar()
    {
        return new GameObject("Avatar").AddComponent<VRCAvatarDescriptor>();
    }

    private static void Create(VRCAvatarDescriptor avatar, GameObject target)
    {
        var backup = new BackupService();
        typeof(BackupService).GetField("_current", Private).SetValue(backup, new BackupSnapshot());
        typeof(BackupService).GetField("_sessionKey", Private).SetValue(backup, BackupService.AvatarId(avatar) + "|toggle");
        var ctx = new FeatureContext { Avatar = avatar, FeatureId = "toggle", Backup = backup };
        var type = typeof(ToggleFeature).GetNestedType("Candidate", BindingFlags.NonPublic);
        var candidates = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(type));
        var candidate = Activator.CreateInstance(type, true);
        type.GetField("Target").SetValue(candidate, target);
        type.GetField("Label").SetValue(candidate, target.name);
        candidates.Add(candidate);
        Call("CreateMenu", ctx, candidates);
    }

    private static GameObject Build(VRCAvatarDescriptor avatar, GameObject target, bool marker = true)
    {
        var data = new MenuData { menuName = "Outfits" };
        data.items.Add(new MenuItemData
        {
            label = "Coat", parameter = "KaihenNavi/Coat", hasOriginalActive = marker,
            isDefault = true, targetPath = HierarchyPath.Get(avatar.transform, target.transform)
        });
        return ToggleFeature.BuildMenu(avatar, data, "test");
    }

    private static void Protect(string name, Action<GameObject> change)
    {
        var avatar = Avatar();
        var target = Child(avatar.gameObject, "Coat");
        var root = Build(avatar, target);
        change(root);
        Check(ToggleFeature.ReadMenu(avatar) == null, name + " is not captured as a generated menu");
        Check(ToggleFeature.MenuItemFor(avatar, target) == null, name + " is not edited through the outfit feature");
        Call("RemoveMenu", avatar, "test", true);
        Check(root.transform.parent == avatar.transform, name + " survives removal");
        Create(avatar, target);
        Check(root.transform.parent == avatar.transform && avatar.transform.Find(ToggleFeature.MenuObjectName) == root.transform,
            name + " survives rebuilding");
    }

    private static void Safety()
    {
        var avatar = Avatar();
        var root = Child(avatar.gameObject, ToggleFeature.MenuObjectName);
        var manual = Child(root, "Manual");
        var coat = Child(avatar.gameObject, "Coat");
        Call("RemoveMenu", avatar, "test", true);
        Check(root.transform.parent == avatar.transform && manual.transform.parent == root.transform,
            "A matching name does not authorize deletion");
        Create(avatar, coat);
        Check(avatar.transform.Find(ToggleFeature.MenuObjectName) == root.transform, "A matching name blocks generation");
        Protect("duplicate root", r => Child(r.transform.parent.gameObject, ToggleFeature.MenuObjectName));
        Protect("extra child", r => Child(r, "Manual"));
        Protect("extra root component", r => r.AddComponent<MeshRenderer>());
        Protect("extra item component", r => r.transform.GetChild(0).gameObject.AddComponent<MeshRenderer>());
        Protect("extra grandchild", r => Child(r.transform.GetChild(0).gameObject, "Manual"));
        Protect("nested marker child", r => Child(r.transform.GetChild(0).GetChild(0).gameObject, "Manual"));
        Protect("marker component", r => r.transform.GetChild(0).GetChild(0).gameObject.AddComponent<MeshRenderer>());
        Protect("changed submenu", r => r.GetComponent<ModularAvatarMenuItem>().Control.type = Control.ControlType.Toggle);
        Protect("changed item", r => r.transform.GetChild(0).GetComponent<ModularAvatarMenuItem>().Control.type = Control.ControlType.SubMenu);
        Protect("replaced tag", r => r.transform.GetChild(0).GetChild(0).gameObject.tag = "Untagged");
        Protect("extra action", r => r.GetComponent<ModularAvatarObjectToggle>().Objects.Add(new ToggledObject()));
        Protect("missing action", r => r.transform.GetChild(0).GetComponent<ModularAvatarObjectToggle>().Objects.Clear());
        Protect("outside avatar", r =>
        {
            var other = new GameObject("Outside");
            foreach (var action in r.GetComponentsInChildren<ModularAvatarObjectToggle>(true))
                action.Objects.Single().Object.Set(other);
        });
        Protect("unrelated OFF action", r => r.GetComponent<ModularAvatarObjectToggle>().Objects.Single().Object.Set(
            Child(r.transform.parent.gameObject, "Unrelated")));
    }

    private static void Names()
    {
        var avatar = Avatar();
        var holder = Child(avatar.gameObject, "Other");
        var coat = Child(avatar.gameObject, "Coat");
        var exp = ScriptableObject.CreateInstance<VRCExpressionParameters>();
        exp.parameters = new[] { new VRCExpressionParameters.Parameter { name = "KaihenNavi/Coat" } };
        avatar.expressionParameters = exp;
        var declarations = holder.AddComponent<ModularAvatarParameters>().parameters;
        declarations.Add(new ParameterConfig { nameOrPrefix = "KaihenNavi/Coat_2", remapTo = "KaihenNavi/Coat_3" });
        var item = holder.AddComponent<ModularAvatarMenuItem>();
        item.Control = new Control
        {
            parameter = new Control.Parameter { name = "KaihenNavi/Coat_4" },
            subParameters = new[] { new Control.Parameter { name = "KaihenNavi/Coat_5" } }
        };
        Create(avatar, coat);
        var first = ToggleFeature.ReadMenu(avatar).items.Single().parameter;
        Check(first == "KaihenNavi/Coat_6", "New parameters avoid expression, remap, control and subparameter names");
        declarations.Clear();
        Create(avatar, coat);
        Check(ToggleFeature.ReadMenu(avatar).items.Single().parameter == first, "Rebuilding preserves the same item parameter");
        var root = avatar.transform.Find(ToggleFeature.MenuObjectName);
        Create(avatar, new GameObject("Outside"));
        Check(root.parent == avatar.transform, "A stale selection cannot replace the old menu");
        Call("RemoveMenu", avatar, "test", true);
        Check(root.parent == null && holder.transform.parent == avatar.transform, "A generated menu can still be removed");
        avatar.expressionParameters = null;
        AssetDatabase.PathFromGuidForTests = id => id == "03a6d797deb62f0429471c4e17ea99a7" ? "Defaults.asset" : null;
        AssetDatabase.LoadForTests = path => path == "Defaults.asset" ? exp : null;
        try
        {
            Create(avatar, coat);
            Check(ToggleFeature.ReadMenu(avatar).items.Single().parameter == "KaihenNavi/Coat_2", "An unassigned asset uses SDK defaults");
            Call("RemoveMenu", avatar, "test", true);
            avatar.expressionParameters = ScriptableObject.CreateInstance<VRCExpressionParameters>();
            Create(avatar, coat);
            Check(ToggleFeature.ReadMenu(avatar).items.Single().parameter == "KaihenNavi/Coat", "An explicit empty asset takes precedence");
        }
        finally { AssetDatabase.PathFromGuidForTests = null; AssetDatabase.LoadForTests = null; }
    }

    private static void RestoreTargets()
    {
        var avatar = Avatar();
        var coat = Child(avatar.gameObject, "Coat");
        var root = Build(avatar, coat);
        var data = ToggleFeature.ReadMenu(avatar);
        var other = Child(avatar.gameObject, "Jacket");
        data.items.Single().targetPath = HierarchyPath.Get(avatar.transform, other.transform);
        ToggleFeature.RestoreMenu(avatar, data, "test");
        var off = root.GetComponent<ModularAvatarObjectToggle>();
        Check(off.Objects.Single().Object.Get(off) == other, "Restoring a target also restores the parent OFF action");
        Check(ToggleFeature.MenuItemFor(avatar, other) != null, "A restored menu remains editable");
        Child(root, "User content");
        data.menuName = "Unsafe";
        try { ToggleFeature.RestoreMenu(avatar, data, "test"); }
        catch (InvalidOperationException) { }
        Check(root.GetComponent<ModularAvatarMenuItem>().Control.name != "Unsafe", "Restoration protects modified roots");
    }

    public static void Main()
    {
        ScriptableObject.CreateForTests = t => (ScriptableObject)Activator.CreateInstance(t);
        Safety();
        Names();
        RestoreTargets();
        Console.WriteLine("Toggle menu checks passed (" + _checks + "). Native Undo, Prefab and MA preview require Unity.");
    }
}
