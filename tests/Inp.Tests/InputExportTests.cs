using System.Runtime.InteropServices;
using System.Text.Json;
using Inp.Export;
using Xunit;

namespace Inp.Tests;

public unsafe class InputExportTests
{
    [Theory]
    [InlineData(1, true, true)]
    [InlineData(2, true, false)]
    [InlineData(3, true, false)]
    [InlineData(1, false, false)]
    public void ComboRequiresOpenWindowUnblockedActionAndTimelyPress(int gap, bool open, bool hits)
    {
        string path = Path.Combine(AppContext.BaseDirectory, "combo.json");
        var program = JsonSerializer.Deserialize<InputDocument>(File.ReadAllText(path),
            new JsonSerializerOptions { IncludeFields = true });
        Assert.Equal(1, program.Version);
        Rule[] rules = program.Checks.Select(check => check.Rule).ToArray();
        var light = program.Bindings.Single(binding => binding.Source == "Light");
        var heavy = program.Bindings.Single(binding => binding.Source == "Heavy");
        long bytes = World.Bytes(program.Limits);
        Assert.True(bytes > 0);
        void* memory = NativeMemory.Alloc((nuint)bytes);
        try
        {
            Assert.True(World.TryCreate(memory, bytes, program.Limits, 0, out var world));
            foreach (var route in program.Routes)
            {
                Assert.True(world.Join(route.Seat, route.Generation));
                Assert.True(world.Bind(route.RouteIndex, route.Seat, route.Generation, route.Target, route.TargetGeneration));
            }

            var listener = Assert.Single(program.Routes);
            var window = new Window { Route = listener.RouteIndex, Id = 8, Activation = 6 };
            var input = new InputEvent { Seat = listener.Seat, Generation = listener.Generation };
            fixed (Rule* checks = rules)
            fixed (Step* steps = program.Steps)
            fixed (Block* blocks = program.Blocks)
            {
                var frame = new Frame
                {
                    Rules = checks, RuleCount = rules.Length, Steps = steps, StepCount = program.Steps.Length,
                    Blocks = blocks, BlockCount = program.Blocks.Length, Windows = &window, WindowCount = open ? 1 : 0,
                    Inputs = &input
                };
                for (int tick = 0; tick <= gap; tick++)
                {
                    var binding = tick == 0 ? light : heavy;
                    input.Value = Sample.Button(binding.Action, true);
                    input.Value.Contact = binding.Contact;
                    frame.InputCount = tick == 0 || tick == gap ? 1 : 0;
                    Assert.Equal(Status.Ok, world.Advance(frame));
                    if (tick == 0)
                    {
                        Assert.Equal(1, world.SignalCount);
                        Assert.Equal(7u, world.Signals[0].Id);
                    }
                }
            }
            Assert.Equal(hits ? 1 : 0, world.SignalCount);
            if (hits)
            {
                Signal signal = world.Signals[0];
                Assert.Equal(19u, signal.Id);
                Assert.Equal(Outcome.Add, signal.Outcome);
                Assert.Equal(17, signal.Argument);
                Assert.Equal(42u, signal.Target);
                Assert.Equal(5u, signal.TargetGeneration);
                Assert.Equal(6u, signal.Activation);
                Assert.Equal(1, signal.Route);
            }
        }
        finally
        {
            NativeMemory.Free(memory);
        }
    }
}
