namespace Inp.UnityHost
{
    public static class StarterMoves
    {
        public const ushort Light = 0, Heavy = 1, Guard = 2, Switch = 3, Clear = 4, Block = 5, Assist = 6;
        public const uint LightHit = 1, HeavyHit = 2, Chain = 3, Flurry = 4, Counter = 5,
            ChangeTarget = 6, ClearBuffer = 7, Lock = 8, Demonstrate = 9;

        public static void Configure(InputProgram program)
        {
            program.Limits = new Config
            {
                Seats = 1, Routes = 1, Actions = 7, History = 256,
                HistoryTicks = 90, Rules = 16, Signals = 64
            };
            program.Routes = new[] { new RouteBinding { Generation = 1, Target = 1, TargetGeneration = 1 } };
            program.Checks = new[]
            {
                Move("Counter", Counter, 0, 0, Step.Chord(Guard, Heavy)),
                Move("Flurry", Flurry, 1, 45, Step.Press(Light), Step.Press(Light), Step.Press(Light).WithinSpan(45)),
                Move("Rising strike", Chain, 2, 30, Step.Press(Light), Step.Press(Heavy).Within(30)),
                Move("Light", LightHit, 3, 0, Step.Press(Light)),
                Move("Heavy", HeavyHit, 4, 0, Step.Press(Heavy)),
                Move("Switch target", ChangeTarget, 5, 0, Step.Press(Switch)),
                Move("Clear history", ClearBuffer, 6, 0, Step.Press(Clear)),
                Move("Block attacks", Lock, 7, 0, Step.Press(Block)),
                Move("Show combo", Demonstrate, 8, 0, Step.Press(Assist))
            };
        }

        static InputCheck Move(string name, uint id, int slot, int lookback, params Step[] sequence)
        {
            bool special = id == Counter || id == Flurry || id == Chain;
            return new InputCheck
            {
                Name = name, Sequence = sequence,
                Rule = new Rule
                {
                    Route = -1, Id = id, Slot = slot, Priority = slot, Lookback = lookback,
                    Fire = Fire.EachMatch, Consume = (byte)(special ? 1 : 0),
                    Outcome = id >= ChangeTarget ? Outcome.Task : Outcome.Action, Argument = (int)id
                }
            };
        }
    }
}
