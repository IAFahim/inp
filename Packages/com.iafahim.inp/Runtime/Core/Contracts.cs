using System;

namespace Inp
{
    public enum Phase : byte { Down, Up, Value, Delta, Pulse, Cancel }
    public enum Fire : byte { Once, EachMatch, WhileTrue, OnRise }
    public enum Outcome : byte { Action, Set, Add, Play, Task, Move, Aim }
    public enum BlockKind : byte { Clear, Reset, Block, Provide, Capture, Takeover }
    public enum Status : byte
    {
        Ok, InvalidFrame, InvalidRule, InvalidBlock, StaleSource, HistoryFull,
        SignalsFull, TimeExhausted, AmbiguousBinding
    }

    [Serializable]
    public struct Sample
    {
        public ushort Action;
        public Phase Phase;
        internal byte Reserved;
        public int X, Y, Z, W;
        public uint Contact;

        public static Sample Button(ushort action, bool pressed)
        {
            return new Sample { Action = action, Phase = pressed ? Phase.Down : Phase.Up };
        }

        public static Sample Axis(ushort action, int x, int y = 0, int z = 0, int w = 0)
        {
            return new Sample { Action = action, Phase = Phase.Value, X = x, Y = y, Z = z, W = w };
        }
    }

    public struct InputEvent
    {
        public ushort Seat;
        public uint Generation;
        public Sample Value;
    }

    public struct ActionState
    {
        public Sample Value;
        public long HeldSince;
        public byte Held;
    }

    public struct HistoryEvent
    {
        public long Tick;
        public uint Order;
        public Sample Value, Previous;
        public long HeldSince;
        public byte Consumed;
    }

    [Serializable]
    public struct Config
    {
        public int Seats, Actions, Routes, History, Rules, Signals, HistoryTicks;
        public byte RecordOnlyInWindows;
    }

    [Serializable]
    public struct Rule
    {
        public int Route, Slot;
        public long Start, End;
        public int FirstStep, StepCount, Lookback, Priority;
        public uint Id;
        public Fire Fire;
        public byte Consume;
        public Outcome Outcome;
        public int Argument, RepeatTicks;
        public uint Activation;
        public int Group, DeferTicks;
        public uint Window;
    }

    [Serializable]
    public struct Block
    {
        public int Route;
        public long Start, End;
        public BlockKind Kind;
        public int Action;
        public Sample Value;
        public int Priority, Slot;
        public uint Window;
    }

    public struct Window
    {
        public int Route;
        public uint Id, Activation;
        public long Start;
    }

    public struct Signal
    {
        public long Tick;
        public int Route, Slot;
        public uint Target, TargetGeneration, Id;
        public ushort Seat;
        public uint Generation;
        public Outcome Outcome;
        public int Argument;
        public Sample Value;
        public uint Order;
        public uint Activation;
    }

    public unsafe struct Frame
    {
        public InputEvent* Inputs;
        public int InputCount;
        public Rule* Rules;
        public int RuleCount;
        public Step* Steps;
        public int StepCount;
        public Block* Blocks;
        public int BlockCount;
        public Window* Windows;
        public int WindowCount;
    }
}
