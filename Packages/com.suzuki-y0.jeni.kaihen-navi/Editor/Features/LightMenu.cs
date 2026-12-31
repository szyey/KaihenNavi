#if KAIHENNAVI_MA
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Avatars.ScriptableObjects;
using nadena.dev.modular_avatar.core;

namespace Jeni.KaihenNavi
{
    /// <summary>
    /// 明るさスライダー（ラジアルパペット）用の Modular Avatar の部品と、
    /// lilToon の _LightMinLimit を 0 → 1 に動かす AnimatorController を作るところまでを受け持つ。
    /// Undo や複製先が前のコントローラーを参照し続けられるよう、作り直すときも別のファイルを作る。
    /// </summary>
    internal static class LightMenu
    {
        internal const string ObjectName = "KaihenNavi_LightMenu";
        internal const string Parameter = "KaihenNavi/Light";
        internal const string Property = "_LightMinLimit";

        private const string LilToonMarker = "_lilToonVersion";

        private const string ControllerName = "KaihenNavi_Light";

        /// <summary>同名の子が複数あるときや、生成時の構成と違うときは、更新も削除もしない。</summary>
        internal static bool TryFind(VRCAvatarDescriptor avatar, out GameObject menu)
        {
            menu = null;
            if (avatar == null) return false;
            GameObject candidate = null;
            foreach (Transform child in avatar.transform)
            {
                if (child.name != ObjectName) continue;
                if (candidate != null || !IsGeneratedMenu(child.gameObject)) return false;
                candidate = child.gameObject;
            }
            menu = candidate;
            return true;
        }

        internal static GameObject Find(VRCAvatarDescriptor avatar)
        {
            return TryFind(avatar, out var menu) ? menu : null;
        }

        private static bool IsGeneratedMenu(GameObject go)
        {
            // Transform と MA の 4 部品だけ。利用者の付けた子・別の部品・追加のパラメータを巻き込まない。
            if (go.transform.childCount != 0 || go.GetComponents<Component>().Length != 5 ||
                go.GetComponent<ModularAvatarMenuInstaller>() == null) return false;
            var item = go.GetComponent<ModularAvatarMenuItem>();
            var parameters = go.GetComponent<ModularAvatarParameters>();
            var merge = go.GetComponent<ModularAvatarMergeAnimator>();
            if (item == null || item.Control == null ||
                item.Control.type != VRCExpressionsMenu.Control.ControlType.RadialPuppet ||
                item.Control.subParameters == null || item.Control.subParameters.Length != 1 ||
                item.Control.subParameters[0]?.name != Parameter) return false;
            if (parameters == null || parameters.parameters == null || parameters.parameters.Count != 1 ||
                parameters.parameters[0].nameOrPrefix != Parameter ||
                parameters.parameters[0].syncType != ParameterSyncType.Float) return false;
            if (merge == null || merge.layerType != VRCAvatarDescriptor.AnimLayerType.FX ||
                merge.pathMode != MergeAnimatorPathMode.Absolute || !(merge.animator is AnimatorController)) return false;

            // 従来の固定名と、GenerateUniqueAssetPath が付ける通し番号の両方を認識する。
            var path = AssetDatabase.GetAssetPath(merge.animator);
            if (string.IsNullOrEmpty(path) || !path.EndsWith(".controller", System.StringComparison.Ordinal) ||
                Path.GetFileName(Path.GetDirectoryName(path)) != "Animations") return false;
            var name = Path.GetFileNameWithoutExtension(path);
            return name == ControllerName || (name.StartsWith(ControllerName + " ", System.StringComparison.Ordinal) &&
                int.TryParse(name.Substring(ControllerName.Length + 1), out var number) && number > 0);
        }

        /// <summary>lilToon のマテリアルを使っているレンダラーの数（パーティクルは除く）。</summary>
        internal static int CountTargets(VRCAvatarDescriptor avatar)
        {
            if (avatar == null) return 0;
            var count = 0;
            foreach (var r in avatar.GetComponentsInChildren<Renderer>(true))
            {
                if (r is ParticleSystemRenderer) continue;
                if (HasLilToon(r)) count++;
            }

            return count;
        }

        /// <summary>
        /// 明るさを動かすコントローラーを作り直す。対象のレンダラーごとに、
        /// _LightMinLimit を 0 秒で 0、1 秒で 1 にするカーブを 1 本のクリップに入れる。
        /// </summary>
        private static AnimatorController BuildController(VRCAvatarDescriptor avatar)
        {
            var folder = WorkFolders.Ensure(WorkFolders.ForAvatar(avatar.gameObject) + "/Animations");
            var path = AssetDatabase.GenerateUniqueAssetPath(folder + "/" + ControllerName + ".controller");
            // 未取り込みのファイルや、取り残された .meta も上書きしない。
            if (!AssetDatabase.IsValidFolder(folder) || string.IsNullOrEmpty(path) ||
                File.Exists(path) || File.Exists(path + ".meta") || Directory.Exists(path) ||
                AssetDatabase.LoadAssetAtPath<Object>(path) != null)
                throw new IOException(L10n.Tr("light.slider.failed"));

            var clip = new AnimationClip { name = ControllerName };
            try
            {
                FillCurves(avatar, clip);
                var controller = AnimatorController.CreateAnimatorControllerAtPath(path);
                if (controller == null || AssetDatabase.GetAssetPath(controller) != path)
                    throw new IOException(L10n.Tr("light.slider.failed"));
                AssetDatabase.AddObjectToAsset(clip, controller);
                if (AssetDatabase.GetAssetPath(clip) != path)
                    throw new IOException(L10n.Tr("light.slider.failed"));
                controller.AddParameter(Parameter, AnimatorControllerParameterType.Float);

                var state = controller.layers[0].stateMachine.AddState("Light");
                state.motion = clip;
                state.timeParameterActive = true;
                state.timeParameter = Parameter;
                state.writeDefaultValues = false;

                EditorUtility.SetDirty(clip);
                EditorUtility.SetDirty(state);
                EditorUtility.SetDirty(controller);
                AssetDatabase.SaveAssetIfDirty(controller);
                if (EditorUtility.IsDirty(controller) || AssetDatabase.GetAssetPath(controller) != path ||
                    AssetDatabase.GetAssetPath(clip) != path || AssetDatabase.LoadAssetAtPath<AnimatorController>(path) != controller)
                    throw new IOException(L10n.Tr("light.slider.failed"));
                return controller;
            }
            finally
            {
                // 登録前の一時クリップだけを片付ける。登録済みのファイルは削除しない。
                if (clip != null && string.IsNullOrEmpty(AssetDatabase.GetAssetPath(clip))) Object.DestroyImmediate(clip);
            }
        }

        /// <summary>
        /// lilToon を使うレンダラーごとに、_LightMinLimit を 0 秒で 0、1 秒で 1 にするカーブを入れる。
        /// material.〜 のアニメーションは、そのレンダラーの全部のマテリアル枠のうち、同じ項目を持つものに効く。
        /// </summary>
        private static void FillCurves(VRCAvatarDescriptor avatar, AnimationClip clip)
        {
            foreach (var r in avatar.GetComponentsInChildren<Renderer>(true))
            {
                if (r is ParticleSystemRenderer) continue;
                if (!HasLilToon(r)) continue;

                var binding = EditorCurveBinding.FloatCurve(
                    AnimationUtility.CalculateTransformPath(r.transform, avatar.transform),
                    r.GetType(),
                    "material." + Property);
                AnimationUtility.SetEditorCurve(clip, binding, AnimationCurve.Linear(0f, 0f, 1f, 1f));
            }
        }

        /// <summary>
        /// アバター直下にメニュー用オブジェクトを作り（あれば使い回し）、
        /// ラジアルパペット・パラメータ・Merge Animator をそろえる。
        /// </summary>
        internal static void Create(FeatureContext ctx, string label, float defaultValue, string undoName)
        {
            var avatar = ctx.Avatar;
            if (!TryFind(avatar, out var existing))
                throw new System.InvalidOperationException(L10n.Tr("light.slider.conflict"));
            var controller = BuildController(avatar);
            // アセットの保存中にもエディタのコールバックが走り得るので、更新直前にもう一度調べる。
            if (!TryFind(avatar, out var go) || !ReferenceEquals(go, existing))
                throw new System.InvalidOperationException(L10n.Tr("light.slider.conflict"));
            if (go != null)
            {
                // 作り直しで変更するのは初期値と参照先だけ。ラベルやメニューの設定を作り直さない。
                var settings = go.GetComponent<ModularAvatarParameters>();
                var animator = go.GetComponent<ModularAvatarMergeAnimator>();
                Undo.RecordObject(settings, undoName);
                Undo.RecordObject(animator, undoName);
                var config = settings.parameters[0];
                config.defaultValue = Mathf.Clamp01(defaultValue);
                settings.parameters[0] = config;
                animator.animator = controller;
                MarkChanged(settings);
                MarkChanged(animator);
                return;
            }

            go = new GameObject(ObjectName);
            Undo.RegisterCreatedObjectUndo(go, undoName);
            go.transform.SetParent(avatar.transform, false);
            ctx.NoteCreated(go);

            var installer = Undo.AddComponent<ModularAvatarMenuInstaller>(go);
            var item = Undo.AddComponent<ModularAvatarMenuItem>(go);
            var parameters = Undo.AddComponent<ModularAvatarParameters>(go);
            var merge = Undo.AddComponent<ModularAvatarMergeAnimator>(go);

            item.Control = new VRCExpressionsMenu.Control
            {
                name = label,
                type = VRCExpressionsMenu.Control.ControlType.RadialPuppet,
                subParameters = new[]
                {
                    new VRCExpressionsMenu.Control.Parameter { name = Parameter },
                },
            };
            item.label = label;
            item.isSynced = true;
            item.isSaved = true;

            parameters.parameters = new List<ParameterConfig>
            {
                new ParameterConfig
                {
                    nameOrPrefix = Parameter,
                    syncType = ParameterSyncType.Float,
                    defaultValue = Mathf.Clamp01(defaultValue),
                    saved = true,
                    hasExplicitDefaultValue = true,
                },
            };

            merge.animator = controller;
            merge.layerType = VRCAvatarDescriptor.AnimLayerType.FX;
            merge.pathMode = MergeAnimatorPathMode.Absolute;
            merge.matchAvatarWriteDefaults = true;
            merge.deleteAttachedAnimator = false;

            MarkChanged(installer);
            MarkChanged(item);
            MarkChanged(parameters);
            MarkChanged(merge);
        }

        /// <summary>メニュー用オブジェクトを消す。生成したアセットのファイルはそのまま残す。</summary>
        internal static void Remove(VRCAvatarDescriptor avatar, string undoName)
        {
            var go = Find(avatar);
            if (go != null) Undo.DestroyObjectImmediate(go);
        }

        // ---------------------------------------------------------------- 部品

        private static bool HasLilToon(Renderer renderer)
        {
            if (renderer == null) return false;
            var materials = renderer.sharedMaterials;
            if (materials == null) return false;
            foreach (var material in materials)
            {
                if (material != null && material.HasProperty(LilToonMarker)) return true;
            }

            return false;
        }

        private static void MarkChanged(Component component)
        {
            PrefabUtility.RecordPrefabInstancePropertyModifications(component);
            EditorUtility.SetDirty(component);
        }
    }
}
#endif
