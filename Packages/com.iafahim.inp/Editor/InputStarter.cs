using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.InputSystem;
using Object = UnityEngine.Object;

namespace Inp.UnityHost.Editor
{
    public static class InputStarter
    {
        [MenuItem("GameObject/inp/Input session", false, 10)]
        public static void AddSession(MenuCommand command)
        {
            Create("Assets/Input Starter", out var program, out var profile);
            var root = new GameObject("Input session");
            GameObjectUtility.SetParentAndAlign(root, command.context as GameObject);
            var session = root.AddComponent<InputSession>();
            session.Program = program;
            var seat = root.AddComponent<InputSeat>();
            seat.Session = session;
            seat.Profile = profile;
            Undo.RegisterCreatedObjectUndo(root, "Add input session");
            Selection.activeObject = root;
        }

        [MenuItem("GameObject/inp/Input session", true)]
        static bool CanAddSession() => !EditorApplication.isPlayingOrWillChangePlaymode;

        [MenuItem("Tools/inp/Create starter controls")]
        public static void CreateStarter()
        {
            Create("Assets/Input Starter", out var program, out _);
            Selection.activeObject = program;
            EditorGUIUtility.PingObject(program);
        }

        public static void Create(string folder, out InputProgram program, out InputBindings bindings)
        {
            if (!AssetDatabase.IsValidFolder(folder))
            {
                if (Path.GetDirectoryName(folder) != "Assets" ||
                    string.IsNullOrEmpty(AssetDatabase.CreateFolder("Assets", Path.GetFileName(folder))))
                    throw new InvalidOperationException("Choose an existing asset folder or a folder directly under Assets.");
            }

            string controlsPath = folder + "/Controls.inputactions";
            string bindingsPath = folder + "/Bindings.asset";
            string programPath = folder + "/Moves.asset";
            string[] names = { "Light", "Heavy", "Guard", "Switch", "Clear", "Block", "Assist" };
            if (!File.Exists(controlsPath))
            {
                var controls = ScriptableObject.CreateInstance<InputActionAsset>();
                try
                {
                    string[] keys = { "j", "k", "leftShift", "c", "x", "b", "p" };
                    string[] pads = { "buttonWest", "buttonNorth", "leftShoulder", "rightShoulder", "dpad/down", "dpad/left", "dpad/up" };
                    var map = controls.AddActionMap("Gameplay");
                    for (int i = 0; i < names.Length; i++)
                    {
                        var action = map.AddAction(names[i], InputActionType.Button);
                        action.AddBinding("<Keyboard>/" + keys[i]);
                        action.AddBinding("<Gamepad>/" + pads[i]);
                    }
                    File.WriteAllText(controlsPath, controls.ToJson());
                }
                finally { Object.DestroyImmediate(controls); }
                AssetDatabase.ImportAsset(controlsPath, ImportAssetOptions.ForceSynchronousImport);
            }
            bindings = AssetDatabase.LoadAssetAtPath<InputBindings>(bindingsPath);
            if (bindings == null)
            {
                if (File.Exists(bindingsPath)) throw new InvalidOperationException("Resolve the existing asset at " + bindingsPath);
                var references = AssetDatabase.LoadAllAssetsAtPath(controlsPath).OfType<InputActionReference>().ToArray();
                var mappings = new ActionBinding[names.Length];
                for (ushort i = 0; i < names.Length; i++)
                {
                    string name = names[i];
                    var source = references.FirstOrDefault(x => x.action != null && x.action.name == name && x.action.actionMap.name == "Gameplay");
                    if (!source) throw new InvalidOperationException($"Missing Gameplay/{name} in {controlsPath}. Restore the action or assign Bindings manually.");
                    mappings[i] = new ActionBinding { Action = i, Source = source, Shape = InputShape.Button };
                }
                bindings = ScriptableObject.CreateInstance<InputBindings>();
                bindings.Bindings = mappings;
                AssetDatabase.CreateAsset(bindings, bindingsPath);
            }
            program = AssetDatabase.LoadAssetAtPath<InputProgram>(programPath);
            if (program == null)
            {
                if (File.Exists(programPath)) throw new InvalidOperationException("Resolve the existing asset at " + programPath);
                program = ScriptableObject.CreateInstance<InputProgram>();
                StarterMoves.Configure(program);
                AssetDatabase.CreateAsset(program, programPath);
            }
            AssetDatabase.SaveAssets();
            string error = program.Validate() ?? bindings.Validate(program.Limits.Actions);
            if (error != null) throw new InvalidOperationException(error);
        }
    }
}
