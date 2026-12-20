using Inp.UnityHost.Editor;
using NUnit.Framework;
using Unity.Entities;
using UnityEditor;
using UnityEngine;

namespace Inp.UnityHost.Tests
{
    public sealed class StarterTests
    {
        [Test]
        public void StarterCreatesLinkedAssetsAndKeepsDesignerEdits()
        {
            string folder = "Assets/InpStarterTest-" + System.Guid.NewGuid().ToString("N");
            try
            {
                InputStarter.Create(folder, out var program, out var bindings);
                Assert.AreEqual(7, bindings.Bindings.Length);
                foreach (var mapping in bindings.Bindings)
                {
                    Assert.NotNull(mapping.Source.action);
                    Assert.AreEqual(2, mapping.Source.action.bindings.Count);
                }
                program.Checks[2].Sequence[1].MaxGap = 4;
                EditorUtility.SetDirty(program);
                AssetDatabase.SaveAssets();
                InputStarter.Create(folder, out var existing, out var profile);
                Assert.AreSame(program, existing);
                Assert.AreSame(bindings, profile);
                Assert.AreEqual(4, existing.Checks[2].Sequence[1].MaxGap);
            }
            finally
            {
                if (AssetDatabase.IsValidFolder(folder)) AssetDatabase.DeleteAsset(folder);
            }
        }

        [TestCase(2, StarterMoves.Chain)]
        [TestCase(1, StarterMoves.HeavyHit)]
        public void ChangingTheAuthoredGapChangesTheResult(int gap, uint expected)
        {
            var program = ScriptableObject.CreateInstance<InputProgram>();
            try
            {
                StarterMoves.Configure(program);
                program.Checks[2].Sequence[1].MaxGap = gap;
                using var ecs = new Unity.Entities.World("inp designer timing");
                var entity = program.Create(ecs.EntityManager);
                var simulation = ecs.GetExistingSystem<InputSimulationSystem>();
                for (int tick = 0; tick < 3; tick++)
                {
                    if (tick != 1)
                    {
                        ushort action = tick == 0 ? StarterMoves.Light : StarterMoves.Heavy;
                        var input = new InputEvent { Generation = 1, Value = Sample.Button(action, true) };
                        Assert.True(InputSimulation.Enqueue(ecs.EntityManager, entity, tick, input));
                    }
                    simulation.Update(ecs.Unmanaged);
                }
                var signals = ecs.EntityManager.GetBuffer<InputSignal>(entity);
                Assert.AreEqual(1, signals.Length);
                Assert.AreEqual(expected, signals[0].Value.Id);
            }
            finally { Object.DestroyImmediate(program); }
        }
    }
}
