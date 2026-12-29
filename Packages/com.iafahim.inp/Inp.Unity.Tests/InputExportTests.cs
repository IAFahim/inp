using System;
using System.IO;
using Inp.Export;
using Inp.UnityHost.Editor;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.InputSystem;
using Object = UnityEngine.Object;

namespace Inp.UnityHost.Tests
{
    public sealed class InputExportTests
    {
        [Test]
        public void WinningProviderTieProtectsExistingExport()
        {
            var program = ScriptableObject.CreateInstance<InputProgram>();
            string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
            try
            {
                program.Routes = new[] { new RouteBinding { Generation = 1, TargetGeneration = 1 } };
                Block down = new Block { Kind = BlockKind.Provide, Value = Sample.Button(0, true) };
                Block up = new Block { Kind = BlockKind.Provide, Value = Sample.Button(0, false), Priority = 1 };
                program.Blocks = new[] { down, up };
                Assert.IsNull(program.Validate());
                InputExport.Write(path, program);
                byte[] original = File.ReadAllBytes(path);
                program.Blocks[1].Priority = 0;
                StringAssert.Contains("Providers 0 and 1", program.Validate());
                Assert.Throws<InvalidOperationException>(() => InputExport.Write(path, program));
                CollectionAssert.AreEqual(original, File.ReadAllBytes(path));

                program.Blocks[0].End = 2;
                program.Blocks[1].Start = 2;
                Assert.IsNull(program.Validate());
                program.Blocks[0].End = 0;
                program.Blocks[0].Route = -1;
                program.Blocks[0].Action = -1;
                program.Blocks[1].Window = 8;
                StringAssert.Contains("window 8 at offset 2", program.Validate());
                program.Blocks[0].End = 2;
                Assert.IsNull(program.Validate());
                program.Blocks[0].Window = 8;
                Assert.IsNull(program.Validate());
                program.Blocks[0].End = 0;
                Assert.IsNotNull(program.Validate());
                program.Blocks[1].Value = Sample.Button(1, false);
                Assert.IsNull(program.Validate());
            }
            finally
            {
                File.Delete(path);
                Object.DestroyImmediate(program);
            }
        }

        [Test]
        public void WindowedProviderMeetsAbsoluteStartInsideItsRange()
        {
            var program = ScriptableObject.CreateInstance<InputProgram>();
            try
            {
                program.Routes = new[] { new RouteBinding { Generation = 1, TargetGeneration = 1 } };
                Block relative = new Block
                {
                    Kind = BlockKind.Provide, Window = 8, End = 10, Value = Sample.Button(0, true)
                };
                Block absolute = new Block
                {
                    Kind = BlockKind.Provide, Route = -1, Start = 5, Value = Sample.Button(0, false)
                };
                program.Blocks = new[] { relative, absolute };
                StringAssert.Contains("window 8 at offset 5", program.Validate());
                program.Blocks[1].Start = 10;
                Assert.IsNull(program.Validate());
                program.Blocks[1].Start = 5;
                program.Blocks[1].Priority = 1;
                Assert.IsNull(program.Validate());
                program.Blocks[1].Priority = 0;
                program.Blocks[1].End = 10;
                Assert.IsNull(program.Validate());
                program.Blocks[1].End = long.MaxValue;
                StringAssert.Contains("window 8 at offset 5", program.Validate());

                Block winner = relative;
                winner.Priority = -1;
                winner.Start = 5;
                program.Blocks = new[] { absolute, relative, winner };
                Assert.IsNull(program.Validate());
                program.Blocks[2].End = 7;
                StringAssert.Contains("window 8 at offset 7", program.Validate());
                program.Blocks[2].End = 10;
                program.Blocks[2].Start = 6;
                StringAssert.Contains("window 8 at offset 5", program.Validate());
                program.Blocks[2].Window = 0;
                Assert.IsNull(program.Validate());
                program.Blocks[2].Start = 0;
                program.Blocks[2].End = 7;
                StringAssert.Contains("window 8 at offset 7", program.Validate());
                program.Blocks[2].End = 5;
                StringAssert.Contains("window 8 at offset 5", program.Validate());
            }
            finally
            {
                Object.DestroyImmediate(program);
            }
        }

        [TestCase(0L, 3L, 0L, 5L)]
        [TestCase(0L, 10L, 5L, 20L)]
        [TestCase(7L, 10L, 5L, 20L)]
        [TestCase(int.MaxValue, 2147483649L, int.MaxValue, 2147483650L)]
        [TestCase(long.MaxValue - 2, long.MaxValue, 0L, long.MaxValue - 1)]
        public void AbsoluteChainCoversEveryWindowOrigin(long start, long end, long first, long split)
        {
            var program = ScriptableObject.CreateInstance<InputProgram>();
            try
            {
                program.Limits.Routes = 2;
                program.Routes = new[]
                {
                    new RouteBinding { Generation = 1, TargetGeneration = 1 },
                    new RouteBinding { Route = 1, Generation = 1, TargetGeneration = 1 }
                };
                Block relative = new Block { Kind = BlockKind.Provide, Window = 8, Start = start, End = end };
                Block early = new Block { Kind = BlockKind.Provide, Start = first, End = split };
                Block late = new Block { Kind = BlockKind.Provide, Start = split, End = long.MaxValue };
                program.Blocks = new[] { relative, early, late };
                StringAssert.Contains($"window 8 at offset {Math.Max(start, first)}", program.Validate());
                program.Blocks[2].Route = 1;
                Assert.IsNull(program.Validate());
                program.Blocks[2].Route = 0;
                program.Blocks[2].Priority = -1;
                Assert.IsNull(program.Validate());
                program.Blocks[2].Priority = 0;
                program.Blocks[2].Start = split + 1;
                program.Blocks[2].End = 0;
                Assert.IsNull(program.Validate());
                program.Blocks[2].Start = split;
                Assert.IsNotNull(program.Validate());
            }
            finally
            {
                Object.DestroyImmediate(program);
            }
        }

        [Test]
        public void AbsoluteWinnerExpiryRevealsWindowTieAfterReconfiguration()
        {
            var program = ScriptableObject.CreateInstance<InputProgram>();
            string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
            try
            {
                program.Routes = new[] { new RouteBinding { Generation = 1, TargetGeneration = 1 } };
                Block relative = new Block { Kind = BlockKind.Provide, Window = 8, End = 10, Value = Sample.Button(0, true) };
                Block other = relative;
                other.Value = Sample.Button(0, false);
                Block winner = new Block { Kind = BlockKind.Provide, Route = -1, Priority = -1, End = 10 };
                program.Blocks = new[] { relative, other, winner };
                InputExport.Write(path, program);
                byte[] original = File.ReadAllBytes(path);
                program.Blocks[2].End = 1;
                StringAssert.Contains("window 8 at offset 1", program.Validate());
                Assert.Throws<InvalidOperationException>(() => InputExport.Write(path, program));
                CollectionAssert.AreEqual(original, File.ReadAllBytes(path));

                program.Blocks[1].Window = 0;
                program.Blocks[1].Start = 5;
                program.Blocks[1].End = 0;
                program.Blocks[2].Start = 5;
                program.Blocks[2].End = 6;
                StringAssert.Contains("window 8 at offset 6", program.Validate());
                program.Blocks[2].End = 0;
                Assert.IsNull(program.Validate());
                program.Blocks[2].Window = 8;
                program.Blocks[2].End = 6;
                StringAssert.Contains("window 8 at offset 6", program.Validate());
                program.Blocks[1].End = 6;
                Assert.IsNull(program.Validate());
            }
            finally
            {
                File.Delete(path);
                Object.DestroyImmediate(program);
            }
        }

        [Test]
        public void SlotOverlapRequiresSharedWindowOrigin()
        {
            var program = ScriptableObject.CreateInstance<InputProgram>();
            string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
            try
            {
                Configure(program);
                program.Checks[0].Rule.End = 1;
                program.Checks[1].Rule.Slot = 0;
                program.Checks[1].Rule.End = 1;
                Assert.IsNull(program.Validate());
                InputExport.Write(path, program);
                var document = JsonUtility.FromJson<InputDocument>(File.ReadAllText(path));
                Assert.AreEqual(0u, document.Checks[0].Rule.Window);
                Assert.AreEqual(8u, document.Checks[1].Rule.Window);
                program.Checks[0].Rule.Window = 8;
                Assert.IsNotNull(program.Validate());
                Assert.Throws<InvalidOperationException>(() => InputExport.Write(path, program));
                program.Checks[0].Rule.Start = 1;
                program.Checks[0].Rule.End = 2;
                Assert.IsNull(program.Validate());
            }
            finally
            {
                File.Delete(path);
                Object.DestroyImmediate(program);
            }
        }

        [Test]
        public void ExportMatchesPortableComboAndKeepsAuthoredOffsets()
        {
            var program = ScriptableObject.CreateInstance<InputProgram>();
            var profile = ScriptableObject.CreateInstance<InputBindings>();
            var asset = ScriptableObject.CreateInstance<InputActionAsset>();
            string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
            try
            {
                var map = asset.AddActionMap("Fight");
                var light = InputActionReference.Create(map.AddAction("Light", InputActionType.Button));
                var heavy = InputActionReference.Create(map.AddAction("Heavy", InputActionType.Button));
                profile.Bindings = new[]
                {
                    new ActionBinding { Source = light, Action = 2, Contact = 12 },
                    new ActionBinding { Source = heavy, Action = 1, Units = 100 }
                };
                Configure(program);
                InputExport.Write(path, program, profile);
                string json = File.ReadAllText(path);
                InputExport.Write(path, program, profile);
                Assert.AreEqual(json, File.ReadAllText(path));
                Assert.AreEqual(99, program.Checks[1].Rule.FirstStep);
                var actual = JsonUtility.FromJson<InputDocument>(json);
                using var ecs = new global::Unity.Entities.World("inp export");
                var manager = ecs.EntityManager;
                var entity = program.Create(manager);
                var rules = manager.GetBuffer<InputRule>(entity);
                var steps = manager.GetBuffer<InputStep>(entity);
                Assert.AreEqual(rules.Length, actual.Checks.Length);
                Assert.AreEqual(steps.Length, actual.Steps.Length);
                for (int i = 0; i < rules.Length; i++)
                    Assert.AreEqual(rules[i].Value, actual.Checks[i].Rule);
                for (int i = 0; i < steps.Length; i++)
                    Assert.AreEqual(steps[i].Value, actual.Steps[i]);

                Assert.AreEqual(light.action.id.ToString("D"), actual.Bindings[0].SourceId);
                Assert.AreEqual(heavy.action.id.ToString("D"), actual.Bindings[1].SourceId);
                string folder = UnityEditor.PackageManager.PackageInfo.FindForAssembly(GetType().Assembly).resolvedPath;
                string fixture = File.ReadAllText(Path.Combine(folder, "Inp.Unity.Tests/combo.json"));
                var expected = JsonUtility.FromJson<InputDocument>(fixture);
                for (int i = 0; i < actual.Bindings.Length; i++)
                    expected.Bindings[i].SourceId = actual.Bindings[i].SourceId;
                Assert.AreEqual(JsonUtility.ToJson(expected), JsonUtility.ToJson(actual));
            }
            finally
            {
                File.Delete(path);
                foreach (var binding in profile.Bindings) Object.DestroyImmediate(binding.Source);
                Object.DestroyImmediate(asset);
                Object.DestroyImmediate(profile);
                Object.DestroyImmediate(program);
            }
        }

        [Test]
        public void DirectoryExportRechecksSelectionAndMatchesManualFile()
        {
            var previous = Selection.objects;
            var program = ScriptableObject.CreateInstance<InputProgram>();
            var directory = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));
            string exported = Path.Combine(directory.FullName, "input.json");
            string manual = Path.Combine(directory.FullName, "manual.json");
            try
            {
                Configure(program);
                Selection.objects = new Object[] { program };
                Assert.IsTrue(InputExport.CanExport);
                Selection.objects = Array.Empty<Object>();
                Assert.IsFalse(InputExport.CanExport);
                Assert.Throws<InvalidOperationException>(() => InputExport.Write(directory.FullName));
                Assert.IsEmpty(directory.GetFiles());

                Selection.objects = new Object[] { program };
                InputExport.Write(directory.FullName);
                Assert.AreEqual(1, directory.GetFiles().Length);
                InputExport.Write(manual, program);
                CollectionAssert.AreEqual(File.ReadAllBytes(manual), File.ReadAllBytes(exported));
                Assert.Throws<ArgumentException>(() => InputExport.Write(directory.FullName));
            }
            finally
            {
                Selection.objects = previous;
                Object.DestroyImmediate(program);
                File.Delete(manual);
                File.Delete(exported);
                directory.Delete();
            }
        }

        static void Configure(InputProgram program)
        {
            program.Limits = new Config
            {
                Seats = 2, Routes = 2, Actions = 3, History = 32, Rules = 4, Signals = 8, HistoryTicks = 10
            };
            program.Mode = ClockMode.External;
            program.QueueCapacity = 40;
            program.Routes = new[]
            {
                new RouteBinding { Route = 1, Seat = 1, Generation = 3, Target = 42, TargetGeneration = 5 }
            };
            program.Checks = new[]
            {
                new InputCheck
                {
                    Name = "Light", Rule = new Rule { Route = -1, Id = 7, Fire = Fire.EachMatch },
                    Sequence = new[] { Step.Press(2) }
                },
                new InputCheck
                {
                    Name = "Rising strike",
                    Rule = new Rule
                    {
                        Route = 1, Id = 19, Slot = 2, FirstStep = 99, Lookback = 4, Priority = -1,
                        Window = 8, Consume = 1, Outcome = Outcome.Add, Argument = 17
                    },
                    Sequence = new[] { Step.Press(2), Step.Press(1).Within(2) }
                }
            };
            program.Blocks = new[]
            {
                new Block { Route = 1, Action = 1, Kind = BlockKind.Block, Start = 2, End = 3, Window = 8 }
            };
        }

        [Test]
        public void CancelAndInvalidAssetsPreserveDestination()
        {
            var program = ScriptableObject.CreateInstance<InputProgram>();
            var profile = ScriptableObject.CreateInstance<InputBindings>();
            string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
            try
            {
                Configure(program);
                program.Blocks = new[]
                {
                    new Block
                    {
                        Route = -1, Kind = BlockKind.Provide, Action = 2, Window = 4,
                        Value = new Sample { Action = 2, Phase = Phase.Value, X = -105, W = 23, Contact = uint.MaxValue }
                    }
                };
                InputExport.Write(path, program);
                string previous = File.ReadAllText(path);
                var document = JsonUtility.FromJson<InputDocument>(previous);
                Assert.IsEmpty(document.Bindings);
                Assert.AreEqual(program.Blocks[0], document.Blocks[0]);
                profile.Bindings = new ActionBinding[1];
                Assert.Throws<InvalidOperationException>(() => InputExport.Write(path, program, profile));
                program.Checks[1].Sequence[0].Action = 3;
                InputExport.Write("", program);
                Assert.Throws<InvalidOperationException>(() => InputExport.Write(path, program));
                Assert.AreEqual(previous, File.ReadAllText(path));
            }
            finally
            {
                File.Delete(path);
                Object.DestroyImmediate(profile);
                Object.DestroyImmediate(program);
            }
        }
    }
}
