using System;

namespace Inp.Export
{
    [Serializable]
    public sealed class InputDocument
    {
        public int Version;
        public Config Limits;
        public int QueueCapacity;
        public byte Mode;
        public Route[] Routes;
        public Check[] Checks;
        public Step[] Steps;
        public Block[] Blocks;
        public Binding[] Bindings;

        [Serializable]
        public struct Route
        {
            public int RouteIndex;
            public ushort Seat;
            public uint Generation, Target, TargetGeneration;
        }

        [Serializable]
        public struct Check
        {
            public string Name;
            public Rule Rule;
        }

        [Serializable]
        public struct Binding
        {
            public string SourceId, Map, Source;
            public ushort Action;
            public byte Shape;
            public int Units;
            public uint Contact;
        }
    }
}
