using System.Text;

namespace Montab.Config;

/// <summary>
/// Sequential parsing of JSON text with no intermediate tree: the caller walks
/// the structure itself and reads values of the expected type. Any format violation is a
/// FormatException. Replaces System.Text.Json, which took ~15% of the exe.
/// </summary>
internal ref struct JsonReader
{
    readonly ReadOnlySpan<char> _text;
    int _pos;

    public JsonReader(ReadOnlySpan<char> text)
    {
        _text = text;
        _pos = 0;
    }

    /// <summary>Next significant character without advancing; '\0': the text has ended.</summary>
    char Peek()
    {
        while (_pos < _text.Length && _text[_pos] is ' ' or '\t' or '\r' or '\n')
            _pos++;
        return _pos < _text.Length ? _text[_pos] : '\0';
    }

    bool TryConsume(char c)
    {
        if (Peek() != c)
            return false;
        _pos++;
        return true;
    }

    public void Expect(char c)
    {
        if (!TryConsume(c))
            throw new FormatException();
    }

    /// <summary>
    /// Step through the items of an object or array: false means the closing bracket
    /// <paramref name="close"/> was met (and already read), true means another item follows.
    /// </summary>
    public bool NextElement(char close, ref bool first)
    {
        if (TryConsume(close))
            return false;
        if (!first)
            Expect(',');
        first = false;
        return true;
    }

    public void ExpectEnd()
    {
        if (Peek() != '\0')
            throw new FormatException();
    }

    public string ReadPropertyName()
    {
        string name = ReadString();
        Expect(':');
        return name;
    }

    public string ReadString()
    {
        Expect('"');
        var rest = _text[_pos..];
        int end = rest.IndexOfAny('"', '\\');
        if (end < 0)
            throw new FormatException();
        if (rest[end] == '"')
        {
            // The usual case: no escapes, the string is a ready-made slice
            _pos += end + 1;
            return new string(rest[..end]);
        }

        var sb = new StringBuilder(rest.Length);
        while (true)
        {
            if (_pos >= _text.Length)
                throw new FormatException();
            char c = _text[_pos++];
            if (c == '"')
                return sb.ToString();
            if (c != '\\')
            {
                sb.Append(c);
                continue;
            }

            if (_pos >= _text.Length)
                throw new FormatException();
            c = _text[_pos++];
            switch (c)
            {
                case '"' or '\\' or '/': sb.Append(c); break;
                case 'b': sb.Append('\b'); break;
                case 'f': sb.Append('\f'); break;
                case 'n': sb.Append('\n'); break;
                case 'r': sb.Append('\r'); break;
                case 't': sb.Append('\t'); break;
                case 'u': sb.Append(ReadHex4()); break;
                default: throw new FormatException();
            }
        }
    }

    char ReadHex4()
    {
        if (_pos + 4 > _text.Length)
            throw new FormatException();
        int value = 0;
        for (int i = 0; i < 4; i++)
        {
            char c = _text[_pos++];
            int digit = c switch
            {
                >= '0' and <= '9' => c - '0',
                >= 'a' and <= 'f' => c - 'a' + 10,
                >= 'A' and <= 'F' => c - 'A' + 10,
                _ => throw new FormatException(),
            };
            value = value << 4 | digit;
        }
        return (char)value;
    }

    /// <summary>
    /// A whole number read exactly (a double holds only 15–16 digits; window handles and
    /// FILETIME stamps need all 64 bits). Anything that isn't a plain integer is a FormatException.
    /// </summary>
    public long ReadInt64()
    {
        Peek(); // skip whitespace
        bool negative = TryConsume('-');
        int start = _pos;
        long value = 0;
        for (; _pos < _text.Length && _text[_pos] is >= '0' and <= '9'; _pos++)
            value = checked(value * 10 + (_text[_pos] - '0'));
        if (_pos == start || (_pos < _text.Length && _text[_pos] is '.' or 'e' or 'E'))
            throw new FormatException();
        return negative ? -value : value;
    }

    /// <summary>
    /// A decimal number per the JSON grammar. Up to 15 significant digits the result is the same
    /// as double.Parse; longer numbers may differ in the last bits.
    /// </summary>
    public double ReadNumber()
    {
        // The mantissa accumulates while the next digit is sure to fit in a ulong
        const ulong MantissaLimit = (ulong.MaxValue - 9) / 10;

        bool negative = TryConsume('-');
        ulong mantissa = 0;
        int scale = 0;

        int digits = 0;
        for (; _pos < _text.Length && _text[_pos] is >= '0' and <= '9'; _pos++, digits++)
        {
            if (mantissa <= MantissaLimit)
                mantissa = mantissa * 10 + (uint)(_text[_pos] - '0');
            else
                scale++;
        }
        if (digits == 0)
            throw new FormatException();

        if (_pos < _text.Length && _text[_pos] == '.')
        {
            _pos++;
            digits = 0;
            for (; _pos < _text.Length && _text[_pos] is >= '0' and <= '9'; _pos++, digits++)
            {
                if (mantissa <= MantissaLimit)
                {
                    mantissa = mantissa * 10 + (uint)(_text[_pos] - '0');
                    scale--;
                }
            }
            if (digits == 0)
                throw new FormatException();
        }

        if (_pos < _text.Length && _text[_pos] is 'e' or 'E')
        {
            _pos++;
            bool negativeExponent = false;
            if (_pos < _text.Length && _text[_pos] is '+' or '-')
                negativeExponent = _text[_pos++] == '-';
            int exponent = 0;
            digits = 0;
            for (; _pos < _text.Length && _text[_pos] is >= '0' and <= '9'; _pos++, digits++)
            {
                // Beyond 10^±400 a double can't tell the difference anyway: stop accumulating the exponent
                if (exponent < 1000)
                    exponent = exponent * 10 + (_text[_pos] - '0');
            }
            if (digits == 0)
                throw new FormatException();
            scale += negativeExponent ? -exponent : exponent;
        }

        double power = 1;
        for (int i = Math.Min(Math.Abs(scale), 400); i > 0; i--)
            power *= 10;
        double value = scale < 0 ? mantissa / power : mantissa * power;
        return negative ? -value : value;
    }

    public bool ReadBool()
    {
        Peek();
        var rest = _text[_pos..];
        if (rest.StartsWith("true"))
        {
            _pos += 4;
            return true;
        }
        if (rest.StartsWith("false"))
        {
            _pos += 5;
            return false;
        }
        throw new FormatException();
    }

    /// <summary>
    /// Skip a value of any type (an unknown field). No recursion: the file's nesting
    /// depth must not run into the stack.
    /// </summary>
    public void SkipValue()
    {
        int depth = 0;
        do
        {
            char c = Peek();
            switch (c)
            {
                case '"':
                    ReadString();
                    break;
                case '{' or '[':
                    depth++;
                    _pos++;
                    break;
                case '}' or ']':
                    depth--;
                    _pos++;
                    break;
                case ',' or ':' when depth > 0:
                    _pos++;
                    break;
                case ',' or ':' or '\0':
                    throw new FormatException();
                default:
                    // A literal: number, true, false, null
                    while (_pos < _text.Length
                        && _text[_pos] is not (' ' or '\t' or '\r' or '\n' or ',' or ':' or '{' or '}' or '[' or ']' or '"'))
                        _pos++;
                    break;
            }
        } while (depth > 0);

        if (depth < 0)
            throw new FormatException();
    }
}

internal static class JsonWriter
{
    /// <summary>A quoted string, escaped by the JSON rules.</summary>
    public static void AppendString(StringBuilder sb, string value)
    {
        sb.Append('"');
        foreach (char c in value)
        {
            if (c is '"' or '\\')
                sb.Append('\\').Append(c);
            else if (c < ' ')
                sb.Append("\\u00").Append(HexDigit(c >> 4)).Append(HexDigit(c & 0xF));
            else
                sb.Append(c);
        }
        sb.Append('"');
    }

    /// <summary>A number with fixed precision: up to six decimals, no trailing zeros.</summary>
    public static void AppendNumber(StringBuilder sb, double value)
    {
        const int Decimals = 6;
        const long Scale = 1_000_000;

        long scaled = (long)Math.Round(value * Scale);
        if (scaled < 0)
        {
            sb.Append('-');
            scaled = -scaled;
        }
        sb.Append(scaled / Scale);

        long fraction = scaled % Scale;
        if (fraction == 0)
            return;
        int width = Decimals;
        for (; fraction % 10 == 0; fraction /= 10)
            width--;
        Span<char> text = stackalloc char[Decimals];
        for (int i = width - 1; i >= 0; i--, fraction /= 10)
            text[i] = (char)('0' + fraction % 10);
        sb.Append('.').Append(text[..width]);
    }

    static char HexDigit(int value) => (char)(value < 10 ? '0' + value : 'a' + value - 10);
}
