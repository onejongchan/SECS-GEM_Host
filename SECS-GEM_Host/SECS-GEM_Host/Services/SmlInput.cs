using SecsGem;
using SecsGem.Simulation.Scenarios;

namespace SECS_GEM_Host.Services;

/// <summary>SML 칸에 적거나 붙여 넣은 글: 본문만이거나, S14F2 같은 이름까지 있는 메시지나, 장비의 통신 로그에서 복사한 한 토막.</summary>
static class SmlInput
{
    /// <summary>본문(없으면 null)과, 글에 이름이 있으면 그 메시지. 틀리면 <see cref="FormatException"/>.</summary>
    public static (Item? Body, SecsMessage? Named) Read(string text)
    {
        try { return Parse(text); }
        catch (FormatException) when (text.Contains('*')) { return Parse(string.Join("\n", text.Split('\n').Select(StripComment))); }
    }

    static (Item?, SecsMessage?) Parse(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return (null, null);
        if (text.TrimStart().StartsWith('<')) return (Item.Parse(text), null);
        var message = CommLog.ReadMessage(text);
        return (message.Item, message);
    }

    // 따옴표 밖의 "* ..."은 필드 설명을 적은 주석이다
    static string StripComment(string line)
    {
        bool inQuote = false;
        for (int i = 0; i < line.Length; i++)
        {
            if (line[i] == '"') inQuote = !inQuote;
            else if (line[i] == '*' && !inQuote) return line[..i];
        }
        return line;
    }
}
