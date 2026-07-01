using Microsoft.Extensions.AI;
using CodeReviewPipeline;

// Parse command line arguments
string? filePath = null;
string? diffPath = null;
string model = "gemma2:2b";

var cmdArgs = Environment.GetCommandLineArgs().Skip(1).ToList();

for (int i = 0; i < cmdArgs.Count; i++)
{
    if (cmdArgs[i] == "--file" && i + 1 < cmdArgs.Count)
    {
        filePath = cmdArgs[i + 1];
        i++;
    }
    else if (cmdArgs[i] == "--diff" && i + 1 < cmdArgs.Count)
    {
        diffPath = cmdArgs[i + 1];
        i++;
    }
    else if (cmdArgs[i] == "--model" && i + 1 < cmdArgs.Count)
    {
        model = cmdArgs[i + 1];
        i++;
    }
}

// Validate: --file and --diff are mutually exclusive
if (!string.IsNullOrEmpty(filePath) && !string.IsNullOrEmpty(diffPath))
{
    Console.Error.WriteLine("Error: --file and --diff flags are mutually exclusive. Specify one or neither (to read from stdin).");
    Environment.Exit(1);
}

// Read input
string input;
if (!string.IsNullOrEmpty(filePath))
{
    if (!File.Exists(filePath))
    {
        Console.Error.WriteLine($"Error: File not found: {filePath}");
        Environment.Exit(1);
    }
    Console.WriteLine($"[*] Reading file: {filePath}");
    input = File.ReadAllText(filePath);
}
else if (!string.IsNullOrEmpty(diffPath))
{
    if (!File.Exists(diffPath))
    {
        Console.Error.WriteLine($"Error: Diff file not found: {diffPath}");
        Environment.Exit(1);
    }
    Console.WriteLine($"[*] Reading diff: {diffPath}");
    input = File.ReadAllText(diffPath);
}
else
{
    // Read from stdin
    Console.WriteLine("[*] Reading from stdin (paste code, then press Ctrl+D on macOS/Linux or Ctrl+Z+Enter on Windows):");
    var inputLines = new List<string>();
    string? line;
    while ((line = Console.ReadLine()) != null)
    {
        inputLines.Add(line);
    }
    input = string.Join('\n', inputLines);
}

if (string.IsNullOrWhiteSpace(input))
{
    Console.Error.WriteLine("Error: No input provided.");
    Environment.Exit(1);
}

Console.WriteLine();
Console.WriteLine("[*] Initializing Ollama client and agents...");

// Create a shared HttpClient for all agents
using var httpClient = new HttpClient();

// Create OllamaChatClient for Ollama
var chatClient = new OllamaChatClient(new Uri("http://localhost:11434"), model, httpClient);

// Initialize dispatcher to parse input
var dispatcher = new Dispatcher();
CodeInput? codeInput = null;

// Determine input type and parse accordingly
try
{
    // Try to detect if it's a diff (look for @@ markers or file path ending in .diff/.patch)
    if (input.Contains("@@") || input.Contains("---") || diffPath != null)
    {
        Console.WriteLine("[*] Detected unified diff format");
        codeInput = dispatcher.ParseUnifiedDiff(input);
    }
    else if (filePath != null)
    {
        Console.WriteLine("[*] Treating as file content");
        codeInput = dispatcher.ParseFile(filePath);
    }
    else
    {
        Console.WriteLine("[*] Treating as pasted code");
        codeInput = dispatcher.ParsePastedCode(input);
    }
}
catch (Exception ex)
{
    Console.Error.WriteLine($"Error parsing input: {ex.Message}");
    Environment.Exit(1);
}

if (codeInput == null)
{
    Console.Error.WriteLine("Error: Failed to parse code input.");
    Environment.Exit(1);
}

// Convert to formatted text for agent consumption
var formattedCode = dispatcher.FormatCodeInputAsText(codeInput);

Console.WriteLine();
Console.WriteLine("=== Code Input (formatted for agents) ===");
Console.WriteLine(formattedCode);
Console.WriteLine();

// Create reviewer agents
Console.WriteLine("[*] Creating reviewer agents...");
var agentFactory = new ReviewAgentFactory(chatClient);
var securityAgent = agentFactory.CreateSecurityReviewer();
var styleAgent = agentFactory.CreateStyleReviewer();
var performanceAgent = agentFactory.CreatePerformanceReviewer();

// Run reviews in parallel
Console.WriteLine("[*] Running parallel reviews...");
var securityTask = securityAgent.ReviewAsync(formattedCode);
var styleTask = styleAgent.ReviewAsync(formattedCode);
var performanceTask = performanceAgent.ReviewAsync(formattedCode);

try
{
    await Task.WhenAll(securityTask, styleTask, performanceTask);
}
catch (Exception ex)
{
    Console.Error.WriteLine($"Warning: One or more reviewers failed: {ex.Message}");
}

var securityReview = securityTask.IsCompletedSuccessfully ? securityTask.Result : null;
var styleReview = styleTask.IsCompletedSuccessfully ? styleTask.Result : null;
var performanceReview = performanceTask.IsCompletedSuccessfully ? performanceTask.Result : null;

Console.WriteLine();
Console.WriteLine("=== Individual Reviews ===");
if (securityReview != null)
{
    Console.WriteLine("--- Security Review ---");
    Console.WriteLine(securityReview);
    Console.WriteLine();
}

if (styleReview != null)
{
    Console.WriteLine("--- Style Review ---");
    Console.WriteLine(styleReview);
    Console.WriteLine();
}

if (performanceReview != null)
{
    Console.WriteLine("--- Performance Review ---");
    Console.WriteLine(performanceReview);
    Console.WriteLine();
}

// Synthesize reviews
Console.WriteLine("[*] Synthesizing reviews...");
var synthesizer = new Synthesizer(chatClient);
var prioritizedReview = await synthesizer.SynthesizeAsync(securityReview, styleReview, performanceReview);

Console.WriteLine();
Console.WriteLine("=== Prioritized Review ===");
if (prioritizedReview.Note != null)
{
    Console.WriteLine($"Note: {prioritizedReview.Note}");
    Console.WriteLine();
}

if (prioritizedReview.Items.Count == 0)
{
    Console.WriteLine("No issues found. Code looks good!");
}
else
{
    // Group and sort by severity
    var severityOrder = new Dictionary<string, int>
    {
        { "Critical", 0 },
        { "High", 1 },
        { "Medium", 2 },
        { "Low", 3 },
        { "Nit", 4 }
    };

    var sortedItems = prioritizedReview.Items
        .OrderBy(i => severityOrder.TryGetValue(i.Severity, out var order) ? order : int.MaxValue)
        .ToList();

    foreach (var item in sortedItems)
    {
        var lineInfo = item.LineNumber.HasValue ? $"[Line {item.LineNumber}]" : "[No line]";
        Console.WriteLine($"[{item.Severity}] {lineInfo} {item.Title}");
        Console.WriteLine($"  {item.Explanation}");
        Console.WriteLine();
    }
}

Console.WriteLine("[✓] Review complete.");
