using System.Globalization;
using System.Text;

namespace GlazeLauncher;

/// <summary>A number in the calculator: a <see cref="decimal"/> while it fits (exact for money-style sums such as
/// 0.1 + 0.2), a <see cref="double"/> after an overflow, a function (sqrt, sin…) or a non-integer power.</summary>
internal readonly struct CalcValue
{
    public readonly decimal Dec;
    public readonly double Dbl;
    public readonly bool IsDouble;

    private CalcValue(decimal d) { Dec = d; Dbl = 0; IsDouble = false; }
    private CalcValue(double x) { Dec = 0; Dbl = x; IsDouble = true; }

    public static CalcValue Of(decimal d) => new(d);
    public static CalcValue Of(double x) => new(x);

    public double AsDouble => IsDouble ? Dbl : (double)Dec;
    public bool IsZero => IsDouble ? Dbl == 0 : Dec == 0;
    public bool IsNegative => IsDouble ? Dbl < 0 : Dec < 0;

    /// <summary>The whole number this is, if it is one and fits a decimal.</summary>
    public bool TryInteger(out decimal value)
    {
        value = Dec;
        return !IsDouble && decimal.Truncate(Dec) == Dec;
    }

    public override string ToString() => IsDouble ? Dbl.ToString("R", CultureInfo.InvariantCulture) : Dec.ToString(CultureInfo.InvariantCulture);
}

/// <summary>How the result is shown: as it is, or converted with <c>in</c>/<c>to</c>.</summary>
internal enum CalcTarget { Auto, Hex, Bin, Dec, Unit }

/// <summary>An evaluated expression. <see cref="Error"/> is set (a short message) when it can't be worked out.
/// <see cref="IsMath"/>: it did some arithmetic (an operator, a function, <c>0x</c>/<c>0b</c>, a conversion), so a plain
/// number or word typed in All doesn't become a result.</summary>
internal readonly record struct CalcResult(CalcValue Value, string? Error, int ErrorAt, CalcTarget Target, int Unit, bool UsedBytes, bool IsMath)
{
    public bool Ok => Error is null;
}

/// <summary>What a result row shows and copies.</summary>
/// <param name="Title">The result, digits grouped (<c>1,234.5</c>), or converted (<c>0xFF</c>, <c>1.5 GB</c>).</param>
/// <param name="Copy">The same without grouping: what Enter puts on the clipboard.</param>
/// <param name="Hex">For a whole number below 2^64: its hex form (<c>0x54</c>, <c>-0x54</c>); else null.</param>
/// <param name="Bin">Its binary form without grouping (<c>0b1010100</c>); null like <paramref name="Hex"/>.</param>
/// <param name="Bytes">For a byte result in a larger unit: the bytes (<c>1,610,612,736 bytes</c>); else null.</param>
internal sealed record CalcOutput(string Title, string Copy, string? Hex, string? Bin, string? Bytes);

/// <summary>
/// A small, safe calculator: a recursive-descent evaluator over the typed text (no <c>eval</c>, no scripting engine, no
/// <c>DataTable.Compute</c>). It reads the text once, left to right, and works the value out as it goes, so nothing but
/// the result (and the normalized text, when asked for) is allocated.
/// <list type="bullet">
/// <item>Operators, loosest first: <c>+ -</c>; <c>* / % mod</c> and implicit multiplication (<c>2pi</c>, <c>3(4+5)</c>);
/// unary <c>-</c>; <c>^</c> (or <c>**</c>, right to left: <c>2^3^2</c> = 512, <c>-2^2</c> = -4).</item>
/// <item><c>%</c> between two operands is the remainder (<c>10 % 3</c> = 1); after a number it's percent: <c>50%</c> =
/// 0.5, <c>200 + 10%</c> = 220, <c>200 - 10%</c> = 180, <c>15% of 80</c> = 12. A minus after <c>%</c> makes it a percent:
/// write <c>10 mod -3</c> for that remainder.</item>
/// <item>Numbers: <c>.</c> is always the decimal point. <c>,</c> groups thousands only in strict groups of three
/// (<c>1,234,567.5</c>) and never inside a function's arguments, where it separates them (<c>max(1,2)</c>); <c>_</c>
/// groups anywhere between digits. Also <c>1e-3</c>, <c>0xFF</c>, <c>0b1010</c>.</item>
/// <item>Functions <c>sqrt abs round floor ceil min max log ln sin cos tan</c> (<c>log(x, base)</c>,
/// <c>round(x, digits)</c>); constants <c>pi</c> (<c>π</c>), <c>e</c>, <c>ans</c> (the last result used). Angles are in
/// radians; <c>°</c> or <c>deg</c> after a number means degrees.</item>
/// <item>Byte units (1024-based, as Windows shows sizes): <c>B KB MB GB TB PB</c> (and <c>KiB</c>…), and a conversion at
/// the end: <c>in hex</c>, <c>in bin</c>, <c>in dec</c>, <c>in MB</c> (or <c>to</c>).</item>
/// </list>
/// Exact in <see cref="decimal"/> where possible (28 digits); falls back to <see cref="double"/> on overflow, for tiny
/// results and for functions. Errors (division by zero, a bad expression, overflow) come back as a message, never an
/// exception.
/// </summary>
internal static class Calculator
{
    public const int MaxLength = 500;
    public const int MaxDepth = 64;
    public const int SignificantDigits = 15;

    public const string ErrIncomplete = "Incomplete expression";
    public const string ErrDivideByZero = "Can't divide by zero";
    public const string ErrUnexpected = "Unexpected character";
    public const string ErrMissingParen = "Missing )";
    public const string ErrUnmatchedParen = "Unmatched )";
    public const string ErrMissingOperator = "Missing operator";
    public const string ErrUnknownName = "Unknown name";
    public const string ErrBadNumber = "Bad number";
    public const string ErrBadSeparator = "Bad thousands separator";
    public const string ErrTooBig = "Result too big";
    public const string ErrNotReal = "Not a real number";
    public const string ErrNoAns = "No previous result for ans";
    public const string ErrTooLong = "Expression too long";
    public const string ErrTooDeep = "Too deeply nested";
    public const string ErrOfNeedsPercent = "'of' needs a percent before it";
    public const string ErrBadTarget = "Convert to hex, bin, dec or a byte unit";
    public const string ErrNotWhole = "Only whole numbers convert to hex or binary";
    public const string ErrArguments = "Wrong number of values";

    /// <summary>Byte units by power of 1024, as shown.</summary>
    internal static readonly string[] UnitNames = ["B", "KB", "MB", "GB", "TB", "PB"];

    private static readonly decimal[] UnitScale = [1m, 1024m, 1024m * 1024, 1024m * 1024 * 1024, 1024m * 1024 * 1024 * 1024,
        1024m * 1024 * 1024 * 1024 * 1024];

    /// <summary>Evaluates <paramref name="text"/>; <paramref name="normalized"/>, if given, receives the expression as it
    /// was understood (<c>12 × 7</c>, <c>2 × π</c>).</summary>
    public static CalcResult Evaluate(string text, CalcValue? ans = null, StringBuilder? normalized = null)
    {
        if (text.Length > MaxLength) return new CalcResult(default, ErrTooLong, 0, CalcTarget.Auto, 0, false, false);
        var parser = new CalcParser(text.AsSpan(), ans, normalized);
        return parser.Run();
    }

    /// <summary>A quick test before evaluating what's typed in All: only characters an expression can have, a digit, and
    /// an operator, a parenthesis or a letter (a function, <c>0x</c>, <c>in hex</c>). Dates (<c>2026-12-07</c>,
    /// <c>7/12/2026</c>) aren't math. Allocates nothing.</summary>
    public static bool LooksLikeMath(ReadOnlySpan<char> text)
    {
        bool digit = false, op = false, letter = false;
        int dashes = 0, slashes = 0, other = 0;
        foreach (var c in text)
        {
            if (char.IsAsciiDigit(c)) digit = true;
            else if (char.IsAsciiLetter(c)) letter = true;
            else if (c == '-') { op = true; dashes++; }
            else if (c == '/') { op = true; slashes++; }
            else if (c is '+' or '*' or '^' or '%' or '×' or '÷' or '−' or '(') { op = true; other++; }
            else if (c is ' ' or '.' or ',' or '_' or ')' or '°' or 'π') { if (c != ' ') other++; }
            else return false;
        }
        if (!digit || !(op || letter)) return false;
        // Only digits and two or more of the same date separator: a date, not a sum.
        if (!letter && other == 0 && (dashes >= 2 && slashes == 0 || slashes >= 2 && dashes == 0)) return false;
        return true;
    }

    // ---- arithmetic (decimal first, double on overflow) ----------------------------------------------------------

    private const decimal TinyDecimal = 0.000000000001m;

    /// <summary>A decimal result that lost its digits (a product of tiny numbers rounds towards 0 at 28 places) is
    /// worked out again in double.</summary>
    private static bool LostPrecision(decimal r, decimal a, decimal b) =>
        r == 0 ? a != 0 && b != 0 : Math.Abs(r) < TinyDecimal;

    internal static CalcValue Add(CalcValue a, CalcValue b)
    {
        if (!a.IsDouble && !b.IsDouble)
        {
            try { return CalcValue.Of(a.Dec + b.Dec); }
            catch (OverflowException) { }
        }
        return CalcValue.Of(a.AsDouble + b.AsDouble);
    }

    internal static CalcValue Negate(CalcValue a) => a.IsDouble ? CalcValue.Of(-a.Dbl) : CalcValue.Of(-a.Dec);

    internal static CalcValue Sub(CalcValue a, CalcValue b) => Add(a, Negate(b));

    internal static CalcValue Mul(CalcValue a, CalcValue b)
    {
        if (!a.IsDouble && !b.IsDouble)
        {
            try
            {
                var r = a.Dec * b.Dec;
                if (!LostPrecision(r, a.Dec, b.Dec)) return CalcValue.Of(r);
            }
            catch (OverflowException) { }
        }
        return CalcValue.Of(a.AsDouble * b.AsDouble);
    }

    /// <summary>Null when <paramref name="b"/> is zero.</summary>
    internal static CalcValue? Div(CalcValue a, CalcValue b)
    {
        if (b.IsZero) return null;
        if (!a.IsDouble && !b.IsDouble)
        {
            try
            {
                var r = a.Dec / b.Dec;
                if (!LostPrecision(r, a.Dec, 1)) return CalcValue.Of(r);
            }
            catch (OverflowException) { }
        }
        return CalcValue.Of(a.AsDouble / b.AsDouble);
    }

    /// <summary>The remainder, with the dividend's sign (<c>-7 % 3</c> = -1). Null when <paramref name="b"/> is zero.</summary>
    internal static CalcValue? Mod(CalcValue a, CalcValue b)
    {
        if (b.IsZero) return null;
        return !a.IsDouble && !b.IsDouble ? CalcValue.Of(a.Dec % b.Dec) : CalcValue.Of(a.AsDouble % b.AsDouble);
    }

    /// <summary>A whole exponent is worked out exactly by squaring; otherwise in double. Null for 0 to a negative power.</summary>
    internal static CalcValue? Pow(CalcValue a, CalcValue b)
    {
        if (a.IsZero && b.IsNegative) return null;
        if (!a.IsDouble && b.TryInteger(out var n) && Math.Abs(n) <= 4096)
        {
            try
            {
                int e = (int)Math.Abs(n);
                decimal result = 1, x = a.Dec;
                while (e > 0)
                {
                    if ((e & 1) != 0) result *= x;
                    e >>= 1;
                    if (e > 0) x *= x;
                }
                if (n < 0) result = 1 / result;
                bool lost = result == 0 ? a.Dec != 0 : Math.Abs(result) < TinyDecimal;
                if (!lost) return CalcValue.Of(result);
            }
            catch (OverflowException) { }
            catch (DivideByZeroException) { }
        }
        return CalcValue.Of(Math.Pow(a.AsDouble, b.AsDouble));
    }

    /// <summary>A double result back as a decimal when it's in decimal's comfortable range (the conversion keeps 15
    /// significant digits, so <c>2.9999999999999996</c> becomes 3).</summary>
    internal static CalcValue Settle(CalcValue v)
    {
        if (!v.IsDouble || !double.IsFinite(v.Dbl)) return v;
        double abs = Math.Abs(v.Dbl);
        if (abs == 0) return CalcValue.Of(0m);
        return abs is >= 1e-12 and < 1e27 ? CalcValue.Of((decimal)v.Dbl) : v;
    }

    // ---- formatting -----------------------------------------------------------------------------------------------

    /// <summary>A decimal rounded to <see cref="SignificantDigits"/> significant digits, except that a whole number shows
    /// all its digits.</summary>
    internal static decimal Round(decimal d)
    {
        if (d == 0) return 0m;
        if (decimal.Truncate(d) == d) return d;
        decimal abs = Math.Abs(d);
        int scale;
        if (abs >= 1)
        {
            int intDigits = 0;
            for (var t = decimal.Truncate(abs); t >= 1; t = decimal.Truncate(t / 10)) intDigits++;
            scale = Math.Max(0, SignificantDigits - intDigits);
        }
        else
        {
            int zeros = 0;
            for (var t = abs * 10; t < 1 && zeros < 28; t *= 10) zeros++;
            scale = Math.Min(28, SignificantDigits + zeros);
        }
        var r = Math.Round(d, scale, MidpointRounding.AwayFromZero);
        return r == 0 ? 0m : r;
    }

    private const string Grouped = "#,0.############################";
    private const string Plain = "0.############################";

    internal static string FormatNumber(CalcValue v, bool group)
    {
        v = Settle(v);
        if (v.IsDouble) return v.Dbl.ToString("G15", CultureInfo.InvariantCulture);
        return Round(v.Dec).ToString(group ? Grouped : Plain, CultureInfo.InvariantCulture);
    }

    /// <summary>A whole number's digits in base 16 or 2 (upper-case hex), without sign or prefix.</summary>
    internal static string ToRadix(decimal whole, int radix)
    {
        whole = Math.Abs(whole);
        if (whole == 0) return "0";
        Span<char> buffer = stackalloc char[100];
        int at = buffer.Length;
        while (whole > 0)
        {
            int digit = (int)(whole % radix);
            buffer[--at] = (char)(digit < 10 ? '0' + digit : 'A' + digit - 10);
            whole = decimal.Truncate(whole / radix);
        }
        return new string(buffer[at..]);
    }

    /// <summary>Binary digits in groups of four from the right (<c>101_0100</c>).</summary>
    internal static string GroupBinary(string digits)
    {
        if (digits.Length <= 4) return digits;
        var sb = new StringBuilder(digits.Length + digits.Length / 4);
        int first = digits.Length % 4;
        if (first > 0) sb.Append(digits, 0, first);
        for (int i = first; i < digits.Length; i += 4)
        {
            if (sb.Length > 0) sb.Append('_');
            sb.Append(digits, i, 4);
        }
        return sb.ToString();
    }

    private static readonly decimal TwoTo64 = 18446744073709551616m;

    /// <summary>The title, the text to copy and the other forms of a result. Call only for <see cref="CalcResult.Ok"/>.</summary>
    public static CalcOutput Format(CalcResult result)
    {
        var value = Settle(result.Value);
        string? hex = null, bin = null, bytes = null;
        decimal whole = 0;
        bool isWhole = !value.IsDouble && value.TryInteger(out whole);
        if (isWhole && Math.Abs(whole) < TwoTo64)
        {
            var sign = whole < 0 ? "-" : "";
            hex = sign + "0x" + ToRadix(whole, 16);
            bin = sign + "0b" + ToRadix(whole, 2);
        }

        switch (result.Target)
        {
            case CalcTarget.Hex:
            case CalcTarget.Bin:
            {
                var sign = whole < 0 ? "-" : "";
                if (result.Target == CalcTarget.Hex)
                {
                    var text = sign + "0x" + ToRadix(whole, 16);
                    return new CalcOutput(text, text, hex, bin, null);
                }
                var digits = ToRadix(whole, 2);
                return new CalcOutput(sign + "0b" + GroupBinary(digits), sign + "0b" + digits, hex, bin, null);
            }
            case CalcTarget.Unit:
            case CalcTarget.Auto when result.UsedBytes:
            {
                int unit = result.Target == CalcTarget.Unit ? result.Unit : AutoUnit(value);
                var scaled = Calculator.Div(value, CalcValue.Of(UnitScale[unit]))!.Value;
                if (unit > 0) bytes = FormatNumber(value, group: true) + " bytes";
                var name = unit == 0 ? " bytes" : " " + UnitNames[unit];
                return new CalcOutput(FormatNumber(scaled, group: true) + name, FormatNumber(scaled, group: false) + name, null, null, bytes);
            }
            default:
                return new CalcOutput(FormatNumber(value, group: true), FormatNumber(value, group: false), hex, bin, null);
        }
    }

    /// <summary>The largest unit the value is at least one of (bytes below 1 KB).</summary>
    private static int AutoUnit(CalcValue bytes)
    {
        double abs = Math.Abs(bytes.AsDouble);
        int unit = 0;
        while (unit + 1 < UnitScale.Length && abs >= (double)UnitScale[unit + 1]) unit++;
        return unit;
    }

    /// <summary>A byte unit's power of 1024, or -1.</summary>
    internal static int UnitPower(ReadOnlySpan<char> name)
    {
        if (Is(name, "b") || Is(name, "byte") || Is(name, "bytes")) return 0;
        if (Is(name, "kb") || Is(name, "kib")) return 1;
        if (Is(name, "mb") || Is(name, "mib")) return 2;
        if (Is(name, "gb") || Is(name, "gib")) return 3;
        if (Is(name, "tb") || Is(name, "tib")) return 4;
        if (Is(name, "pb") || Is(name, "pib")) return 5;
        return -1;
    }

    internal static bool Is(ReadOnlySpan<char> name, string word) => name.Equals(word, StringComparison.OrdinalIgnoreCase);

    internal static decimal UnitFactor(int power) => UnitScale[power];
}

/// <summary>The evaluator's state for one expression (see <see cref="Calculator"/>). Every parse method returns
/// <c>default</c> once <see cref="_error"/> is set; callers check it after each step.</summary>
internal ref struct CalcParser
{
    private const int MaxArgs = 8;

    private readonly ReadOnlySpan<char> _s;
    private readonly CalcValue? _ans;
    private readonly StringBuilder? _out;
    private int _pos;
    private string? _error;
    private int _errorAt;
    private int _depth;
    private bool _groups;
    private int _ops;
    private bool _bytes;

    public CalcParser(ReadOnlySpan<char> text, CalcValue? ans, StringBuilder? normalized)
    {
        _s = text;
        _ans = ans;
        _out = normalized;
        _groups = true;
    }

    public CalcResult Run()
    {
        var value = ParseExpr(out _);
        var target = CalcTarget.Auto;
        int unit = 0;
        if (_error is null && PeekWord() is var word && (Calculator.Is(word, "in") || Calculator.Is(word, "to")))
        {
            _pos += word.Length;
            Emit(" in ");
            var name = PeekWord();
            if (name.IsEmpty) Fail(Calculator.ErrBadTarget);
            else
            {
                if (Calculator.Is(name, "hex")) target = CalcTarget.Hex;
                else if (Calculator.Is(name, "bin") || Calculator.Is(name, "binary")) target = CalcTarget.Bin;
                else if (Calculator.Is(name, "dec") || Calculator.Is(name, "decimal")) target = CalcTarget.Dec;
                else if (Calculator.UnitPower(name) is >= 0 and var power) { target = CalcTarget.Unit; unit = power; }
                else Fail(Calculator.ErrBadTarget);
                if (_error is null)
                {
                    _pos += name.Length;
                    Emit(target == CalcTarget.Unit ? Calculator.UnitNames[unit] : name.ToString().ToLowerInvariant());
                    _ops++;
                }
            }
        }
        if (_error is null)
        {
            SkipSpace();
            if (_pos < _s.Length) Fail(_s[_pos] == ')' ? Calculator.ErrUnmatchedParen
                : char.IsAsciiDigit(_s[_pos]) || _s[_pos] == '.' ? Calculator.ErrMissingOperator : Calculator.ErrUnexpected);
        }
        if (_error is null && value.IsDouble)
        {
            if (double.IsNaN(value.Dbl)) Fail(Calculator.ErrNotReal);
            else if (double.IsInfinity(value.Dbl)) Fail(Calculator.ErrTooBig);
        }
        if (_error is null && target is CalcTarget.Hex or CalcTarget.Bin && !Calculator.Settle(value).TryInteger(out _))
            Fail(Calculator.ErrNotWhole);
        return _error is { } error
            ? new CalcResult(default, error, _errorAt, CalcTarget.Auto, 0, _bytes, false)
            : new CalcResult(value, null, 0, target, unit, _bytes, _ops > 0);
    }

    // ---- scanning ------------------------------------------------------------------------------------------------

    private void Fail(string message)
    {
        if (_error is not null) return;
        _error = message;
        _errorAt = _pos;
    }

    private void Emit(string text) => _out?.Append(text);
    private void Emit(ReadOnlySpan<char> text) => _out?.Append(text);

    private void SkipSpace()
    {
        while (_pos < _s.Length && char.IsWhiteSpace(_s[_pos])) _pos++;
    }

    private char Peek()
    {
        SkipSpace();
        return _pos < _s.Length ? _s[_pos] : '\0';
    }

    private char PeekAt(int offset) => _pos + offset < _s.Length ? _s[_pos + offset] : '\0';

    /// <summary>The ASCII letters at the cursor (after spaces), not consumed.</summary>
    private ReadOnlySpan<char> PeekWord()
    {
        SkipSpace();
        int end = _pos;
        while (end < _s.Length && char.IsAsciiLetter(_s[end])) end++;
        return _s[_pos..end];
    }

    private static bool IsKeyword(ReadOnlySpan<char> word) =>
        Calculator.Is(word, "mod") || Calculator.Is(word, "of") || Calculator.Is(word, "in") || Calculator.Is(word, "to")
        || Calculator.Is(word, "deg");

    /// <summary>A <c>%</c> at the cursor is a percent sign (not the remainder) when no operand follows it.</summary>
    private bool PercentIsPostfix()
    {
        int at = _pos + 1;
        while (at < _s.Length && char.IsWhiteSpace(_s[at])) at++;
        if (at >= _s.Length) return true;
        char c = _s[at];
        if (c is ')' or ',' or ';' or '+' or '-' or '−' or '*' or '/' or '^' or '%' or '×' or '÷') return true;
        int end = at;
        while (end < _s.Length && char.IsAsciiLetter(_s[end])) end++;
        return end > at && IsKeyword(_s[at..end]);
    }

    // ---- grammar -------------------------------------------------------------------------------------------------

    /// <summary>expr := term (('+' | '-') term)*; a percent term after + or - is a percent of the left side.</summary>
    private CalcValue ParseExpr(out bool percent)
    {
        var left = ParseTerm(out percent);
        while (_error is null)
        {
            char c = Peek();
            if (c is not ('+' or '-' or '−')) break;
            _pos++;
            bool add = c == '+';
            Emit(add ? " + " : " - ");
            var right = ParseTerm(out bool rightPercent);
            if (_error is not null) return default;
            if (rightPercent) right = Calculator.Mul(left, right);
            left = add ? Calculator.Add(left, right) : Calculator.Sub(left, right);
            percent = false;
            _ops++;
        }
        return left;
    }

    /// <summary>term := unary (('*' | '/' | '%' | 'mod' | 'of' | implicit) unary)*.</summary>
    private CalcValue ParseTerm(out bool percent)
    {
        var left = ParseUnary(out percent);
        while (_error is null)
        {
            char c = Peek();
            int op;     // 1 multiply, 2 divide, 3 remainder, 4 of, 5 implicit
            if ((c is '*' && PeekAt(1) != '*') || c == '×') { _pos++; op = 1; Emit(" × "); }
            else if (c is '/' or '÷') { _pos++; op = 2; Emit(" ÷ "); }
            else if (c == '%') { _pos++; op = 3; Emit(" mod "); }
            else if (c == '(' || c == 'π') { op = 5; Emit(" × "); }
            else if (char.IsAsciiDigit(c) || c == '.') { Fail(Calculator.ErrMissingOperator); return default; }
            else if (char.IsAsciiLetter(c))
            {
                var word = PeekWord();
                if (Calculator.Is(word, "mod")) { _pos += word.Length; op = 3; Emit(" mod "); }
                else if (Calculator.Is(word, "of"))
                {
                    if (!percent) { Fail(Calculator.ErrOfNeedsPercent); return default; }
                    _pos += word.Length;
                    op = 4;
                    Emit(" of ");
                }
                else if (IsKeyword(word) || Calculator.UnitPower(word) >= 0) break;
                else { op = 5; Emit(" × "); }
            }
            else break;

            var right = ParseUnary(out _);
            if (_error is not null) return default;
            CalcValue? result = op switch
            {
                2 => Calculator.Div(left, right),
                3 => Calculator.Mod(left, right),
                _ => Calculator.Mul(left, right),
            };
            if (result is not { } value) { Fail(Calculator.ErrDivideByZero); return default; }
            left = value;
            percent = false;
            _ops++;
        }
        return left;
    }

    /// <summary>unary := ('-' | '+') unary | power.</summary>
    private CalcValue ParseUnary(out bool percent)
    {
        char c = Peek();
        if (c is '-' or '−' or '+')
        {
            if (++_depth > Calculator.MaxDepth) { Fail(Calculator.ErrTooDeep); percent = false; return default; }
            _pos++;
            if (c != '+') Emit("-");
            var v = ParseUnary(out percent);
            _depth--;
            return c == '+' ? v : Calculator.Negate(v);
        }
        return ParsePower(out percent);
    }

    /// <summary>power := postfix ('^' unary)?; the exponent is a unary, so <c>^</c> groups right to left.</summary>
    private CalcValue ParsePower(out bool percent)
    {
        var b = ParsePostfix(out percent);
        if (_error is not null) return default;
        char c = Peek();
        bool caret = c == '^', stars = c == '*' && PeekAt(1) == '*';
        if (!caret && !stars) return b;
        _pos += caret ? 1 : 2;
        Emit("^");
        if (++_depth > Calculator.MaxDepth) { Fail(Calculator.ErrTooDeep); return default; }
        var e = ParseUnary(out _);
        _depth--;
        if (_error is not null) return default;
        percent = false;
        _ops++;
        if (Calculator.Pow(b, e) is not { } result) { Fail(Calculator.ErrDivideByZero); return default; }
        if (result.IsDouble && double.IsNaN(result.Dbl)) { Fail(Calculator.ErrNotReal); return default; }
        return result;
    }

    /// <summary>postfix := primary ('%' | '°' | 'deg' | byte unit)*.</summary>
    private CalcValue ParsePostfix(out bool percent)
    {
        percent = false;
        var v = ParsePrimary();
        while (_error is null)
        {
            char c = Peek();
            if (c == '%' && PercentIsPostfix())
            {
                _pos++;
                Emit("%");
                v = Calculator.Div(v, CalcValue.Of(100m))!.Value;
                percent = true;
                _ops++;
            }
            else if (c == '°')
            {
                _pos++;
                Emit("°");
                v = Degrees(v);
            }
            else if (char.IsAsciiLetter(c))
            {
                var word = PeekWord();
                if (Calculator.Is(word, "deg"))
                {
                    _pos += word.Length;
                    Emit("°");
                    v = Degrees(v);
                }
                else if (Calculator.UnitPower(word) is >= 0 and var power)
                {
                    _pos += word.Length;
                    Emit(" " + Calculator.UnitNames[power]);
                    v = Calculator.Mul(v, CalcValue.Of(Calculator.UnitFactor(power)));
                    _bytes = true;
                    percent = false;
                }
                else break;
            }
            else break;
        }
        return v;
    }

    private CalcValue Degrees(CalcValue v)
    {
        _ops++;
        return CalcValue.Of(v.AsDouble * Math.PI / 180);
    }

    private CalcValue ParsePrimary()
    {
        char c = Peek();
        if (c == '\0') { Fail(Calculator.ErrIncomplete); return default; }
        if (char.IsAsciiDigit(c) || c == '.') return ParseNumber();
        if (c == '(')
        {
            if (++_depth > Calculator.MaxDepth) { Fail(Calculator.ErrTooDeep); return default; }
            _pos++;
            Emit("(");
            bool groups = _groups;
            _groups = true;
            var v = ParseExpr(out _);
            _groups = groups;
            _depth--;
            if (_error is not null) return default;
            if (Peek() != ')') { Fail(_pos >= _s.Length ? Calculator.ErrIncomplete : Calculator.ErrMissingParen); return default; }
            _pos++;
            Emit(")");
            return v;
        }
        if (c == 'π') { _pos++; Emit("π"); return CalcValue.Of(Math.PI); }
        if (c == ')') { Fail(Calculator.ErrIncomplete); return default; }
        if (!char.IsAsciiLetter(c)) { Fail(Calculator.ErrUnexpected); return default; }

        var word = PeekWord();
        if (Calculator.Is(word, "pi")) { _pos += 2; Emit("π"); return CalcValue.Of(Math.PI); }
        if (Calculator.Is(word, "e")) { _pos += 1; Emit("e"); return CalcValue.Of(Math.E); }
        if (Calculator.Is(word, "ans"))
        {
            _pos += 3;
            Emit("ans");
            if (_ans is not { } ans) { Fail(Calculator.ErrNoAns); return default; }
            return ans;
        }
        var function = FunctionOf(word);
        if (function == Fn.None) { Fail(Calculator.ErrUnknownName); return default; }
        _pos += word.Length;
        Emit(FunctionNames[(int)function]);
        if (Peek() != '(')
        {
            Fail(_pos >= _s.Length ? Calculator.ErrIncomplete : $"Write {FunctionNames[(int)function]}(…)");
            return default;
        }
        return ParseCall(function);
    }

    private CalcValue ParseCall(Fn function)
    {
        if (++_depth > Calculator.MaxDepth) { Fail(Calculator.ErrTooDeep); return default; }
        _pos++;
        Emit("(");
        Span<CalcValue> args = stackalloc CalcValue[MaxArgs];
        int count = 0;
        bool groups = _groups;
        _groups = false;
        while (true)
        {
            var arg = ParseExpr(out _);
            if (_error is not null) return default;
            if (count == MaxArgs) { Fail(Calculator.ErrArguments); return default; }
            args[count++] = arg;
            char c = Peek();
            if (c is ',' or ';') { _pos++; Emit(", "); continue; }
            if (c == ')') { _pos++; Emit(")"); break; }
            Fail(_pos >= _s.Length ? Calculator.ErrIncomplete : Calculator.ErrMissingParen);
            return default;
        }
        _groups = groups;
        _depth--;
        _ops++;
        return Call(function, args[..count]);
    }

    // ---- numbers -------------------------------------------------------------------------------------------------

    private CalcValue ParseNumber()
    {
        if (_s[_pos] == '0' && PeekAt(1) is 'x' or 'X' ) return ParseRadix(16);
        if (_s[_pos] == '0' && PeekAt(1) is 'b' or 'B' && PeekAt(2) is '0' or '1') return ParseRadix(2);

        int start = _pos;
        Span<char> digits = stackalloc char[80];
        int n = 0, inGroup = 0;
        bool dot = false, comma = false, any = false;
        while (_pos < _s.Length)
        {
            char c = _s[_pos];
            if (char.IsAsciiDigit(c))
            {
                if (n == digits.Length) { Fail(Calculator.ErrBadNumber); return default; }
                digits[n++] = c;
                inGroup++;
                any = true;
                _pos++;
            }
            else if (c == '_' && _pos > start && char.IsAsciiDigit(_s[_pos - 1]) && char.IsAsciiDigit(PeekAt(1))) _pos++;
            else if (c == ',' && _groups && !dot)
            {
                // 1,234,567: a first group of one to three digits, then groups of exactly three.
                bool three = char.IsAsciiDigit(PeekAt(1)) && char.IsAsciiDigit(PeekAt(2)) && char.IsAsciiDigit(PeekAt(3))
                    && !char.IsAsciiDigit(PeekAt(4));
                bool lead = comma ? inGroup == 3 : inGroup is >= 1 and <= 3;
                if (!three || !lead) { Fail(Calculator.ErrBadSeparator); return default; }
                comma = true;
                inGroup = 0;
                _pos++;
            }
            else if (c == '.')
            {
                if (dot) { Fail(Calculator.ErrBadNumber); return default; }
                if (n == digits.Length) { Fail(Calculator.ErrBadNumber); return default; }
                dot = true;
                digits[n++] = '.';
                _pos++;
            }
            else if (c is 'e' or 'E' && any
                && (char.IsAsciiDigit(PeekAt(1)) || PeekAt(1) is '+' or '-' && char.IsAsciiDigit(PeekAt(2))))
            {
                if (n + 2 >= digits.Length) { Fail(Calculator.ErrBadNumber); return default; }
                digits[n++] = 'e';
                _pos++;
                if (_s[_pos] is '+' or '-') digits[n++] = _s[_pos++];
                int expDigits = 0;
                while (_pos < _s.Length && char.IsAsciiDigit(_s[_pos]))
                {
                    if (n == digits.Length || ++expDigits > 4) { Fail(Calculator.ErrBadNumber); return default; }
                    digits[n++] = _s[_pos++];
                }
                break;
            }
            else break;
        }
        if (!any) { Fail(Calculator.ErrBadNumber); return default; }
        Emit(_s[start.._pos]);

        var text = digits[..n];
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double x))
        {
            Fail(Calculator.ErrBadNumber);
            return default;
        }
        if (double.IsInfinity(x)) { Fail(Calculator.ErrTooBig); return default; }
        double abs = Math.Abs(x);
        if (abs != 0 && (abs < 1e-12 || abs >= 7.9e28)) return CalcValue.Of(x);
        return decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? CalcValue.Of(d) : CalcValue.Of(x);
    }

    /// <summary><c>0x…</c> or <c>0b…</c>, with <c>_</c> between digits.</summary>
    private CalcValue ParseRadix(int radix)
    {
        int start = _pos;
        _pos += 2;
        decimal value = 0;
        int count = 0;
        while (_pos < _s.Length)
        {
            char c = _s[_pos];
            int digit = c switch
            {
                >= '0' and <= '9' => c - '0',
                >= 'a' and <= 'f' => c - 'a' + 10,
                >= 'A' and <= 'F' => c - 'A' + 10,
                '_' when count > 0 => -2,
                _ => -1,
            };
            if (digit == -2) { _pos++; continue; }
            if (digit < 0 || digit >= radix) break;
            try { value = value * radix + digit; }
            catch (OverflowException) { Fail(Calculator.ErrTooBig); return default; }
            count++;
            _pos++;
        }
        // 0b102: a digit that isn't binary.
        if (count == 0 || _s[_pos - 1] == '_' || radix == 2 && _pos < _s.Length && char.IsAsciiDigit(_s[_pos]))
        {
            Fail(Calculator.ErrBadNumber);
            return default;
        }
        Emit(_s[start.._pos]);
        _ops++;
        return CalcValue.Of(value);
    }

    // ---- functions -----------------------------------------------------------------------------------------------

    private enum Fn { None, Sqrt, Abs, Round, Floor, Ceil, Min, Max, Log, Ln, Sin, Cos, Tan }

    private static readonly string[] FunctionNames = ["", "sqrt", "abs", "round", "floor", "ceil", "min", "max", "log", "ln", "sin", "cos", "tan"];

    private static Fn FunctionOf(ReadOnlySpan<char> word)
    {
        for (int i = 1; i < FunctionNames.Length; i++)
            if (Calculator.Is(word, FunctionNames[i])) return (Fn)i;
        if (Calculator.Is(word, "ceiling")) return Fn.Ceil;
        return Fn.None;
    }

    private const double TrigZero = 1e-15;

    private CalcValue Call(Fn function, scoped ReadOnlySpan<CalcValue> args)
    {
        bool one = args.Length == 1;
        switch (function)
        {
            case Fn.Min or Fn.Max:
            {
                var best = args[0];
                for (int i = 1; i < args.Length; i++)
                {
                    var a = args[i];
                    int cmp = !a.IsDouble && !best.IsDouble ? a.Dec.CompareTo(best.Dec) : a.AsDouble.CompareTo(best.AsDouble);
                    if (function == Fn.Min ? cmp < 0 : cmp > 0) best = a;
                }
                return best;
            }
            case Fn.Round:
            {
                if (args.Length > 2) break;
                int places = 0;
                if (args.Length == 2)
                {
                    if (!args[1].TryInteger(out var p) || p < 0 || p > 15) { Fail("round's places must be 0–15"); return default; }
                    places = (int)p;
                }
                var x = args[0];
                return x.IsDouble
                    ? CalcValue.Of(Math.Round(x.Dbl, places, MidpointRounding.AwayFromZero))
                    : CalcValue.Of(Math.Round(x.Dec, places, MidpointRounding.AwayFromZero));
            }
            case Fn.Log:
            {
                if (args.Length > 2) break;
                double x = args[0].AsDouble;
                if (x <= 0) { Fail("log needs a number above 0"); return default; }
                if (args.Length == 1) return CalcValue.Of(Math.Log10(x));
                double b = args[1].AsDouble;
                if (b <= 0 || b == 1) { Fail("log's base must be above 0 and not 1"); return default; }
                return CalcValue.Of(Math.Log(x) / Math.Log(b));
            }
        }
        if (function is Fn.Round or Fn.Log) { Fail(Calculator.ErrArguments); return default; }
        if (!one) { Fail($"{FunctionNames[(int)function]} takes one value"); return default; }
        var v = args[0];
        switch (function)
        {
            case Fn.Abs: return v.IsDouble ? CalcValue.Of(Math.Abs(v.Dbl)) : CalcValue.Of(Math.Abs(v.Dec));
            case Fn.Floor: return v.IsDouble ? CalcValue.Of(Math.Floor(v.Dbl)) : CalcValue.Of(Math.Floor(v.Dec));
            case Fn.Ceil: return v.IsDouble ? CalcValue.Of(Math.Ceiling(v.Dbl)) : CalcValue.Of(Math.Ceiling(v.Dec));
            case Fn.Sqrt:
            {
                if (v.IsNegative) { Fail("Square root of a negative number"); return default; }
                double r = Math.Sqrt(v.AsDouble);
                // A perfect square stays exact.
                if (!v.IsDouble && r < 1e14 && Math.Floor(r) == r && (decimal)r * (decimal)r == v.Dec) return CalcValue.Of((decimal)r);
                return CalcValue.Of(r);
            }
            case Fn.Ln:
            {
                double x = v.AsDouble;
                if (x <= 0) { Fail("ln needs a number above 0"); return default; }
                return CalcValue.Of(Math.Log(x));
            }
            case Fn.Sin: return CalcValue.Of(SnapZero(Math.Sin(v.AsDouble)));
            case Fn.Cos: return CalcValue.Of(SnapZero(Math.Cos(v.AsDouble)));
            case Fn.Tan:
            {
                double x = v.AsDouble;
                if (Math.Abs(Math.Cos(x)) < TrigZero) { Fail("tan isn't defined there"); return default; }
                return CalcValue.Of(SnapZero(Math.Tan(x)));
            }
        }
        Fail(Calculator.ErrArguments);
        return default;
    }

    /// <summary>sin(π) is 1.2e-16 in double: shown as 0.</summary>
    private static double SnapZero(double x) => Math.Abs(x) < TrigZero ? 0 : x;
}
