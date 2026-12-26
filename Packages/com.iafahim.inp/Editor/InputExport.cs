using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Inp.Export;
using UnityEditor;
using UnityEngine;

namespace Inp.UnityHost.Editor
{
    public static class InputExport
    {
        [MenuItem("Tools/inp/Export input JSON")]
        static void Export()
        {
            try
            {
                RequireSelection(out var program, out var profile);
                string path = EditorUtility.SaveFilePanel("Export input JSON", "", program.name, "json");
                Write(path, program, profile);
            }
            catch (Exception error)
            {
                EditorUtility.DisplayDialog("Input export failed", error.Message, "OK");
            }
        }

        public static bool CanExport => TrySelection(out _, out _);

        static bool TrySelection(out InputProgram program, out InputBindings profile)
        {
            program = null;
            profile = null;
            foreach (var selected in Selection.objects)
            {
                if (selected is InputProgram moves && program == null) program = moves;
                else if (selected is InputBindings bindings && profile == null) profile = bindings;
                else return false;
            }
            return program != null;
        }

        static void RequireSelection(out InputProgram program, out InputBindings profile)
        {
            if (!TrySelection(out program, out profile))
                throw new InvalidOperationException("Select one input program and optionally one action bindings asset.");
        }

        public static void Write(string directory)
        {
            RequireSelection(out var program, out var profile);
            if (!Directory.Exists(directory) || Directory.EnumerateFileSystemEntries(directory).Any())
                throw new ArgumentException("Supply an existing empty directory for the input export.");
            Write(Path.Combine(directory, "input.json"), program, profile);
        }

        public static void Write(string path, InputProgram program, InputBindings profile = null)
        {
            if (string.IsNullOrEmpty(path)) return;
            if (!string.Equals(Path.GetExtension(path), ".json", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Choose a .json file.");
            if (program == null) throw new ArgumentException("Assign an input program.");
            string error = program.Validate();
            if (error != null) throw new InvalidOperationException(error);
            if (program.Mode > ClockMode.External) throw new InvalidOperationException("Select a valid clock mode.");

            var steps = new List<Step>();
            var checks = new InputDocument.Check[program.Checks.Length];
            for (int i = 0; i < checks.Length; i++)
            {
                var check = program.Checks[i];
                Rule rule = check.Rule;
                rule.FirstStep = steps.Count;
                rule.StepCount = check.Sequence.Length;
                steps.AddRange(check.Sequence);
                checks[i] = new InputDocument.Check { Name = check.Name ?? "", Rule = rule };
            }
            var document = new InputDocument
            {
                Version = 1,
                Limits = program.Limits,
                QueueCapacity = program.QueueCapacity,
                Mode = (byte)program.Mode,
                Routes = Array.ConvertAll(program.Routes, route => new InputDocument.Route
                {
                    RouteIndex = route.Route, Seat = route.Seat, Generation = route.Generation,
                    Target = route.Target, TargetGeneration = route.TargetGeneration
                }),
                Checks = checks,
                Steps = steps.ToArray(),
                Blocks = program.Blocks,
                Bindings = MapBindings(profile, program.Limits.Actions)
            };
            string json = JsonUtility.ToJson(document, true);
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temporary, json, new UTF8Encoding(false, true));
                if (File.Exists(path)) File.Replace(temporary, path, null);
                else File.Move(temporary, path);
            }
            finally
            {
                if (File.Exists(temporary)) File.Delete(temporary);
            }
        }

        static InputDocument.Binding[] MapBindings(InputBindings profile, int actions)
        {
            if (profile == null) return Array.Empty<InputDocument.Binding>();
            string error = profile.Validate(actions);
            if (error != null) throw new InvalidOperationException(error);
            return Array.ConvertAll(profile.Bindings, binding =>
            {
                var source = binding.Source.action;
                if (binding.Shape > InputShape.PointerDelta || source.id == Guid.Empty)
                    throw new InvalidOperationException($"Action {binding.Action} needs a valid shape and source ID.");
                return new InputDocument.Binding
                {
                    SourceId = source.id.ToString("D"), Map = source.actionMap.name, Source = source.name,
                    Action = binding.Action, Shape = (byte)binding.Shape, Units = binding.Units, Contact = binding.Contact
                };
            });
        }
    }
}
