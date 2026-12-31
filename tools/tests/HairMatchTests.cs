// 色合わせ前の控えを永続フィールドから作り直す。実際の Unity の保存・再読み込み、Undo と描画は実機で確認する。
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Jeni.KaihenNavi
{
    internal static class HairMatchTests
    {
        private static int checks;
        private static readonly Dictionary<string, Object> Assets = new Dictionary<string, Object>();
        private static readonly List<Object> Recorded = new List<Object>();
        private static readonly string[] Slots = { "_OutlineTex", "_ShadowColorTex", "_BaseMap" };
        private static readonly string[] Look = { "_ShadowColor", "_RimColor" };

        private static void Check(bool ok, string message)
        {
            checks++;
            if (!ok) throw new Exception(message);
        }

        private static Texture2D Texture(string name)
        {
            var t = new Texture2D(1, 1, TextureFormat.RGBA32, false);
            Assets.Add("Assets/" + name + ".png", t);
            return t;
        }

        private static void Hook()
        {
            ScriptableObject.CreateForTests = t => (ScriptableObject)Activator.CreateInstance(t, true);
            AssetDatabase.CreateForTests = (obj, path) => Assets.Add(path, obj);
            AssetDatabase.PathForTests = obj => Assets.FirstOrDefault(p => p.Value == obj).Key;
            AssetDatabase.GuidForTests = path => path == null ? "" : "guid-" + System.IO.Path.GetFileNameWithoutExtension(path);
            AssetDatabase.LocalIdForTests = obj => 2100000L;
            AssetDatabase.LoadForTests = path => path != null && Assets.ContainsKey(path) ? Assets[path] : null;
            Undo.RecordForTests = obj => Recorded.Add(obj);
        }

        // Unity が残す対象のフィールドだけを新しいインスタンスに移す。Unity のオブジェクト参照は共有する。
        private static object Copy(object value)
        {
            if (value == null || value is string || value.GetType().IsValueType) return value;
            if (value is Object && !(value is HairMatchBaseline)) return value;
            var type = value.GetType();
            var result = Activator.CreateInstance(type, true);
            if (value is IList)
                foreach (var item in (IList)value) ((IList)result).Add(Copy(item));
            else
                foreach (var f in type.GetFields(BindingFlags.DeclaredOnly | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                    if (f.IsPublic || f.IsDefined(typeof(SerializeField), false)) f.SetValue(result, Copy(f.GetValue(value)));
            return result;
        }

        private static void Zero()
        {
            var feature = typeof(HairMatchFeature);
            var strength = feature.GetField("_strength", BindingFlags.NonPublic | BindingFlags.Static);
            strength.SetValue(null, 0f);
            var messages = new List<string>();
            var context = new FeatureContext {
                Editing = () => { throw new Exception("No backup is allowed for zero"); }, Notify = messages.Add };
            feature.GetMethod("Apply", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(
                new HairMatchFeature(), new object[] { context });
            Check(messages.Count == 1 && messages[0] == L10n.Tr("hairMatch.zero"), "Strength 0 stops before source selection");
            Check(!(bool)feature.GetMethod("Match", BindingFlags.NonPublic | BindingFlags.Static)
                .Invoke(null, new object[] { null, null, 0f, "test" }), "No material copy or bake at strength zero");
            Check(Recorded.Count == 0 && Assets.Count == 0, "Zero leaves Undo and assets alone");
            strength.SetValue(null, 100f);
        }

        public static void Main()
        {
            Hook();
            Zero();
            var avatar = new GameObject("Model");
            var material = new Material((Shader)null) { name = "Hair" };
            Assets.Add(WorkFolders.Materials(avatar) + "/Hair.mat", material);
            var original = Texture("original");
            var tinted = Texture("existing-bake");
            var separate = Texture("unrelated");
            var first = Texture("first");
            var second = Texture("second");
            var hsvg = new Vector4(0.21f, 1.5f, 0.7f, 0.85f);
            var shadow = new Color(0.25f, 0.5f, 0f, 0.5f);
            var tint = new Color(0.5f, 1f, 0.75f, 0.4f);
            material.SetTexture("_MainTex", tinted);
            material.SetTexture("_OutlineTex", original);
            material.SetTexture("_BaseMap", tinted);
            material.SetTexture("_ShadowColorTex", separate);
            material.SetColor("_ShadowColor", shadow);
            material.SetColor("_Color", tint);
            material.SetVector("_MainTexHSVG", hsvg);
            var sample = new Material((Shader)null);
            var sampleColor = new Color(0.75f, 0f, 1f, 1f);
            sample.SetColor("_ShadowColor", sampleColor);

            int count = Assets.Count;
            Check(HairMatchBaseline.Find(avatar, material, false) == null && Assets.Count == count, "Legacy reset is read-only");
            Check(HairMatchBaseline.Find(new GameObject("Other"), material, true) == null, "No backup for another avatar");
            var before = HairMatchBaseline.Find(avatar, material, true);
            Check(before != null && !before.CanRestore && !before.Restore("reset"), "Empty baseline cannot reset");
            Check(!before.Apply(original, null, sample, 1f, Slots, Look, "apply"), "Failed bake changes nothing");
            Check(!before.Apply(original, first, sample, 0f, Slots, Look, "apply") && Recorded.Count == 0, "Zero does not mutate a backup");
            Check(before.Apply(original, first, sample, 1f, Slots, Look, "apply"), "Full strength");
            Check(Recorded.Contains(before) && Recorded.Contains(material), "Undo includes the backup and material");
            Check(material.GetVector("_MainTexHSVG").Equals(new Vector4(0, 1, 1, hsvg.w)), "Keep gamma while neutralizing correction");
            Check(material.GetTexture("_MainTex") == first && material.GetTexture("_OutlineTex") == first &&
                material.GetTexture("_BaseMap") == first, "Switch only related images");
            Check(material.GetTexture("_ShadowColorTex") == separate && material.GetColor("_Color").Equals(tint), "Untouched properties");
            Check(material.GetColor("_ShadowColor").Equals(sampleColor), "Sample color copied");

            var path = AssetDatabase.GetAssetPath(before);
            Assets[path] = (HairMatchBaseline)Copy(before);
            var reloaded = HairMatchBaseline.Find(avatar, material, false);
            Check(before != reloaded && reloaded != null && reloaded.CanRestore, "Reload using only serialized data");
            Check(reloaded.Apply(original, second, sample, 0.5f, Slots, Look, "apply"), "Half strength after reload");
            Check(material.GetColor("_ShadowColor").Equals(new Color(0.5f, 0.25f, 0.5f, 0.75f)), "Blend against original, not last bake");
            Check(material.GetTexture("_MainTex") == second && material.GetTexture("_OutlineTex") == second, "Reapply updates related slots");
            Check(!reloaded.Apply(original, first, sample, 0, Slots, Look, "apply") &&
                material.GetTexture("_MainTex") == second, "Zero after matching leaves the last result intact");

            material.SetTexture("_ShadowColorTex", first);
            material.SetColor("_Color", sampleColor);
            material.values.Remove("_ShadowColor");
            Check(!reloaded.Restore("reset") && material.GetTexture("_MainTex") == second, "Missing property prevents a partial reset");
            material.SetColor("_ShadowColor", sampleColor);
            Recorded.Clear();
            Check(reloaded.Restore("reset"), "Restore persisted values");
            Check(Recorded.Contains(reloaded) && Recorded.Contains(material), "Reset is one reversible edit on both objects");
            Check(material.GetTexture("_MainTex") == tinted && material.GetTexture("_BaseMap") == tinted &&
                material.GetTexture("_OutlineTex") == original, "Restore exact images, even a prior independent bake");
            Check(material.GetVector("_MainTexHSVG").Equals(hsvg) && material.GetColor("_ShadowColor").Equals(shadow), "Restore HSVG and look");
            Check(material.GetTexture("_ShadowColorTex") == first && material.GetColor("_Color").Equals(sampleColor),
                "Unrelated later changes survive reset");
            Check(!reloaded.CanRestore && !reloaded.Restore("reset"), "Second reset has no effect");

            material.SetColor("_ShadowColor", tint);
            Check(reloaded.Apply(original, first, null, 1, Slots, Look, "apply") && material.GetColor("_ShadowColor").Equals(tint),
                "Matching a file leaves look colors alone");
            material.SetColor("_ShadowColor", sampleColor);
            Check(reloaded.Restore("reset") && material.GetColor("_ShadowColor").Equals(sampleColor), "Capture only colors that were changed");
            Check(reloaded.Apply(original, first, sample, 1, Slots, Look, "apply") && reloaded.Restore("reset") &&
                material.GetColor("_ShadowColor").Equals(sampleColor), "After reset, a new match remembers fresh values");
            Assets[path] = new GameObject("Another asset");
            Check(HairMatchBaseline.Find(avatar, material, true) == null && Assets[path] is GameObject, "Never overwrite an occupied backup path");
            Console.WriteLine("Hair match reset tests passed (" + checks + " checks). Asset serialization and Undo require Unity.");
        }
    }
}
