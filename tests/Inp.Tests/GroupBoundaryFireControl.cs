using System;
using System.Runtime.InteropServices;
using Inp;
using Xunit;

namespace Inp.Tests;

public unsafe class GroupBoundaryFireControl
{
    [Fact]
    public void ContinuousOnceSkipPreservesGroupDiscardAgeWhenFireModeChanges()
    {
        Run(0, 8);
        Run(long.MaxValue - 9, int.MaxValue);
    }

    internal static ulong Run(long start, int historyTicks)
    {
        Config c = new() { Seats=1, Routes=1, Actions=2, History=16, HistoryTicks=historyTicks, Rules=2, Signals=8 };
        void* memory = NativeMemory.Alloc((nuint)World.Bytes(c));
        if (!World.TryCreate(memory, World.Bytes(c), c, start, out World world)) throw new Exception("create");
        void* image = NativeMemory.Alloc((nuint)world.SnapshotBytes);
        try {
            if (!world.Join(0, 1) || !world.Bind(0, 0, 1, 55, 8)) throw new Exception("join/bind");
            Rule* rules = stackalloc Rule[] {
                new() { Id=1, Route=0, Slot=0, Group=7, Priority=-1, StepCount=1, FirstStep=0, Fire=Fire.EachMatch },
                new() { Id=2, Route=0, Slot=1, Group=7, Priority=0, StepCount=1, FirstStep=1, Lookback=7, Fire=Fire.Once }
            };
            Step* steps = stackalloc Step[] { Step.Pulse(1), Step.Release(0, 1) };
            InputEvent* changes = stackalloc InputEvent[2];
            Frame frame = new() { Rules=rules, RuleCount=2, Steps=steps, StepCount=2, Inputs=changes };
            for (int i=0; i<=6; i++) {
                frame.InputCount=0;
                if (i<4) {
                    changes[0] = new() { Seat=0, Generation=1, Value=Sample.Button(0, i==0 || i==2) };
                    frame.InputCount=1;
                    if (i==1) {
                        changes[1]=new() { Seat=0, Generation=1, Value=new Sample { Action=1, Phase=Phase.Pulse } };
                        frame.InputCount=2;
                    }
                }
                if(world.Advance(frame)!=Status.Ok) throw new Exception("advance");
                uint expected=i==1?1u:i==3?2u:0u;
                if(world.SignalCount!=(expected==0?0:1)||expected!=0&&world.Signals[0].Id!=expected) throw new Exception($"prior order at {i}");
            }
            if(!world.Capture(image,world.SnapshotBytes,17))throw new Exception("capture");
            rules[1].Fire=Fire.EachMatch;
            ulong digest=0;
            for(int p=0;p<2;p++) {
                if(p==1 && !world.Restore(image,world.SnapshotBytes,17))throw new Exception("restore");
                if(world.Advance(frame)!=Status.Ok)throw new Exception("fire transition");
                if(world.SignalCount!=1 || world.Signals[0].Id!=2 || world.Signals[0].Value.Phase!=Phase.Up || world.Signals[0].Tick!=start+7)throw new Exception($"same-identity Fire change dropped eligible release: {world.SignalCount}");
                for(int i=0;i<world.HistoryCount(0);i++){if(!world.TryHistory(0,i,out var x)||x.Consumed!=0)throw new Exception("history consumed");}
                if(p==0)digest=world.Digest();else if(digest!=world.Digest())throw new Exception("replay digest");
            }
            return digest;
        } finally {NativeMemory.Free(image);NativeMemory.Free(memory);}
    }
}
