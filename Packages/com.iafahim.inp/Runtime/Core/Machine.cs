namespace Inp
{
    public enum MachineResult : byte
    {
        Ok, InvalidArgument, InvalidState, InvalidSymbol, InvalidEvent, InvalidEncoding, OutputTooSmall, SizeOverflow
    }

    public struct MachineTransition
    {
        public int Next, First, Count;
    }

    public struct MachineState
    {
        public int Node;
    }

    public unsafe struct Machine
    {
        MachineTransition* rows;
        InputEvent* emissions;
        int states;
        int alphabet;

        public static bool TryCreate(int stateCount, int alphabetSize, MachineTransition* transitions, int rowCount,
            InputEvent* words, int wordLength, out Machine machine, int seats = World.MaxSeats, int actions = 65536)
        {
            machine = default;
            if (stateCount < 1 || alphabetSize < 1 || alphabetSize > 256 ||
                (long)stateCount * alphabetSize != rowCount || transitions == null ||
                wordLength < 0 || (wordLength != 0 && words == null) ||
                seats < 1 || seats > World.MaxSeats || actions < 1 || actions > 65536)
                return false;
            if (sizeof(void*) == 4 && (rowCount > int.MaxValue / sizeof(MachineTransition)
                || wordLength > int.MaxValue / sizeof(InputEvent))) return false;

            for (int i = 0; i < rowCount; i++)
            {
                MachineTransition row = transitions[i];
                if (row.Next < 0 || row.Next >= stateCount || row.First < 0 ||
                    row.Count < 0 || row.First > wordLength - row.Count) return false;
            }
            for (int i = 0; i < wordLength; i++)
                if (!MachineSymbols.Valid(words[i], seats, actions)) return false;

            machine.rows = transitions;
            machine.emissions = words;
            machine.states = stateCount;
            machine.alphabet = alphabetSize;
            return true;
        }

        public MachineResult Advance(ref MachineState state, byte* symbols, int length, InputEvent* output,
            int capacity, out int written)
        {
            written = 0;
            if (rows == null || length < 0 || (length > 0 && symbols == null) ||
                capacity < 0 || (capacity > 0 && output == null)) return MachineResult.InvalidArgument;
            if (state.Node < 0 || state.Node >= states) return MachineResult.InvalidState;

            int node = state.Node;
            long needed = 0;
            for (int i = 0; i < length; i++)
            {
                byte symbol = symbols[i];
                if (symbol >= alphabet) return MachineResult.InvalidSymbol;
                MachineTransition row = rows[node * alphabet + symbol];
                needed += row.Count;
                node = row.Next;
            }
            if (needed > int.MaxValue || (sizeof(void*) == 4 && needed > int.MaxValue / sizeof(InputEvent)))
                return MachineResult.SizeOverflow;
            written = (int)needed;
            if (needed > capacity) return MachineResult.OutputTooSmall;

            if (needed != 0)
            {
                int cursor = 0;
                int source = state.Node;
                for (int i = 0; i < length; i++)
                {
                    MachineTransition row = rows[source * alphabet + symbols[i]];
                    for (int j = 0; j < row.Count; j++)
                        output[cursor++] = emissions[row.First + j];
                    source = row.Next;
                }
            }
            state.Node = node;
            return MachineResult.Ok;
        }
    }
}
