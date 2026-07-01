using System.Text.Json;
using Microsoft.Extensions.AI;

namespace CodeReviewPipeline;

/// <summary>
/// Synthesizer agent that merges reviews from three specialist reviewers into one prioritized report.
/// Uses structured JSON output to ensure consistent deserialization.
/// </summary>
public class Synthesizer
{
    private readonly IChatClient _chatClient;

    public Synthesizer(IChatClient chatClient)
    {
        _chatClient = chatClient;
    }

    /// <summary>
    /// Synthesize reviews from all three reviewers into a prioritized report.
    /// Accepts tagged review texts and merges them with conflict resolution and severity ranking.
    /// </summary>
    public async Task<PrioritizedReview> SynthesizeAsync(
        string? securityReview = null,
        string? styleReview = null,
        string? performanceReview = null)
    {
        const string systemPrompt = """
You are a synthesis agent for a code review pipeline. You will receive three separate reviews of the same code — labeled "Security review", "Style review", and "Performance review" — each written by a specialist reviewer. One or more sections may be missing if that reviewer failed; if so, note the gap rather than guessing at what it might have said.

Your job:
1. Merge all findings into a single prioritized list.
2. If two reviewers flag the same line for related reasons, merge them into one entry rather than listing duplicates — but preserve both concerns in the description if they're genuinely distinct.
3. If two reviewers conflict (e.g. a style suggestion would reintroduce a security or performance issue), resolve it and explain which concern took priority and why.
4. Assign each finding a severity: Critical, High, Medium, Low, or Nit.
   - Critical: exploitable security issues, data loss, or crashes
   - High: significant risk or major performance/maintainability impact
   - Medium: real but non-urgent issues
   - Low: minor improvements
   - Nit: purely cosmetic, optional
5. Order the final list by severity, most critical first.
6. Always cite the exact line number(s) from the original code for each finding.
7. If a reviewer's section is missing, add a note field explaining: "[X] review unavailable for this run — findings in that area may be incomplete."

Respond ONLY with JSON matching the schema: { "note": string or null, "items": [{ "severity": string, "lineNumber": number or null, "title": string, "explanation": string }] }
Do not repeat the raw text of the original reviews — synthesize, don't just concatenate.
""";

        // Build the formatted input with labeled review sections
        var userPrompt = new System.Text.StringBuilder();
        userPrompt.AppendLine("Reviews to synthesize:");
        userPrompt.AppendLine();

        if (!string.IsNullOrWhiteSpace(securityReview))
        {
            userPrompt.AppendLine("Security review:");
            userPrompt.AppendLine(securityReview);
            userPrompt.AppendLine();
        }
        else
        {
            userPrompt.AppendLine("[Security review unavailable — this reviewer failed or timed out]");
            userPrompt.AppendLine();
        }

        if (!string.IsNullOrWhiteSpace(styleReview))
        {
            userPrompt.AppendLine("Style review:");
            userPrompt.AppendLine(styleReview);
            userPrompt.AppendLine();
        }
        else
        {
            userPrompt.AppendLine("[Style review unavailable — this reviewer failed or timed out]");
            userPrompt.AppendLine();
        }

        if (!string.IsNullOrWhiteSpace(performanceReview))
        {
            userPrompt.AppendLine("Performance review:");
            userPrompt.AppendLine(performanceReview);
            userPrompt.AppendLine();
        }
        else
        {
            userPrompt.AppendLine("[Performance review unavailable — this reviewer failed or timed out]");
            userPrompt.AppendLine();
        }

        var messages = new List<ChatMessage>
        {
            new ChatMessage(ChatRole.System, systemPrompt),
            new ChatMessage(ChatRole.User, userPrompt.ToString())
        };

        // Request structured JSON output
        var options = new ChatOptions
        {
            ResponseFormat = ChatResponseFormat.Json
        };

        var response = await _chatClient.GetResponseAsync(messages, options);
        var responseText = response.Messages?.FirstOrDefault()?.Text ?? "{}";

        // Parse and return the structured response
        try
        {
            var jsonDoc = JsonDocument.Parse(responseText);
            var root = jsonDoc.RootElement;

            var review = new PrioritizedReview();

            // Extract note if present
            if (root.TryGetProperty("note", out var noteElement) && noteElement.ValueKind != JsonValueKind.Null)
            {
                review.Note = noteElement.GetString();
            }

            // Extract items array
            if (root.TryGetProperty("items", out var itemsElement) && itemsElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in itemsElement.EnumerateArray())
                {
                    var reviewItem = new ReviewItem();

                    if (item.TryGetProperty("severity", out var severityElement))
                        reviewItem.Severity = severityElement.GetString() ?? "";

                    if (item.TryGetProperty("lineNumber", out var lineElement) && lineElement.ValueKind == JsonValueKind.Number)
                        reviewItem.LineNumber = lineElement.GetInt32();

                    if (item.TryGetProperty("title", out var titleElement))
                        reviewItem.Title = titleElement.GetString() ?? "";

                    if (item.TryGetProperty("explanation", out var explanationElement))
                        reviewItem.Explanation = explanationElement.GetString() ?? "";

                    review.Items.Add(reviewItem);
                }
            }

            return review;
        }
        catch (Exception ex)
        {
            // Fallback: log warning and return the raw response as a note
            Console.WriteLine($"⚠ Synthesis output could not be parsed as structured JSON: {ex.Message}");
            Console.WriteLine("Raw LLM output:");
            Console.WriteLine(responseText);

            return new PrioritizedReview
            {
                Note = $"Synthesis failed to parse JSON. Raw output: {responseText}",
                Items = new()
            };
        }
    }
}
