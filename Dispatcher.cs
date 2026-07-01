using System.Text.RegularExpressions;

namespace CodeReviewPipeline;

/// <summary>
/// Dispatcher parses and normalizes code input from three sources:
/// 1. Pasted code (raw string)
/// 2. Local file path
/// 3. Git unified diff (string or .diff/.patch file)
/// </summary>
public class Dispatcher
{
    /// <summary>
    /// Parse pasted code into a CodeInput model.
    /// </summary>
    public CodeInput ParsePastedCode(string code)
    {
        var lines = code.Split('\n', StringSplitOptions.None);
        var codeLines = lines
            .Select((content, index) => new CodeLine
            {
                LineNumber = index + 1,
                Content = content,
                Type = LineType.Context
            })
            .ToList();

        return new CodeInput
        {
            SourceDescription = "pasted",
            Lines = codeLines
        };
    }

    /// <summary>
    /// Parse a file from disk into a CodeInput model.
    /// </summary>
    public CodeInput ParseFile(string filePath)
    {
        if (!File.Exists(filePath))
            throw new FileNotFoundException($"File not found: {filePath}");

        var content = File.ReadAllText(filePath);
        var lines = content.Split('\n', StringSplitOptions.None);
        var codeLines = lines
            .Select((contentLine, index) => new CodeLine
            {
                LineNumber = index + 1,
                Content = contentLine,
                Type = LineType.Context
            })
            .ToList();

        return new CodeInput
        {
            SourceDescription = Path.GetFileName(filePath),
            Lines = codeLines
        };
    }

    /// <summary>
    /// Parse a unified diff into a CodeInput model.
    /// Preserves context lines (3 lines around changes by default in unified diff format).
    /// Handles both diff strings and .diff/.patch file paths.
    /// </summary>
    public CodeInput ParseUnifiedDiff(string diffInput)
    {
        string diffContent;

        // Check if it's a file path or raw diff string
        if (File.Exists(diffInput) && (diffInput.EndsWith(".diff") || diffInput.EndsWith(".patch")))
        {
            diffContent = File.ReadAllText(diffInput);
        }
        else
        {
            diffContent = diffInput;
        }

        var codeLines = new List<CodeLine>();
        var lines = diffContent.Split('\n');

        string? sourceDescription = null;
        int currentNewLineNumber = 0;

        foreach (var line in lines)
        {
            // Detect binary file marker
            if (line.Contains("Binary files"))
            {
                Console.WriteLine($"[Warning] Binary file detected, skipping: {line}");
                continue;
            }

            // Detect rename marker
            if (line.StartsWith("rename from") || line.StartsWith("rename to"))
            {
                Console.WriteLine($"[Warning] File rename detected, not supported yet. Review as normal file instead.");
                continue;
            }

            // Parse diff header line (e.g., "--- a/file.txt" or "+++ b/file.txt")
            if (line.StartsWith("---") || line.StartsWith("+++"))
            {
                // Extract filename from header
                var parts = line.Split('\t');
                if (parts.Length > 0)
                {
                    var filePart = parts[0].Substring(4); // Remove "--- " or "+++ " prefix
                    sourceDescription = Path.GetFileName(filePart.TrimStart("ab/".ToCharArray()));
                }
                continue;
            }

            // Parse hunk header (e.g., "@@ -10,5 +15,7 @@")
            if (line.StartsWith("@@"))
            {
                var match = Regex.Match(line, @"@@ -\d+,?\d* \+(\d+),?\d* @@");
                if (match.Success && int.TryParse(match.Groups[1].Value, out int lineNum))
                {
                    currentNewLineNumber = lineNum;
                }
                continue;
            }

            // Skip file metadata lines
            if (line.StartsWith("index ") || line.StartsWith("diff --git") ||
                line.StartsWith("---") || line.StartsWith("+++") ||
                string.IsNullOrEmpty(line.Trim()))
            {
                continue;
            }

            // Parse actual diff content lines
            if (line.StartsWith("+"))
            {
                codeLines.Add(new CodeLine
                {
                    LineNumber = currentNewLineNumber,
                    Content = line.Substring(1), // Remove leading '+'
                    Type = LineType.Added
                });
                currentNewLineNumber++;
            }
            else if (line.StartsWith("-"))
            {
                codeLines.Add(new CodeLine
                {
                    LineNumber = currentNewLineNumber, // Use same line number for context
                    Content = line.Substring(1), // Remove leading '-'
                    Type = LineType.Removed
                });
            }
            else if (line.StartsWith(" "))
            {
                // Context line (starts with space in unified diff)
                codeLines.Add(new CodeLine
                {
                    LineNumber = currentNewLineNumber,
                    Content = line.Substring(1), // Remove leading space
                    Type = LineType.Context
                });
                currentNewLineNumber++;
            }
        }

        return new CodeInput
        {
            SourceDescription = sourceDescription ?? "diff",
            Lines = codeLines
        };
    }

    /// <summary>
    /// Convert CodeInput into formatted plain text for agent consumption.
    /// This is what gets sent across the workflow edges.
    /// </summary>
    public string FormatCodeInputAsText(CodeInput input)
    {
        var result = new System.Text.StringBuilder();
        result.AppendLine($"Source: {input.SourceDescription}");
        result.AppendLine("---");

        foreach (var line in input.Lines)
        {
            var prefix = line.Type switch
            {
                LineType.Added => "+ ",
                LineType.Removed => "- ",
                _ => "  "
            };
            result.AppendLine($"{prefix}{line.LineNumber:D4} | {line.Content}");
        }

        return result.ToString();
    }
}
