using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using GoFile.Core.Models;

namespace GoFile.Core.Services;

public enum RenameOperation
{
    FindReplace, Prefix, Suffix, Number, Letters, ReplaceNumber, RemoveText, Insert,
    Uppercase, Lowercase, TitleCase, ReplaceSpaces, Trim, RegexReplace, DatePrefix,
    Extension, Wildcard, OnlyContains, OnlyEndsWith, AddToNumber, Template
}

public sealed record RenameRule(RenameOperation Operation, string Value, string Replacement, long Start, long Step, int Digits);
public sealed record RenameNameResult(string? Name, bool Skipped, string? Error);

public static class BatchRenameRules
{
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(150);

    public static RenameNameResult Apply(FileSystemEntry item, IReadOnlyList<RenameRule> rules, int index)
    {
        if (item.IsDirectory) return new(null, false, "Folders are not supported.");
        try
        {
            var originalName = Path.GetFileName(item.FullPath);
            var extension = Path.GetExtension(originalName);
            if (extension.Length == originalName.Length) extension = "";
            var name = originalName[..(originalName.Length - extension.Length)];
            foreach (var rule in rules)
            {
                if (rule.Value.Length > 1024 || rule.Replacement.Length > 1024)
                    throw new ArgumentException("Operation text is too long.");
                var number = () => checked(rule.Start + checked(rule.Step * index));
                switch (rule.Operation)
                {
                    case RenameOperation.FindReplace:
                        if (rule.Value.Length == 0) throw new ArgumentException("Find text cannot be empty.");
                        name = name.Replace(rule.Value, rule.Replacement, StringComparison.OrdinalIgnoreCase);
                        break;
                    case RenameOperation.Prefix: name = rule.Value + name; break;
                    case RenameOperation.Suffix: name += rule.Value; break;
                    case RenameOperation.Number: name += rule.Replacement + FormatNumber(number(), rule.Digits); break;
                    case RenameOperation.Letters:
                        name += rule.Replacement + FormatLetters(checked(ParseLetters(rule.Value) + checked(rule.Step * index)));
                        break;
                    case RenameOperation.ReplaceNumber:
                        name = ReplaceLastNumber(name, _ => FormatNumber(number(), rule.Digits));
                        break;
                    case RenameOperation.RemoveText:
                        if (rule.Value.Length == 0) throw new ArgumentException("Remove text cannot be empty.");
                        name = name.Replace(rule.Value, "", StringComparison.OrdinalIgnoreCase);
                        break;
                    case RenameOperation.Insert:
                        if (rule.Start < 0 || rule.Start > name.Length) throw new ArgumentException("Insert position is outside the name.");
                        name = name.Insert((int)rule.Start, rule.Value);
                        break;
                    case RenameOperation.Uppercase: name = name.ToUpper(CultureInfo.CurrentCulture); break;
                    case RenameOperation.Lowercase: name = name.ToLower(CultureInfo.CurrentCulture); break;
                    case RenameOperation.TitleCase:
                        name = CultureInfo.CurrentCulture.TextInfo.ToTitleCase(name.ToLower(CultureInfo.CurrentCulture)); break;
                    case RenameOperation.ReplaceSpaces: name = name.Replace(" ", rule.Value, StringComparison.Ordinal); break;
                    case RenameOperation.Trim: name = rule.Value.Length == 0 ? name.Trim() : name.Trim(rule.Value.ToCharArray()); break;
                    case RenameOperation.RegexReplace:
                        name = Regex.Replace(name, rule.Value, rule.Replacement, RegexOptions.CultureInvariant, RegexTimeout); break;
                    case RenameOperation.DatePrefix:
                        if (item.Created is null) throw new ArgumentException("Creation date is unavailable.");
                        name = item.Created.Value.ToString(rule.Value.Length == 0 ? "yyyy-MM-dd" : rule.Value,
                            CultureInfo.InvariantCulture) + rule.Replacement + name;
                        break;
                    case RenameOperation.Extension:
                        extension = rule.Value.Length == 0 ? "" : "." + rule.Value.TrimStart('.');
                        break;
                    case RenameOperation.Wildcard:
                        var pattern = "^" + Regex.Escape(rule.Value).Replace("\\*", ".*").Replace("\\?", ".") + "$";
                        if (!Regex.IsMatch(name + extension, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexTimeout))
                            return new(null, true, null);
                        var replacement = Regex.Replace(rule.Replacement, "#+", match => FormatNumber(number(), match.Length),
                            RegexOptions.CultureInvariant, RegexTimeout);
                        if (extension.Length > 0 && replacement.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
                            replacement = replacement[..^extension.Length];
                        else if (Path.HasExtension(replacement))
                            throw new ArgumentException("Use the Extension operation to change an extension.");
                        name = replacement;
                        break;
                    case RenameOperation.OnlyContains:
                        if (!name.Contains(rule.Value, StringComparison.OrdinalIgnoreCase)) return new(null, true, null);
                        break;
                    case RenameOperation.OnlyEndsWith:
                        if (!name.EndsWith(rule.Value, StringComparison.OrdinalIgnoreCase)) return new(null, true, null);
                        break;
                    case RenameOperation.AddToNumber:
                        name = ReplaceLastNumber(name, digits =>
                            FormatNumber(checked(long.Parse(digits, CultureInfo.InvariantCulture) + rule.Start), digits.Length));
                        break;
                    case RenameOperation.Template:
                        var includesExtension = rule.Value.Contains("{ext}", StringComparison.Ordinal);
                        var parent = Path.GetFileName(Path.TrimEndingDirectorySeparator(Path.GetDirectoryName(item.FullPath) ?? ""));
                        var formatted = Regex.Replace(rule.Value, @"\{(name|ext|counter|parent|created(?::[^{}]+)?)\}", match =>
                        {
                            var token = match.Groups[1].Value;
                            if (token == "name") return name;
                            if (token == "ext") return extension;
                            if (token == "counter") return FormatNumber(number(), rule.Digits);
                            if (token == "parent") return parent;
                            if (item.Created is null) throw new ArgumentException("Creation date is unavailable.");
                            return item.Created.Value.ToString(token.StartsWith("created:", StringComparison.Ordinal) ? token[8..] : "yyyy-MM-dd",
                                CultureInfo.InvariantCulture);
                        }, RegexOptions.CultureInvariant, RegexTimeout);
                        if (formatted.Contains('{') || formatted.Contains('}')) throw new ArgumentException("Unknown or incomplete template token.");
                        if (includesExtension && extension.Length > 0)
                        {
                            if (!formatted.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
                                throw new ArgumentException("{ext} must appear at the end of the template.");
                            formatted = formatted[..^extension.Length];
                        }
                        name = formatted;
                        break;
                    default: throw new ArgumentException("Unknown rename operation.");
                }
                if (name.Length + extension.Length > 255) throw new ArgumentException("The resulting filename is too long.");
            }
            var result = name + extension;
            ValidateFileName(result);
            return new(result, false, null);
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or OverflowException or RegexMatchTimeoutException)
        {
            return new(null, false, ex.Message);
        }
    }

    private static void ValidateFileName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name is "." or ".." || name.EndsWith(' ') || name.EndsWith('.') ||
            name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            Regex.IsMatch(name, @"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(\..*)?$",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexTimeout))
            throw new ArgumentException("The resulting filename is invalid or reserved by Windows.");
    }

    private static string FormatNumber(long value, int digits)
    {
        if (digits is < 1 or > 18 || value < 0) throw new ArgumentException("Numbers must be non-negative with padding from 1 to 18.");
        return value.ToString($"D{digits}", CultureInfo.InvariantCulture);
    }

    private static string ReplaceLastNumber(string name, Func<string, string> replace)
    {
        var matches = Regex.Matches(name, @"[0-9]+", RegexOptions.CultureInvariant, RegexTimeout);
        if (matches.Count == 0) throw new ArgumentException("The name contains no number.");
        var match = matches[^1];
        return name[..match.Index] + replace(match.Value) + name[(match.Index + match.Length)..];
    }

    private static long ParseLetters(string text)
    {
        if (string.IsNullOrEmpty(text)) throw new ArgumentException("Enter a starting letter, such as A.");
        long value = 0;
        foreach (var character in text.ToUpperInvariant())
        {
            if (character is < 'A' or > 'Z') throw new ArgumentException("Starting letters must contain A-Z only.");
            value = checked(value * 26 + character - 'A' + 1);
        }
        return value;
    }

    private static string FormatLetters(long value)
    {
        if (value <= 0) throw new ArgumentException("The letter sequence must remain positive.");
        var text = new StringBuilder();
        while (value > 0)
        {
            value--;
            text.Insert(0, (char)('A' + value % 26));
            value /= 26;
        }
        return text.ToString();
    }
}
