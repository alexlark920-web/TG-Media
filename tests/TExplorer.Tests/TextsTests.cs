using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using Xunit;

namespace TExplorer.Tests;

[CollectionDefinition("Language", DisableParallelization = true)] // The language is one for the whole process.
public class LanguageCollection;

[Collection("Language")]
public partial class TextsTests : IDisposable
{
    // Russian texts that are data, not interface: they are compared or searched for.
    private static readonly string[] DataFiles = ["FolderIcons.cs", "Radio.cs", "Performers.cs", "MediaTypeRules.cs"];
    private static readonly string[] Kinds = ["Изображение", "Видео", "Видеокружок", "Аудио", "Голосовое", "Анимация", "Документ"];
    private static readonly string[] Services = ["Звук", "VK Музыка", "Яндекс Музыка"];
    private static readonly string[] BotWords = ["минус", "минусовка", "караоке", "кавер", "ремикс", "концерт", "живой", "живая", "инструментал", "ошибка:"];
    private static readonly string[] LanguageNames = ["Русский", "Українська"];

    public void Dispose() => Texts.Use("ru");

    [Fact]
    public void EveryTextOfTheInterfaceIsTranslated()
    {
        var root = Path.GetFullPath(Path.Combine(ThisFolder(), "..", ".."));
        var translated = Texts.ReadAll().Select(l => l[0]).ToHashSet();
        var themes = ColorThemes.All.Select(t => t.Name).Where(n => Russian().IsMatch(n)).ToList();
        var used = Kinds.Concat(Services).Concat(themes).ToHashSet();
        var problems = new List<string>();
        foreach (var file in Directory.GetFiles(root, "*.cs").Concat(Directory.GetFiles(Path.Combine(root, "setup"), "*.cs")))
        {
            var name = Path.GetFileName(file);
            if (DataFiles.Contains(name))
                continue;
            foreach (var (text, isTranslated) in Literals(File.ReadAllText(file)))
            {
                if (isTranslated)
                    used.Add(text);
                else if (!Kinds.Concat(Services).Concat(BotWords).Concat(LanguageNames).Concat(themes).Contains(text) && !text.Contains(@"\p{L}"))
                    problems.Add($"{name}: not in Tr(): {text}");
            }
        }
        problems.AddRange(used.Except(translated).Select(t => $"no translation: {t}"));
        problems.AddRange(translated.Except(used).Select(t => $"not used any more: {t}"));
        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    [Fact]
    public void TranslationsKeepTheValuesAndTheLanguage()
    {
        foreach (var line in Texts.ReadAll())
        {
            Assert.Equal(3, line.Length);
            var values = Values(line[0]);
            Assert.All(line, text => Assert.False(string.IsNullOrWhiteSpace(text), line[0]));
            Assert.True(values.SequenceEqual(Values(line[1])) && values.SequenceEqual(Values(line[2])), line[0]);
            Assert.False(Russian().IsMatch(line[1]), line[1]);
            Assert.False(NotUkrainian().IsMatch(line[2]), line[2]);
        }

        static IEnumerable<string> Values(string text) => Value().Matches(text).Select(m => m.Value).Order();
    }

    [Fact]
    public void ValuesAreFilledIn()
    {
        var name = "{track}";
        Assert.Equal("Открытие «{track}»", Tr($"Открытие «{name}»"));
        Texts.Use("en");
        Assert.Equal("Search", Tr("Поиск"));
        Assert.Equal("Opening “{track}”", Tr($"Открытие «{name}»"));
        Assert.Equal("нет такого текста", Tr("нет такого текста"));
        Assert.Equal("Update to 1.2.0", Tr($"Обновить до {new Version(1, 2, 0)}"));
        Texts.Use("uk");
        Assert.Equal("Пошук", Tr("Поиск"));
    }

    [Theory]
    [InlineData("ru", "ru")]
    [InlineData("uk", "uk")]
    [InlineData("de", "en")]
    public void WindowsLanguageIsTheDefault(string windows, string expected) => Assert.Equal(expected, Texts.OfWindows(windows));

    private static string ThisFolder([CallerFilePath] string path = "") => Path.GetDirectoryName(path)!;

    [GeneratedRegex(@"\{\d+\}")] private static partial Regex Value();
    [GeneratedRegex("[а-яёіїєґ]", RegexOptions.IgnoreCase)] private static partial Regex Russian();
    [GeneratedRegex("[а-яё«]", RegexOptions.IgnoreCase)] private static partial Regex Interface(); // The quotes differ too.
    [GeneratedRegex("[ыэъё]", RegexOptions.IgnoreCase)] private static partial Regex NotUkrainian();

    // ---- A small reader of C#: string literals with Russian text, and whether each one is the argument of Tr().

    private static List<(string Text, bool IsTranslated)> Literals(string code)
    {
        var found = new List<(string, bool)>();
        ReadCode(code, 0, inValue: false, found);
        return found;
    }

    private static int ReadCode(string code, int i, bool inValue, List<(string, bool)> found)
    {
        var depth = 0;
        while (i < code.Length)
        {
            var c = code[i];
            if (c == '/' && code[i + 1] == '/')
                i = code.IndexOf('\n', i) is >= 0 and var end ? end : code.Length;
            else if (c == '/' && code[i + 1] == '*')
                i = code.IndexOf("*/", i, StringComparison.Ordinal) + 2;
            else if (c == '\'')
                i = code.IndexOf('\'', code[i + 1] == '\\' ? i + 3 : i + 2) + 1;
            else if (c == '"' || c is '$' or '@' && StartOfString().Match(code, i) is { Success: true } start && start.Index == i)
                i = ReadString(code, i, found);
            else
            {
                if (inValue && depth == 0 && (c == '}' || c == ':' && code[i + 1] != ':' && code[i - 1] != ':'))
                    return i;
                depth += c is '(' or '[' or '{' ? 1 : c is ')' or ']' or '}' ? -1 : 0;
                i++;
            }
        }
        return i;
    }

    private static int ReadString(string code, int start, List<(string, bool)> found)
    {
        var i = start;
        var (dollars, isVerbatim, quotes) = (0, false, 0);
        for (; code[i] is '$' or '@'; i++)
        {
            dollars += code[i] == '$' ? 1 : 0;
            isVerbatim |= code[i] == '@';
        }
        while (i < code.Length && code[i] == '"')
        {
            quotes++;
            i++;
        }
        if (quotes == 2)
            return i;
        var isRaw = quotes >= 3;
        var text = new StringBuilder();
        var values = 0;
        while (true)
        {
            if (isRaw ? code.AsSpan(i).StartsWith(new string('"', quotes)) : code[i] == '"' && !(isVerbatim && code[i + 1] == '"'))
                break;
            if (code[i] == '\\' && !isRaw && !isVerbatim)
            {
                text.Append(code[i + 1] switch { 'n' => "\n", '"' => "\"", '\\' => "\\", _ => code.Substring(i, 2) });
                i += 2;
            }
            else if (dollars > 0 && !isRaw && (code.AsSpan(i).StartsWith("{{") || code.AsSpan(i).StartsWith("}}")))
            {
                text.Append(code, i, 2);
                i += 2;
            }
            else if (dollars > 0 && code.AsSpan(i).StartsWith(new string('{', dollars)))
            {
                i = ReadCode(code, i + dollars, inValue: true, found);
                i = code.IndexOf('}', i) + dollars;
                text.Append('{').Append(values++).Append('}');
            }
            else
                text.Append(code[i++]);
        }
        if (Interface().IsMatch(text.ToString()))
            found.Add((text.ToString(), code.AsSpan(0, start).EndsWith("Tr(")));
        return i + (isRaw ? quotes : 1);
    }

    [GeneratedRegex("""[$@]+"+""")] private static partial Regex StartOfString();
}
