using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace Jeni.KaihenNavi
{
    /// <summary>髪の色合わせで変えた項目だけを、最初に変える直前の値に戻すための控え。</summary>
    internal sealed class HairMatchBaseline : ScriptableObject
    {
        private const string Main = "_MainTex";
        private const string Hsvg = "_MainTexHSVG";

        [Serializable]
        private sealed class SavedColor
        {
            public string property;
            public Color value;
        }

        [Serializable]
        private sealed class SavedTexture
        {
            public string property;
            public Texture value;
        }

        [SerializeField] private Material target;
        [SerializeField] private bool active;
        [SerializeField] private Texture2D main;
        [SerializeField] private bool hasHsvg;
        [SerializeField] private Vector4 hsvg;
        [SerializeField] private List<SavedColor> colors = new List<SavedColor>();
        [SerializeField] private List<SavedTexture> textures = new List<SavedTexture>();

        // 同名の別マテリアルや別アバターの控えを読み書きしない。リセットのときは新規作成しない。
        internal static HairMatchBaseline Find(GameObject avatar, Material material, bool create)
        {
            if (!WorkFolders.IsOwnedBy(material, avatar)) return null;
            string guid;
            long id;
            if (!AssetDatabase.TryGetGUIDAndLocalFileIdentifier(material, out guid, out id) || string.IsNullOrEmpty(guid)) return null;
            var folder = WorkFolders.Backups(avatar) + "/HairMatch";
            var path = folder + "/" + guid + "_" + id + ".asset";
            var saved = AssetDatabase.LoadAssetAtPath<HairMatchBaseline>(path);
            if (saved != null) return saved.target == material ? saved : null;
            if (!create || File.Exists(path) || File.Exists(path + ".meta") ||
                AssetDatabase.LoadAssetAtPath<UnityEngine.Object>(path) != null) return null;
            WorkFolders.Ensure(folder);
            saved = CreateInstance<HairMatchBaseline>();
            saved.target = material;
            AssetDatabase.CreateAsset(saved, path);
            if (AssetDatabase.LoadAssetAtPath<HairMatchBaseline>(path) == saved) return saved;
            DestroyImmediate(saved);
            return null;
        }

        internal bool CanRestore
        {
            get
            {
                return active && target != null && main != null && target.HasProperty(Main) &&
                    (!hasHsvg || target.HasProperty(Hsvg)) &&
                    textures.All(t => t.value != null && target.HasProperty(t.property)) &&
                    colors.All(c => target.HasProperty(c.property));
            }
        }

        // 焼き込みが終わり、まだ差し替えていない時点で呼ぶ。2 回目以降も最初の値を使う。
        internal bool Apply(Texture2D source, Texture2D baked, Material sample, float strength,
            string[] slots, string[] look, string undoName)
        {
            if (strength <= 0f || baked == null || target == null || !target.HasProperty(Main) ||
                (active && !CanRestore)) return false;
            var current = target.GetTexture(Main) as Texture2D;
            if (current == null || current == baked || string.IsNullOrEmpty(AssetDatabase.GetAssetPath(current))) return false;
            var replace = slots.Where(slot => target.HasProperty(slot) && target.GetTexture(slot) != null &&
                (target.GetTexture(slot) == current || target.GetTexture(slot) == source)).ToArray();
            var blend = look.Where(p => sample != null && target.HasProperty(p) && sample.HasProperty(p)).ToArray();

            Undo.RecordObject(this, undoName);
            if (!active)
            {
                main = current;
                active = true;
            }
            if (!hasHsvg && target.HasProperty(Hsvg))
            {
                hsvg = target.GetVector(Hsvg);
                hasHsvg = true;
            }
            foreach (var slot in replace)
                if (!textures.Any(t => t.property == slot))
                    textures.Add(new SavedTexture { property = slot, value = target.GetTexture(slot) });
            foreach (var property in blend)
                if (!colors.Any(c => c.property == property))
                    colors.Add(new SavedColor { property = property, value = target.GetColor(property) });
            EditorUtility.SetDirty(this);
            AssetDatabase.SaveAssetIfDirty(this);

            Undo.RecordObject(target, undoName);
            target.SetTexture(Main, baked);
            if (hasHsvg)
            {
                // 補正の重ねがけを避け、ガンマは残す。
                target.SetVector(Hsvg, new Vector4(0f, 1f, 1f, target.GetVector(Hsvg).w));
            }
            foreach (var slot in replace) target.SetTexture(slot, baked);
            foreach (var property in blend)
            {
                var from = colors.First(c => c.property == property).value;
                var to = sample.GetColor(property);
                target.SetColor(property, new Color(
                    from.r + (to.r - from.r) * strength,
                    from.g + (to.g - from.g) * strength,
                    from.b + (to.b - from.b) * strength,
                    from.a + (to.a - from.a) * strength));
            }
            EditorUtility.SetDirty(target);
            return true;
        }

        internal bool Restore(string undoName)
        {
            if (!CanRestore) return false;
            Undo.RecordObject(target, undoName);
            Undo.RecordObject(this, undoName);
            target.SetTexture(Main, main);
            if (hasHsvg) target.SetVector(Hsvg, hsvg);
            foreach (var item in textures) target.SetTexture(item.property, item.value);
            foreach (var item in colors) target.SetColor(item.property, item.value);
            EditorUtility.SetDirty(target);

            // 控え自体を消すと Ctrl+Z で戻せなくなる。次の適用では新しい値を控える。
            active = false;
            main = null;
            hasHsvg = false;
            textures.Clear();
            colors.Clear();
            EditorUtility.SetDirty(this);
            AssetDatabase.SaveAssetIfDirty(this);
            return true;
        }
    }
}
