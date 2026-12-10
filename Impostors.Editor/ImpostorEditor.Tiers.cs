using Impostors.Data;
using UnityEditor;
using UnityEngine;

namespace Impostors.Editor
{
    /// <summary>
    /// The impostor tier bar (<see cref="ImpostorTier"/>): like a LODGroup's, from the screen height where the impostor
    /// replaces the last mesh LOD down to nothing, with the Medium and Low transitions as draggable dividers. A finished
    /// edit rebakes the strip rows for the new ranges and refreshes the tier materials (<see cref="ImpostorTiers"/>).
    /// </summary>
    public sealed partial class ImpostorEditor
    {
        private const string TIERS_LABEL = "Impostor tiers";
        private const string MEDIUM_LABEL = "Medium below (%)";
        private const string LOW_LABEL = "Low (quad) below (%)";
        private const string TIERS_OUTDATED = "The strip rows or tier materials are outdated for these transitions.";
        private const string TIERS_SAVE = "Save the prefab to apply the tier transitions.";
        private const string UPDATE_TIERS = "Update tiers";
        private const float BAR_HEIGHT = 30;
        private const float HANDLE_WIDTH = 8;

        private static readonly Color MeshColor = new(.36f, .36f, .36f);
        private static readonly Color[] TierColors = { new(.24f, .47f, .29f), new(.25f, .40f, .55f), new(.50f, .38f, .22f) };
        private static readonly string[] TierNames = { "High", "Medium", "Low (quad)" };

        private int _draggedDivider = -1;
        private bool _tiersPending;

        private void DrawTiers(Impostor component, bool canEdit)
        {
            EditorGUILayout.Space();
            EditorGUILayout.LabelField(TIERS_LABEL, EditorStyles.boldLabel);
            float start = ImpostorStart(component);
            Vector2 heights = ImpostorTiers.Heights(component);
            Rect bar = GUILayoutUtility.GetRect(0, BAR_HEIGHT, GUILayout.ExpandWidth(true));
            DrawBar(bar, start, heights);
            Vector2 edited = DragDividers(bar, heights);

            EditorGUI.BeginChangeCheck();
            float medium = EditorGUILayout.Slider(MEDIUM_LABEL, edited.x * 100, 0, 100) / 100;
            float low = EditorGUILayout.Slider(LOW_LABEL, Mathf.Min(edited.y, medium) * 100, 0, medium * 100) / 100;
            bool fieldsChanged = EditorGUI.EndChangeCheck();
            if (fieldsChanged || edited != heights)
            {
                Undo.RecordObject(component, TIERS_LABEL);
                component.MediumScreenHeight = medium;
                component.LowScreenHeight = Mathf.Min(low, medium);
                EditorUtility.SetDirty(component);
                _tiersPending = true;
            }

            bool outdated = ImpostorTiers.NeedsUpdate(component);
            if (!canEdit)
            {
                if (outdated)
                {
                    EditorGUILayout.HelpBox(TIERS_SAVE, MessageType.Info);
                }

                return;
            }

            // Rebake once the drag or slider edit is finished, not at every step of it.
            bool editing = _draggedDivider >= 0 || GUIUtility.hotControl != 0;
            if (_tiersPending && !editing && outdated && !IsBaking)
            {
                _tiersPending = false;
                EditorApplication.delayCall += () => ApplyTiers(component);
            }
            else if (outdated && !_tiersPending)
            {
                EditorGUILayout.HelpBox(TIERS_OUTDATED, MessageType.Warning);
                using (new EditorGUI.DisabledScope(IsBaking))
                {
                    if (GUILayout.Button(UPDATE_TIERS))
                    {
                        EditorApplication.delayCall += () => ApplyTiers(component);
                    }
                }
            }
        }

        private static void ApplyTiers(Impostor component)
        {
            if (!component)
            {
                return;
            }

            try
            {
                if (PrefabUtility.IsPartOfPrefabAsset(component))
                {
                    AssetDatabase.SaveAssetIfDirty(component.gameObject);
                }

                ImpostorTiers.Apply(component);
            }
            catch (System.Exception exception)
            {
                Debug.LogException(exception, component);
            }
        }

        /// <summary>The screen height where the impostor replaces the last mesh LOD, 1 without mesh LODs.</summary>
        private static float ImpostorStart(Impostor component)
        {
            ImpostorLodData profile = component.Definition ? component.Definition.LodData : null;
            if (profile?.MeshLevels is { Length: > 0 })
            {
                return Mathf.Clamp01(profile.MeshLevels[^1].TransitionScreenHeight);
            }

            LODGroup group = component.GetComponentInChildren<LODGroup>(true);
            LOD[] lods = group ? group.GetLODs() : null;
            return lods is { Length: > 0 } ? Mathf.Clamp01(lods[^1].screenRelativeTransitionHeight) : 1;
        }

        // Screen heights shrink fast with distance, so the bar spaces them by their square root, which keeps the Low tier's
        // few percent visible.
        private static float ToBar(Rect bar, float height) => bar.x + (1 - Mathf.Sqrt(Mathf.Clamp01(height))) * bar.width;

        private static float FromBar(Rect bar, float x)
        {
            float t = 1 - Mathf.Clamp01((x - bar.x) / bar.width);
            return t * t;
        }

        private static void DrawBar(Rect bar, float start, Vector2 heights)
        {
            if (Event.current.type != EventType.Repaint)
            {
                return;
            }

            float[] bounds = { start, Mathf.Min(heights.x, start), Mathf.Min(heights.y, start), 0 };
            DrawSegment(bar, 1, start, MeshColor, "Mesh LODs");
            for (int tier = 0; tier < 3; tier++)
            {
                DrawSegment(bar, bounds[tier], bounds[tier + 1], TierColors[tier],
                    $"{TierNames[tier]}\n{bounds[tier] * 100:0.#}%");
            }

            for (int divider = 0; divider < 2; divider++)
            {
                float x = ToBar(bar, heights[divider]);
                EditorGUI.DrawRect(new Rect(x - 1, bar.y, 2, bar.height), Color.white);
            }
        }

        private static void DrawSegment(Rect bar, float from, float to, Color color, string label)
        {
            float left = ToBar(bar, from), right = ToBar(bar, to);
            if (right - left < 1)
            {
                return;
            }

            var rect = new Rect(left, bar.y, right - left, bar.height);
            EditorGUI.DrawRect(rect, color);
            var style = new GUIStyle(EditorStyles.miniLabel) { alignment = TextAnchor.MiddleCenter, normal = { textColor = Color.white } };
            GUI.Label(rect, label, style);
        }

        private Vector2 DragDividers(Rect bar, Vector2 heights)
        {
            int control = GUIUtility.GetControlID(FocusType.Passive);
            Event current = Event.current;
            for (int divider = 0; divider < 2; divider++)
            {
                var handle = new Rect(ToBar(bar, heights[divider]) - HANDLE_WIDTH * .5f, bar.y, HANDLE_WIDTH, bar.height);
                EditorGUIUtility.AddCursorRect(handle, MouseCursor.ResizeHorizontal);
                if (current.type == EventType.MouseDown && current.button == 0 && handle.Contains(current.mousePosition))
                {
                    _draggedDivider = divider;
                    GUIUtility.hotControl = control;
                    current.Use();
                }
            }

            if (_draggedDivider < 0 || GUIUtility.hotControl != control)
            {
                _draggedDivider = -1;
                return heights;
            }

            if (current.type == EventType.MouseDrag)
            {
                float height = FromBar(bar, current.mousePosition.x);
                heights[_draggedDivider] = _draggedDivider == 0 ? Mathf.Max(height, heights.y) : Mathf.Min(height, heights.x);
                current.Use();
            }
            else if (current.type == EventType.MouseUp)
            {
                _draggedDivider = -1;
                GUIUtility.hotControl = 0;
                current.Use();
            }

            return heights;
        }
    }
}
