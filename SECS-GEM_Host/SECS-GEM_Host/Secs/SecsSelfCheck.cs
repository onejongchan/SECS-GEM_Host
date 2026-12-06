#if DEBUG
using System.Diagnostics;

namespace SECS_GEM_Host.Secs;

/// <summary>Debug-build startup check of the SML parser and SECS-II codec.</summary>
static class SecsSelfCheck
{
    public static void Run()
    {
        var item = SecsItem.ParseSml("<L [3] <U4 1 4294967295> <A \"LOT 01\"> <L <BOOLEAN T F> <B 0x01 0xFF> <I2 -5> <F8 1.5>>>")!;
        var bytes = item.Encode();
        Debug.Assert(bytes[0] == 0x01 && bytes[1] == 3, "L[3] header");
        Debug.Assert(bytes[2] == 0xB1 && bytes[3] == 8 && bytes[4] == 0 && bytes[7] == 1, "U4 big-endian");
        Debug.Assert(SecsItem.Decode(bytes).ToSml() == item.ToSml(), "SECS-II round trip");
        Debug.Assert(SecsItem.ParseSml("  ") == null, "empty body");
    }
}
#endif
