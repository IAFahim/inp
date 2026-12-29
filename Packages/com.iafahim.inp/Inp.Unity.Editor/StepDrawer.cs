using UnityEditor;
using UnityEngine;

namespace Inp.UnityHost.Editor
{
    [CustomPropertyDrawer(typeof(Step))]
    public sealed class StepDrawer : PropertyDrawer
    {
        static float Line => EditorGUIUtility.singleLineHeight + EditorGUIUtility.standardVerticalSpacing;

        public override float GetPropertyHeight(SerializedProperty property, GUIContent label)
            => Line * Draw(default, property.Copy(), false);

        public override void OnGUI(Rect position, SerializedProperty property, GUIContent label)
        {
            EditorGUI.BeginProperty(position, label, property);
            Draw(position, property.Copy(), true);
            EditorGUI.EndProperty();
        }

        static int Draw(Rect line, SerializedProperty data, bool draw)
        {
            line.height = EditorGUIUtility.singleLineHeight;
            int rows = 1;
            var kind = (StepKind)data.FindPropertyRelative("Kind").intValue;
            int action = data.FindPropertyRelative("Action").intValue;
            if (draw) data.isExpanded = EditorGUI.Foldout(line, data.isExpanded, $"{ObjectNames.NicifyVariableName(kind.ToString())}   /   Action {action}", true);
            if (!data.isExpanded) return rows;
            if (draw) EditorGUI.indentLevel++;
            void Field(string name, string caption)
            {
                rows++;
                if (!draw) return;
                line.y += Line;
                EditorGUI.PropertyField(line, data.FindPropertyRelative(name), new GUIContent(caption));
            }
            Field("Kind", "Check");
            Field("Action", "Action ID");
            if (kind == StepKind.Chord) Field("Qualifier", "Held action ID");
            if (kind == StepKind.Value || kind == StepKind.Cross || kind == StepKind.Moved)
            {
                Field("Axis", "Component");
                Field("Min", "Minimum value");
                Field("Max", "Maximum value");
            }
            else if (kind == StepKind.Quiet) Field("Min", "Quiet ticks");
            else if (kind == StepKind.Chord || kind == StepKind.Hold || kind == StepKind.Release || kind == StepKind.Tap)
            {
                Field("Min", "Minimum ticks");
                Field("Max", kind == StepKind.Tap ? "Maximum ticks" : "Maximum ticks (0 = unlimited)");
            }
            var flags = data.FindPropertyRelative("Flags");
            bool Toggle(StepFlags flag, string caption)
            {
                rows++;
                int bit = (int)flag;
                bool active = (flags.intValue & bit) != 0;
                if (!draw) return active;
                line.y += Line;
                bool selected = EditorGUI.Toggle(line, caption, active);
                if (active != selected) flags.intValue = selected ? flags.intValue | bit : flags.intValue & ~bit;
                return selected;
            }
            if (Toggle(StepFlags.Contact, "Filter by contact")) Field("Contact", "Contact ID");
            if (kind == StepKind.Hold || kind == StepKind.Value || kind == StepKind.Quiet)
                Toggle(StepFlags.Negated, "Invert condition");
            else
            {
                if (Toggle(StepFlags.Strict, "Require adjacent events")) Toggle(StepFlags.PressOnly, "Ignore non-presses");
                else if (draw && (flags.intValue & (int)StepFlags.PressOnly) != 0) flags.intValue &= ~(int)StepFlags.PressOnly;
                if (Toggle(StepFlags.Gap, "Limit gap from previous step"))
                {
                    Field("MinGap", "Minimum gap in ticks");
                    Field("MaxGap", "Maximum gap in ticks");
                }
                if (Toggle(StepFlags.Span, "Limit total sequence time")) Field("MaxSpan", "Maximum span in ticks");
            }
            if (draw) EditorGUI.indentLevel--;
            return rows;
        }
    }
}
