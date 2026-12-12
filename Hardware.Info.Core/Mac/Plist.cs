using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Xml;

namespace Hardware.Info.Mac
{
    /// <summary>
    /// Reads XML property lists, as printed by <c>system_profiler -xml</c>, <c>ioreg -a</c> and <c>diskutil -plist</c>.
    /// </summary>
    /// <remarks>
    /// Values become <see cref="Dictionary{TKey,TValue}"/> (string keys), <see cref="List{T}"/>, <see cref="string"/>,
    /// <see cref="long"/> (or <see cref="ulong"/> above <see cref="long.MaxValue"/>, as ioreg prints), <see cref="double"/>,
    /// <see cref="bool"/>, <see cref="DateTime"/> (UTC) and <see cref="byte"/>[].
    /// Uses only <see cref="XmlReader"/>, so it stays trim and AOT safe.
    /// </remarks>
    internal static class Plist
    {
        /// <summary>
        /// Parses the first property list in <paramref name="text"/>.
        /// Returns null if there is none or it is malformed.
        /// </summary>
        public static object? Parse(string text)
        {
            // Some tools print other lines before or after the document.
            int start = text.IndexOf("<?xml", StringComparison.Ordinal);

            if (start < 0)
                start = text.IndexOf("<plist", StringComparison.Ordinal);

            if (start < 0)
                return null;

            int end = text.IndexOf("</plist>", start, StringComparison.Ordinal);

            if (end < 0)
                return null;

            string xml = text.Substring(start, end + "</plist>".Length - start);

            XmlReaderSettings settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Ignore,
                XmlResolver = null,
                IgnoreComments = true,
                IgnoreProcessingInstructions = true,
                IgnoreWhitespace = true
            };

            try
            {
                using StringReader stringReader = new StringReader(xml);
                using XmlReader reader = XmlReader.Create(stringReader, settings);

                if (!reader.ReadToFollowing("plist"))
                    return null;

                if (reader.IsEmptyElement)
                    return null;

                reader.Read();

                return reader.NodeType == XmlNodeType.Element ? ReadValue(reader) : null;
            }
            catch (XmlException)
            {
                return null;
            }
            catch (FormatException)
            {
                return null;
            }
        }

        /// <summary>
        /// Reads the value element the reader is on and leaves the reader on the node after it.
        /// </summary>
        private static object? ReadValue(XmlReader reader)
        {
            string name = reader.Name;

            switch (name)
            {
                case "dict":
                    return ReadDict(reader);
                case "array":
                    return ReadArray(reader);
                case "true":
                    reader.Skip();
                    return true;
                case "false":
                    reader.Skip();
                    return false;
            }

            string content = ReadText(reader);

            switch (name)
            {
                case "string":
                    return content;
                case "integer":
                    return ParseInteger(content.Trim());
                case "real":
                    return double.Parse(content.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture);
                case "date":
                    return DateTime.Parse(content.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal);
                case "data":
                    return Convert.FromBase64String(RemoveWhitespace(content));
                default:
                    return content;
            }
        }

        private static Dictionary<string, object?> ReadDict(XmlReader reader)
        {
            Dictionary<string, object?> dict = new Dictionary<string, object?>();

            if (reader.IsEmptyElement)
            {
                reader.Read();
                return dict;
            }

            reader.Read();

            while (reader.NodeType == XmlNodeType.Element)
            {
                if (reader.Name != "key")
                {
                    reader.Skip();
                    continue;
                }

                string key = ReadText(reader);

                if (reader.NodeType != XmlNodeType.Element)
                    break;

                dict[key] = ReadValue(reader);
            }

            if (reader.NodeType == XmlNodeType.EndElement)
                reader.Read();

            return dict;
        }

        private static List<object?> ReadArray(XmlReader reader)
        {
            List<object?> list = new List<object?>();

            if (reader.IsEmptyElement)
            {
                reader.Read();
                return list;
            }

            reader.Read();

            while (reader.NodeType == XmlNodeType.Element)
            {
                list.Add(ReadValue(reader));
            }

            if (reader.NodeType == XmlNodeType.EndElement)
                reader.Read();

            return list;
        }

        /// <summary>
        /// Reads the text of the element the reader is on and leaves the reader on the node after it.
        /// </summary>
        private static string ReadText(XmlReader reader)
        {
            if (reader.IsEmptyElement)
            {
                reader.Read();
                return string.Empty;
            }

            return reader.ReadElementContentAsString();
        }

        private static object ParseInteger(string text)
        {
            if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out long value))
                return value;

            if (ulong.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out ulong unsignedValue))
                return unsignedValue;

            if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                && ulong.TryParse(text.Substring(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong hexValue))
                return hexValue;

            throw new FormatException($"Invalid plist integer: {text}");
        }

        private static string RemoveWhitespace(string text)
        {
            char[] chars = new char[text.Length];
            int count = 0;

            foreach (char c in text)
            {
                if (!char.IsWhiteSpace(c))
                    chars[count++] = c;
            }

            return new string(chars, 0, count);
        }

        /// <summary>Returns <c>dict[key]</c> as a string, or an empty string.</summary>
        public static string GetString(this Dictionary<string, object?> dict, string key)
        {
            return dict.TryGetValue(key, out object? value) && value is string text ? text : string.Empty;
        }

        /// <summary>Returns <c>dict[key]</c> as an unsigned integer, or 0 if it is missing, negative or not an integer.</summary>
        public static ulong GetUInt64(this Dictionary<string, object?> dict, string key)
        {
            if (!dict.TryGetValue(key, out object? value))
                return 0;

            return value switch
            {
                long number when number >= 0 => (ulong)number,
                ulong number => number,
                _ => 0
            };
        }

        /// <summary>Returns <c>dict[key]</c> as a bool, or false.</summary>
        public static bool GetBool(this Dictionary<string, object?> dict, string key)
        {
            return dict.TryGetValue(key, out object? value) && value is bool flag && flag;
        }

        /// <summary>Returns <c>dict[key]</c> as a dictionary, or null.</summary>
        public static Dictionary<string, object?>? GetDict(this Dictionary<string, object?> dict, string key)
        {
            return dict.TryGetValue(key, out object? value) ? value as Dictionary<string, object?> : null;
        }

        /// <summary>Returns the dictionaries in the array <c>dict[key]</c>, skipping other values.</summary>
        public static IEnumerable<Dictionary<string, object?>> GetDicts(this Dictionary<string, object?> dict, string key)
        {
            if (dict.TryGetValue(key, out object? value) && value is List<object?> list)
            {
                foreach (object? item in list)
                {
                    if (item is Dictionary<string, object?> child)
                        yield return child;
                }
            }
        }
    }
}
