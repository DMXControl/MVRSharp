using GDTFSharp.Types;

namespace MVRSharp
{
    /// <summary>Consecutive DMX addresses occupied by one DMX break of an object.</summary>
    public readonly struct DmxRange
    {
        /// <summary>The break as numbered in MVR, starting at 0.</summary>
        public int Break { get; }

        public DmxAddress Start { get; }

        /// <summary>Number of addresses.</summary>
        public int Count { get; }

        /// <summary>The last address used.</summary>
        public DmxAddress End => new DmxAddress(Start.Absolute + Count - 1);

        public DmxRange(int dmxBreak, DmxAddress start, int count)
        {
            Break = dmxBreak;
            Start = start;
            Count = count;
        }

        public bool Overlaps(DmxRange other) => Start.Absolute <= other.End.Absolute && other.Start.Absolute <= End.Absolute;

        public override string ToString() => $"{Start.Universe}.{Start.Address}-{End.Universe}.{End.Address}";
    }
}
