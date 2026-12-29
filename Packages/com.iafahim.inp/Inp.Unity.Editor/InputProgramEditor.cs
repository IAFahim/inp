using UnityEditor;
using UnityEngine;
using System.Linq;

namespace Inp.UnityHost.Editor
{
    [CustomEditor(typeof(InputProgram))]
    public sealed class InputProgramEditor : UnityEditor.Editor
    {
        public override void OnInspectorGUI()
        {
            EditorGUILayout.HelpBox("Seat and action numbers begin at 0. Generations begin at 1. Use route −1 for all routes. Start is inclusive, End is exclusive and 0 leaves the window open. Window 0 uses absolute ticks. Checks sharing a slot across different windows must stay disjoint at runtime.", MessageType.Info);
            DrawDefaultInspector();
            var program = (InputProgram)target;
            string error = program.Validate();
            if (error != null) EditorGUILayout.HelpBox(error, MessageType.Error);
            else
            {
                EditorGUILayout.LabelField("Simulation memory", EditorUtility.FormatBytes(World.Bytes(program.Limits)));
                EditorGUILayout.LabelField("Checks in priority order", EditorStyles.boldLabel);
                foreach (var check in program.Checks.OrderBy(x => x.Rule.Priority).ThenBy(x => x.Rule.Slot))
                {
                    string text = string.Join(" → ", System.Array.ConvertAll(check.Sequence, Describe));
                    string title = string.IsNullOrEmpty(check.Name) ? $"#{check.Rule.Id}" : check.Name;
                    string gate = check.Rule.Window == 0 ? "" : $"   Window {check.Rule.Window}";
                    EditorGUILayout.LabelField($"{title}    {text}   →   {check.Rule.Outcome} {check.Rule.Argument}{gate}", EditorStyles.wordWrappedLabel);
                }
            }
        }

        static string Describe(Step step)
        {
            if (step.Kind == StepKind.Chord) return $"hold {step.Qualifier} + press {step.Action}";
            string label = $"{step.Kind} {step.Action}";
            if ((step.Flags & StepFlags.Negated) != 0) label = "Exclude " + label;
            if ((step.Flags & StepFlags.Gap) != 0) label += $" (gap {step.MinGap}–{step.MaxGap} ticks)";
            if ((step.Flags & StepFlags.Span) != 0) label += $" (span ≤ {step.MaxSpan} ticks)";
            return label;
        }
    }

    [CustomPropertyDrawer(typeof(Rule))]
    public sealed class RuleDrawer : PropertyDrawer
    {
        public override float GetPropertyHeight(SerializedProperty property, GUIContent label)
        {
            float line = EditorGUIUtility.singleLineHeight + EditorGUIUtility.standardVerticalSpacing;
            if (!property.isExpanded) return line;
            int count = 1;
            foreach (SerializedProperty child in property)
                if (child.name != "FirstStep" && child.name != "StepCount") count++;
            return count * line;
        }

        public override void OnGUI(Rect area, SerializedProperty property, GUIContent label)
        {
            EditorGUI.BeginProperty(area, label, property);
            area.height = EditorGUIUtility.singleLineHeight;
            property.isExpanded = EditorGUI.Foldout(area, property.isExpanded, label, true);
            if (property.isExpanded)
            {
                EditorGUI.indentLevel++;
                foreach (SerializedProperty child in property)
                {
                    if (child.name == "FirstStep" || child.name == "StepCount") continue;
                    area.y += area.height + EditorGUIUtility.standardVerticalSpacing;
                    EditorGUI.PropertyField(area, child);
                }
                EditorGUI.indentLevel--;
            }
            EditorGUI.EndProperty();
        }
    }

    [CustomEditor(typeof(InputBindings))]
    public sealed class InputBindingsEditor : UnityEditor.Editor
    {
        public override void OnInspectorGUI()
        {
            DrawDefaultInspector();
            string error = ((InputBindings)target).Validate(65536);
            if (error != null) EditorGUILayout.HelpBox(error, MessageType.Error);
        }
    }
}
