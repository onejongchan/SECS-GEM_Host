#if DEBUG
using System.Diagnostics;

namespace SECS_GEM_Host.Secs;

/// <summary>Debug-build startup check of the SML parser and SECS-II codec.</summary>
static class SecsSelfCheck
{
    public static void Run()
    {
        var item = SecsItem.ParseSml("<L [5] <U4 1 4294967295> <A \"LOT 01\"> <J \"ｱｲｳ abc\"> <C2 \"한글\"> <L <BOOLEAN T F> <B 0x01 0xFF> <I2 -5> <F8 1.5>>>")!;
        var bytes = item.Encode();
        Debug.Assert(bytes[0] == 0x01 && bytes[1] == 5, "L[5] header");
        Debug.Assert(bytes[2] == 0xB1 && bytes[3] == 8 && bytes[4] == 0 && bytes[7] == 1, "U4 big-endian");
        Debug.Assert(SecsItem.Decode(bytes).ToSml() == item.ToSml(), "SECS-II round trip");
        Debug.Assert(SecsItem.ParseSml("<J \"ｱ\">")!.Encode() is [0x45, 1, 0xB1], "J half-width katakana");
        Debug.Assert(SecsItem.ParseSml("<C2 \"A\">")!.Encode() is [0x49, 4, 0, 1, 0, 0x41], "C2 text as UCS-2");
        var raw = SecsItem.ParseSml("<C2 0x00 0x0A 0xB0 0xA1>")!; // character set not shown as text: stays hex
        Debug.Assert(SecsItem.ParseSml(raw.ToSml())!.ToSml() == raw.ToSml(), "C2 hex round trip");
        Debug.Assert(SecsItem.ParseSml("  ") == null, "empty body");
    }
}
#endif
