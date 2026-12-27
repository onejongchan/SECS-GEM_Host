using System.Globalization;
using System.IO;
using System.Text;

namespace SECS_GEM_Host.Services;

/// <summary>내보내는 CSV 파일 하나.</summary>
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

    static string Quote(string cell) => cell.IndexOfAny(new[] { ',', '"', '\n', '\r' }) < 0 ? cell : $"\"{cell.Replace("\"", "\"\"")}\"";
}
