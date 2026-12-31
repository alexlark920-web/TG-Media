global using static TExplorer.Texts;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;

namespace TExplorer
{
    /// <summary>
    /// The language of the interface. The Russian text in the code is also the key: Tr("Поиск") gives "Search" in English.
    /// Translations are in Texts.tsv: Russian, English, Ukrainian. A text that is missing there stays Russian; a test finds such texts.
    /// The installer uses this file too, so it has to build for .NET Framework.
    /// </summary>
    internal static class Texts
    {
        /// <summary>In the order of the choice in the settings. The names are not translated.</summary>
        public static readonly (string Id, string Name)[] Languages = [("ru", "Русский"), ("en", "English"), ("uk", "Українська")];

        private static Dictionary<string, string> _translations = [];

        public static string Language { get; private set; } = "ru";

        /// <summary>For the names of months.</summary>
        public static CultureInfo Culture { get; private set; } = CultureInfo.GetCultureInfo("ru-RU");

        /// <param name="language">An id from <see cref="Languages"/>, or anything else for the language of Windows.</param>
        public static void Use(string? language)
        {
            Language = Languages.Any(l => l.Id == language) ? language! : OfWindows(CultureInfo.CurrentUICulture.TwoLetterISOLanguageName);
            Culture = CultureInfo.GetCultureInfo(Language == "ru" ? "ru-RU" : Language == "uk" ? "uk-UA" : "en-US");
            _translations = Language == "ru" ? [] : Read(Language == "en" ? 1 : 2);
        }

        /// <summary>The language the user sees in Windows; English when there is no translation for it.</summary>
        public static string OfWindows(string windows) => Languages.Any(l => l.Id == windows) ? windows : "en";

        public static string Tr(string text) => _translations.TryGetValue(text, out var translated) ? translated : text;

        public static string Tr(TextHandler text) => string.Format(CultureInfo.CurrentCulture, Tr(text.Key), text.Values);

        /// <summary>The lines of the table: the key and both translations.</summary>
        public static IEnumerable<string[]> ReadAll()
        {
            using var stream = typeof(Texts).Assembly.GetManifestResourceStream("Texts.tsv")!;
            using var reader = new StreamReader(stream, Encoding.UTF8);
            while (reader.ReadLine() is { } line)
            {
                if (line.Length > 0)
                    yield return line.Replace("\\n", "\n").Split('\t');
            }
        }

        private static Dictionary<string, string> Read(int column) => ReadAll().ToDictionary(l => l[0], l => l[column]);
    }

    /// <summary>Takes $"Файлов: {count}" apart into "Файлов: {0}" and the values, so that a translation can put them elsewhere.</summary>
    [InterpolatedStringHandler]
    internal readonly struct TextHandler
    {
        private readonly StringBuilder _key;
        private readonly List<object> _values;

        public TextHandler(int literalLength, int formattedCount)
        {
            _key = new StringBuilder(literalLength + formattedCount * 3);
            _values = new List<object>(formattedCount);
        }

        public string Key => _key.ToString();
        public object[] Values => _values.ToArray();

        public void AppendLiteral(string text) => _key.Append(text.Replace("{", "{{").Replace("}", "}}"));

        public void AppendFormatted<TValue>(TValue value) => AppendFormatted(value, null);

        public void AppendFormatted<TValue>(TValue value, string? format)
        {
            _key.Append('{').Append(_values.Count).Append('}');
            _values.Add(value is IFormattable f ? f.ToString(format, CultureInfo.CurrentCulture) : value?.ToString() ?? "");
        }
    }
}

#if NETFRAMEWORK
namespace System.Runtime.CompilerServices
{
    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct)]
    internal sealed class InterpolatedStringHandlerAttribute : Attribute { }
}
#endif
