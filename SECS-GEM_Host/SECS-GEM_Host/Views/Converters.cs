using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using SecsGem.Simulation.Lots;
using SecsGem.Simulation.Scenarios;
using SECS_GEM_Host.ViewModels;

namespace SECS_GEM_Host.Views;

/// <summary>값이 "있으면" 보인다: true, null이 아님, 빈 글자가 아님, 0이 아님. ConverterParameter=! 이면 반대.</summary>
public sealed class VisibleConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        bool has = value switch
        {
            bool b => b,
            null => false,
            string s => s.Length > 0,
            int i => i != 0,
            _ => true,
        };
        if (parameter as string == "!") has = !has;
        return has ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>bool 뒤집기 (예: 실행 중이 아닐 때만 켜기).</summary>
public sealed class NotConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value is not true;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => value is not true;
}

/// <summary>여럿 중 하나를 고르는 단추: 값의 이름이 ConverterParameter와 같으면 눌린 것이다.</summary>
public sealed class IsConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value?.ToString() == parameter as string;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => value is true ? Enum.Parse(targetType, (string)parameter!) : Binding.DoNothing;
}

/// <summary>1 이상의 정수를 적는 칸. 비우거나 틀리게 적으면 테두리가 빨개지고 앞의 값을 그대로 쓴다.</summary>
public sealed class CountRule : ValidationRule
{
    public override ValidationResult Validate(object value, CultureInfo culture) => new(int.TryParse(value as string, out int count) && count > 0, "1 이상의 정수를 적으세요.");
}

/// <summary>보이기만 하는 변환. 값이 없으면 그 속성의 기본값으로 둔다.</summary>
public abstract class OneWayConverter<T> : IValueConverter
{
    protected abstract object? Convert(T value);

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value is T given ? Convert(given) : DependencyProperty.UnsetValue;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>실행 결과의 글자: PASS, FAIL, 중지, 로그, 실행 중.</summary>
public sealed class OutcomeTextConverter : OneWayConverter<RunOutcome>
{
    protected override object Convert(RunOutcome outcome) => Options.OutcomeText(outcome);
}

/// <summary>Lot 상태의 글자: 대기, 등록 중, 등록됨, 진행 중, 보류, 완료.</summary>
public sealed class LotStateTextConverter : OneWayConverter<LotState>
{
    protected override object Convert(LotState state) => Options.LotStateText(state);
}

/// <summary>결과의 색: 성공·참이면 Passed, 실패·거짓이면 Failed. 중지(로그에서 옮긴 기록도 같다)와 실행 중은 따로 정하지 않으면 검정.</summary>
public sealed class OutcomeBrushConverter : OneWayConverter<object>
{
    public Brush? Passed { get; set; }

    public Brush? Failed { get; set; }

    public Brush Stopped { get; set; } = Brushes.Black;

    public Brush Running { get; set; } = Brushes.Black;

    protected override object? Convert(object outcome) => outcome switch
    {
        true or RunOutcome.Passed or StepOutcome.Passed => Passed,
        false or RunOutcome.Failed or StepOutcome.Failed or StepOutcome.Branched => Failed,
        RunOutcome.Stopped or RunOutcome.Logged => Stopped,
        _ => Running,
    };
}

/// <summary>메시지 본문이 길면 화면에 보일 만큼만.</summary>
public sealed class ShortenConverter : OneWayConverter<string>
{
    protected override object Convert(string text) => ScenarioText.Shorten(text);
}

/// <summary>본문 트리의 깊이만큼 들여쓰기.</summary>
public sealed class IndentConverter : OneWayConverter<int>
{
    protected override object Convert(int depth) => new Thickness(depth * 18, 0, 0, 0);
}

/// <summary>눈금 위의 자리: 하한(0)은 Lower에, 상한(1)은 Upper에 놓는다. 벗어난 값은 눈금(0부터 Length까지)의 끝에 둔다.</summary>
public sealed class ScaleConverter : OneWayConverter<double>
{
    public double Lower { get; set; }

    public double Upper { get; set; }

    public double Length { get; set; }

    protected override object Convert(double position) => Math.Clamp(Lower + (Upper - Lower) * position, 0, Length);
}

/// <summary>
/// 순서도 기호: 송신은 오른쪽이 뾰족한 오각형, 수신은 왼쪽이 파인 모양(통신 규격 순서도의 신호 송신·수신), IF는 마름모,
/// 지연은 D 모양, 변수 설정은 사각형, 종료는 양끝이 둥근 모양. 흐름도의 단계는 그 크기로, 종류만 주면 단추와 메뉴에 쓰는 크기로 그린다.
/// </summary>
public sealed class SymbolConverter : OneWayConverter<object>
{
    protected override object? Convert(object value) => value switch
    {
        FlowNodeViewModel node => Symbol(node.Kind, node.Width, node.Height),
        StepKind kind => Symbol(kind, 22, 12),
        _ => null,
    };

    static Geometry Symbol(StepKind kind, double w, double h)
    {
        double r = h / 2, notch = h * FlowViewModel.Notch;
        FormattableString path = kind switch
        {
            StepKind.Send => $"M 0,0 L {w - notch},0 L {w},{r} L {w - notch},{h} L 0,{h} Z",
            StepKind.Wait => $"M 0,0 L {w},0 L {w},{h} L 0,{h} L {notch},{r} Z",
            StepKind.If => $"M {w / 2},0 L {w},{r} L {w / 2},{h} L 0,{r} Z",
            StepKind.Delay => $"M 0,0 L {w - r},0 A {r},{r} 0 0 1 {w - r},{h} L 0,{h} Z",
            StepKind.SetVariable => $"M 0,0 L {w},0 L {w},{h} L 0,{h} Z",
            _ => $"M {r},0 L {w - r},0 A {r},{r} 0 0 1 {w - r},{h} L {r},{h} A {r},{r} 0 0 1 {r},0 Z",
        };
        return Geometry.Parse(path.ToString(CultureInfo.InvariantCulture));
    }
}

/// <summary>흐름도의 선: 꺾인 점들.</summary>
public sealed class PointsConverter : OneWayConverter<Point[]>
{
    protected override object Convert(Point[] points) => new PointCollection(points);
}

/// <summary>선의 끝에 다는 화살촉.</summary>
public sealed class ArrowConverter : OneWayConverter<Point[]>
{
    protected override object Convert(Point[] points)
    {
        var tip = points[^1];
        var along = tip - points[^2];
        along.Normalize();
        var across = new Vector(-along.Y, along.X);
        return new PointCollection { tip, tip - along * 9 + across * 4, tip - along * 9 - across * 4 };
    }
}
