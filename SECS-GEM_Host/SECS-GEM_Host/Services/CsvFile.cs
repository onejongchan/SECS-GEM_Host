using System.Globalization;
using System.IO;
using System.Text;

namespace SECS_GEM_Host.Services;

/// <summary>내보내는 CSV 파일 하나와, 다른 프로그램이 저장한 표 읽기.</summary>
public sealed class CsvFile
{
    readonly StringBuilder _text = new();

    /// <summary>한 줄. 칸을 주지 않으면 빈 줄.</summary>
    public void Line(params object?[] cells) => _text.AppendLine(string.Join(",", cells.Select(c => Quote(Convert.ToString(c, CultureInfo.InvariantCulture) ?? ""))));

    /// <summary>저장할 곳을 물어보고 쓴다 (엑셀에서 한글이 깨지지 않게 BOM을 붙인다).</summary>
    public void Save(IDialogs dialogs, string fileName)
    {
        if (dialogs.SaveFile(string.Join("_", fileName.Split(Path.GetInvalidFileNameChars())), "CSV (*.csv)|*.csv") is not { } file) return;
        try
        {
            File.WriteAllText(file, _text.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            dialogs.Info($"저장했습니다: {file}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { dialogs.Info($"저장하지 못했습니다: {ex.Message}"); }
    }

    /// <summary>다른 프로그램이 쓴 표나 로그 파일의 글자. BOM이 있으면 그 인코딩, 없으면 UTF-8이고, 그것도 아니면 엑셀의 "CSV (쉼표로 분리)"가 쓰는 시스템 코드 페이지(한글 Windows는 CP949)로 읽는다.</summary>
    public static string ReadText(string file)
    {
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); // 엑셀에서 열어 두었거나 쓰는 중인 로그도 읽는다
        using var bytes = new MemoryStream();
        stream.CopyTo(bytes);
        bytes.Position = 0;
        try { return new StreamReader(bytes, new UTF8Encoding(false, throwOnInvalidBytes: true)).ReadToEnd(); }
        catch (DecoderFallbackException) { return CodePagesEncodingProvider.Instance.GetEncoding(0)!.GetString(bytes.ToArray()); }
    }

    static string Quote(string cell) => cell.IndexOfAny(new[] { ',', '"', '\n', '\r' }) < 0 ? cell : $"\"{cell.Replace("\"", "\"\"")}\"";
}
