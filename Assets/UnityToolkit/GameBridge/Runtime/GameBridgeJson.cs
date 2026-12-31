using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace GameBridgeRuntime
{
    /// <summary>
    /// Dependency-free JSON writer and reader used by the bridge.
    /// Providers and actions should return primitives, dictionaries and sequences;
    /// Unity types such as Vector3 must be converted by the adapter.
    /// </summary>
    internal static class GameBridgeJson
    {
        private const int MaxDepth = 32;

        #region Writing

        public static string Serialize(object value)
        {
            var builder = new StringBuilder(256);
            WriteValue(builder, value, 0);
            return builder.ToString();
        }

        private static void WriteValue(StringBuilder builder, object value, int depth)
        {
            if (depth > MaxDepth)
            {
                builder.Append("null");
                return;
            }

            if (value == null)
            {
                builder.Append("null");
                return;
            }

            var unityObject = value as UnityEngine.Object;
            if (unityObject != null && unityObject == null)
            {
                builder.Append("null");
                return;
            }

            if (value is string)
            {
                WriteString(builder, (string)value);
                return;
            }

            if (value is char)
            {
                WriteString(builder, value.ToString());
                return;
            }

            if (value is bool)
            {
                builder.Append((bool)value ? "true" : "false");
                return;
            }

            if (value is Enum)
            {
                WriteString(builder, value.ToString());
                return;
            }

            if (value is float)
            {
                var number = (float)value;
                if (float.IsNaN(number) || float.IsInfinity(number))
                {
                    builder.Append("null");
                }
                else
                {
                    builder.Append(number.ToString("R", CultureInfo.InvariantCulture));
                }
                return;
            }

            if (value is double)
            {
                var number = (double)value;
                if (double.IsNaN(number) || double.IsInfinity(number))
                {
                    builder.Append("null");
                }
                else
                {
                    builder.Append(number.ToString("R", CultureInfo.InvariantCulture));
                }
                return;
            }

            if (value is decimal)
            {
                builder.Append(((decimal)value).ToString(CultureInfo.InvariantCulture));
                return;
            }

            if (value is DateTime)
            {
                WriteString(builder, ((DateTime)value).ToUniversalTime().ToString("o", CultureInfo.InvariantCulture));
                return;
            }

            if (value is DateTimeOffset)
            {
                WriteString(builder, ((DateTimeOffset)value).ToUniversalTime().ToString("o", CultureInfo.InvariantCulture));
                return;
            }

            if (value is Guid)
            {
                WriteString(builder, value.ToString());
                return;
            }

            if (IsInteger(value))
            {
                builder.Append(Convert.ToString(value, CultureInfo.InvariantCulture));
                return;
            }

            var dictionary = value as IDictionary;
            if (dictionary != null)
            {
                WriteDictionary(builder, dictionary, depth);
                return;
            }

            var enumerable = value as IEnumerable;
            if (enumerable != null)
            {
                WriteArray(builder, enumerable, depth);
                return;
            }

            WriteString(builder, Convert.ToString(value, CultureInfo.InvariantCulture));
        }

        private static void WriteDictionary(StringBuilder builder, IDictionary dictionary, int depth)
        {
            builder.Append('{');
            bool first = true;
            foreach (DictionaryEntry entry in dictionary)
            {
                if (!first)
                {
                    builder.Append(',');
                }
                first = false;

                var key = Convert.ToString(entry.Key, CultureInfo.InvariantCulture);
                WriteString(builder, key ?? string.Empty);
                builder.Append(':');
                WriteValue(builder, entry.Value, depth + 1);
            }
            builder.Append('}');
        }

        private static void WriteArray(StringBuilder builder, IEnumerable enumerable, int depth)
        {
            builder.Append('[');
            bool first = true;
            foreach (var item in enumerable)
            {
                if (!first)
                {
                    builder.Append(',');
                }
                first = false;
                WriteValue(builder, item, depth + 1);
            }
            builder.Append(']');
        }

        private static void WriteString(StringBuilder builder, string value)
        {
            if (value == null)
            {
                builder.Append("null");
                return;
            }

            builder.Append('"');
            for (int i = 0; i < value.Length; i++)
            {
                var character = value[i];
                switch (character)
                {
                    case '"':
                        builder.Append("\\\"");
                        break;
                    case '\\':
                        builder.Append("\\\\");
                        break;
                    case '\b':
                        builder.Append("\\b");
                        break;
                    case '\f':
                        builder.Append("\\f");
                        break;
                    case '\n':
                        builder.Append("\\n");
                        break;
                    case '\r':
                        builder.Append("\\r");
                        break;
                    case '\t':
                        builder.Append("\\t");
                        break;
                    default:
                        if (character < 0x20)
                        {
                            builder.Append("\\u");
                            builder.Append(((int)character).ToString("x4", CultureInfo.InvariantCulture));
                        }
                        else
                        {
                            builder.Append(character);
                        }
                        break;
                }
            }
            builder.Append('"');
        }

        private static bool IsInteger(object value)
        {
            return value is byte || value is sbyte ||
                   value is short || value is ushort ||
                   value is int || value is uint ||
                   value is long || value is ulong;
        }

        #endregion

        #region Reading

        /// <summary>
        /// Parses JSON text into Dictionary&lt;string, object&gt;, List&lt;object&gt;,
        /// string, long, double, bool or null. Throws <see cref="FormatException"/>
        /// on malformed input.
        /// </summary>
        public static object Parse(string text)
        {
            if (text == null)
            {
                throw new FormatException("Input is null.");
            }

            var reader = new Reader(text);
            reader.SkipWhitespace();
            var value = reader.ReadValue(0);
            reader.SkipWhitespace();
            if (!reader.AtEnd)
            {
                throw new FormatException("Trailing characters at position " + reader.Position + ".");
            }
            return value;
        }

        /// <summary>Parses a JSON object body; returns null for empty input.</summary>
        public static Dictionary<string, object> ParseObjectOrNull(string text, out string error)
        {
            error = null;
            if (string.IsNullOrEmpty(text))
            {
                return null;
            }

            try
            {
                var parsed = Parse(text);
                if (parsed == null)
                {
                    return null;
                }

                var dictionary = parsed as Dictionary<string, object>;
                if (dictionary == null)
                {
                    error = "The JSON body must be an object.";
                    return null;
                }
                return dictionary;
            }
            catch (FormatException ex)
            {
                error = ex.Message;
                return null;
            }
        }

        private sealed class Reader
        {
            private readonly string _text;
            private int _index;

            public Reader(string text)
            {
                _text = text;
                _index = 0;
            }

            public bool AtEnd
            {
                get { return _index >= _text.Length; }
            }

            public int Position
            {
                get { return _index; }
            }

            public void SkipWhitespace()
            {
                while (_index < _text.Length)
                {
                    var c = _text[_index];
                    if (c == ' ' || c == '\t' || c == '\r' || c == '\n')
                    {
                        _index++;
                        continue;
                    }
                    break;
                }
            }

            public object ReadValue(int depth)
            {
                if (depth > MaxDepth)
                {
                    throw new FormatException("JSON nesting is too deep (limit " + MaxDepth + ").");
                }

                SkipWhitespace();
                if (AtEnd)
                {
                    throw new FormatException("Unexpected end of JSON input.");
                }

                var c = _text[_index];
                switch (c)
                {
                    case '{':
                        return ReadObject(depth);
                    case '[':
                        return ReadArray(depth);
                    case '"':
                        return ReadString();
                    case 't':
                        Expect("true");
                        return true;
                    case 'f':
                        Expect("false");
                        return false;
                    case 'n':
                        Expect("null");
                        return null;
                    default:
                        if (c == '-' || (c >= '0' && c <= '9'))
                        {
                            return ReadNumber();
                        }
                        throw new FormatException("Unexpected character '" + c + "' at position " + _index + ".");
                }
            }

            private Dictionary<string, object> ReadObject(int depth)
            {
                var result = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
                _index++; // '{'
                SkipWhitespace();
                if (!AtEnd && _text[_index] == '}')
                {
                    _index++;
                    return result;
                }

                while (true)
                {
                    SkipWhitespace();
                    if (AtEnd || _text[_index] != '"')
                    {
                        throw new FormatException("Expected a property name at position " + _index + ".");
                    }

                    var key = ReadString();
                    SkipWhitespace();
                    if (AtEnd || _text[_index] != ':')
                    {
                        throw new FormatException("Expected ':' after property '" + key + "'.");
                    }
                    _index++;

                    result[key] = ReadValue(depth + 1);

                    SkipWhitespace();
                    if (AtEnd)
                    {
                        throw new FormatException("Unterminated JSON object.");
                    }
                    if (_text[_index] == ',')
                    {
                        _index++;
                        continue;
                    }
                    if (_text[_index] == '}')
                    {
                        _index++;
                        return result;
                    }
                    throw new FormatException("Expected ',' or '}' at position " + _index + ".");
                }
            }

            private List<object> ReadArray(int depth)
            {
                var result = new List<object>();
                _index++; // '['
                SkipWhitespace();
                if (!AtEnd && _text[_index] == ']')
                {
                    _index++;
                    return result;
                }

                while (true)
                {
                    result.Add(ReadValue(depth + 1));
                    SkipWhitespace();
                    if (AtEnd)
                    {
                        throw new FormatException("Unterminated JSON array.");
                    }
                    if (_text[_index] == ',')
                    {
                        _index++;
                        continue;
                    }
                    if (_text[_index] == ']')
                    {
                        _index++;
                        return result;
                    }
                    throw new FormatException("Expected ',' or ']' at position " + _index + ".");
                }
            }

            private string ReadString()
            {
                _index++; // opening quote
                var builder = new StringBuilder(32);
                while (true)
                {
                    if (AtEnd)
                    {
                        throw new FormatException("Unterminated JSON string.");
                    }

                    var c = _text[_index++];
                    if (c == '"')
                    {
                        return builder.ToString();
                    }

                    if (c != '\\')
                    {
                        builder.Append(c);
                        continue;
                    }

                    if (AtEnd)
                    {
                        throw new FormatException("Unterminated escape sequence.");
                    }

                    var escape = _text[_index++];
                    switch (escape)
                    {
                        case '"': builder.Append('"'); break;
                        case '\\': builder.Append('\\'); break;
                        case '/': builder.Append('/'); break;
                        case 'b': builder.Append('\b'); break;
                        case 'f': builder.Append('\f'); break;
                        case 'n': builder.Append('\n'); break;
                        case 'r': builder.Append('\r'); break;
                        case 't': builder.Append('\t'); break;
                        case 'u':
                            if (_index + 4 > _text.Length)
                            {
                                throw new FormatException("Truncated \\u escape.");
                            }
                            var hex = _text.Substring(_index, 4);
                            int code;
                            if (!int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out code))
                            {
                                throw new FormatException("Invalid \\u escape: " + hex);
                            }
                            builder.Append((char)code);
                            _index += 4;
                            break;
                        default:
                            throw new FormatException("Unsupported escape '\\" + escape + "'.");
                    }
                }
            }

            private object ReadNumber()
            {
                var start = _index;
                if (!AtEnd && _text[_index] == '-')
                {
                    _index++;
                }
                while (!AtEnd && _text[_index] >= '0' && _text[_index] <= '9')
                {
                    _index++;
                }

                var isFloat = false;
                if (!AtEnd && _text[_index] == '.')
                {
                    isFloat = true;
                    _index++;
                    while (!AtEnd && _text[_index] >= '0' && _text[_index] <= '9')
                    {
                        _index++;
                    }
                }

                if (!AtEnd && (_text[_index] == 'e' || _text[_index] == 'E'))
                {
                    isFloat = true;
                    _index++;
                    if (!AtEnd && (_text[_index] == '+' || _text[_index] == '-'))
                    {
                        _index++;
                    }
                    while (!AtEnd && _text[_index] >= '0' && _text[_index] <= '9')
                    {
                        _index++;
                    }
                }

                var text = _text.Substring(start, _index - start);
                if (!isFloat)
                {
                    long integer;
                    if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out integer))
                    {
                        return integer;
                    }
                }

                double number;
                if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out number))
                {
                    return number;
                }

                throw new FormatException("Invalid number: " + text);
            }

            private void Expect(string literal)
            {
                if (_index + literal.Length > _text.Length ||
                    string.CompareOrdinal(_text, _index, literal, 0, literal.Length) != 0)
                {
                    throw new FormatException("Expected '" + literal + "' at position " + _index + ".");
                }
                _index += literal.Length;
            }
        }

        #endregion
    }
}
