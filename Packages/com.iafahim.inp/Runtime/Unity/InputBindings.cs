using System;
using UnityEngine;
using UnityEngine.InputSystem;

namespace Inp.UnityHost
{
    public enum InputShape : byte { Button, Pulse, Scalar, Vector2, Vector3, Rotation, PointerDelta }

    [Serializable]
    public struct ActionBinding
    {
        public InputActionReference Source;
        public ushort Action;
        public InputShape Shape;
        [Tooltip("Zero maps the normalized range to ±32767. A positive number specifies integer units per source unit.")]
        [Min(0)] public int Units;
        [Tooltip("Optional contact identifier. Give simultaneous contacts separate action slots.")]
        public uint Contact;
    }

    [CreateAssetMenu(menuName = "inp/Action bindings")]
    public sealed class InputBindings : ScriptableObject
    {
        public ActionBinding[] Bindings = Array.Empty<ActionBinding>();

        public string Validate(int actions)
        {
            if (Bindings == null || Bindings.Length == 0) return "Add an action binding.";
            for (int i = 0; i < Bindings.Length; i++)
            {
                ActionBinding entry = Bindings[i];
                if (entry.Source == null || entry.Source.action == null || entry.Source.action.actionMap?.asset == null)
                    return $"Binding {i} needs an action from an input action asset.";
                if (entry.Action >= actions || entry.Units < 0) return $"Binding {i} has an invalid action index or scale.";
                if (entry.Shape == InputShape.Button && entry.Source.action.type != InputActionType.Button)
                    return $"Binding {i} needs a Button action for press and release.";
                for (int j = 0; j < i; j++)
                    if (Bindings[j].Action == entry.Action) return $"Two bindings write action {entry.Action}. Combine controls on the source action.";
            }
            return null;
        }
    }
}
