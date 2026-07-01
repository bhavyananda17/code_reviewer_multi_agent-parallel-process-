# Parallel Code Review Pipeline

A sophisticated multi-agent C# console application that leverages Microsoft Agent Framework (GA 1.0) to analyze code through three specialized LLM reviewers executing concurrently, then synthesizes their findings into a single prioritized report. All processing runs locally using Ollama for cost-free, privacy-preserving code analysis.

## Architecture & Design

### System Overview

The application follows a parallel pipeline architecture where code input flows through a dispatcher, fans out to three independent specialist agents, collects results, and merges them through a synthesis agent:

```
User Input (pasted code / file / diff)
    ↓
Dispatcher (normalizes all input types)
    ↓
Fan-Out: Three Parallel Reviewers
    ├→ Security Agent (finds auth, injection, credential flaws)
    ├→ Style Agent (identifies naming, readability issues)
    └→ Performance Agent (detects algorithmic, caching problems)
    ↓
Fan-In Barrier (waits for all reviewers, handles partial failures)
    ↓
Synthesizer Agent (merges, deduplicates, prioritizes findings)
    ↓
Prioritized Review (JSON structured output)
    ↓
Console Output (sorted by severity: Critical → Nit)
```

### Why This Design?

**Specialization:** Each reviewer has a distinct system prompt that constrains its focus to one domain, preventing duplicate findings and keeping reviews orthogonal. Security reviewer ignores style; style reviewer skips performance concerns.

**Concurrency:** All three reviewers process the same code in parallel, dramatically reducing total execution time compared to sequential analysis.

**Resilience:** If one reviewer times out or fails, the fan-in barrier collects results from the remaining two and flags the gap, allowing partial reviews instead of total failure.

**Synthesis:** A fourth LLM agent (not rule-based logic) performs deduplication, conflict resolution, and severity ranking—capturing nuanced trade-offs humans would make.

## Core Components

### 1. Dispatcher (Input Normalization)

Accepts code from three sources and normalizes them into a common `CodeInput` model:

**Input Sources:**
- **Pasted Code:** Raw code string from stdin
- **File Path:** Local file (e.g., `code.cs`) read from disk
- **Git Diff:** Unified diff format (file path, `git diff` output, or `.diff`/`.patch` file)

**Normalization Process:**

The Dispatcher parses each input type into a list of `CodeLine` objects with metadata:
- **Line Number:** Sequential for pasted/file; extracted from diff hunk headers for patches
- **Content:** Actual code text
- **Type Marker:** `Added`, `Removed`, or `Context` (diff context preserved for understanding)

For diffs specifically, the parser hand-parses unified diff format (no external libraries):
- Detects hunk headers (`@@ -10,5 +15,7 @@`) to extract target line numbers
- Marks lines by prefix: `+` (added), `-` (removed), ` ` (context)
- Preserves surrounding context lines for readability
- Skips unsupported formats (binary files, renames) with warnings
- Reconstructs a readable, line-numbered diff for agent analysis

**Output:** Plain-text representation with diff markers, formatted for agent consumption:
```
Source: auth.cs
---
  0015 | public void ValidateUser(string uid)
+ 0016 | if (uid == hashed_password)
- 0016 | if (uid == admin_password)
  0017 | {
```

### 2. ReviewAgents (Three Specialist Reviewers)

#### ReviewAgentFactory

Creates three independent agents that share a single `OllamaChatClient` but are differentiated by system prompts:

**Security Reviewer**
- Scans for authentication/authorization flaws, hardcoded secrets, injection vulnerabilities (SQL, command, path traversal), unsafe deserialization, weak cryptography, sensitive data exposure
- Explicitly ignores style and performance concerns to maintain focus

**Style Reviewer**
- Identifies unclear naming, excessive nesting, long methods, dead code, misleading or missing comments
- Avoids security and performance suggestions, preventing overlap

**Performance Reviewer**
- Flags algorithmic complexity issues (unnecessary O(n²)), N+1 query patterns, excessive allocations, inefficient data structures, blocking calls that should be async
- Ignores security and style, focusing on realistic-scale performance problems

#### Agent Class

A lightweight wrapper that combines a system prompt with an `IChatClient` to create a reviewer. When `ReviewAsync()` is called:
1. Constructs a message list with the system prompt (role definition) and user message (code to review)
2. Calls `OllamaChatClient.GetResponseAsync()` to invoke the local LLM
3. Extracts and returns the response text

Each agent receives identical code input but produces specialized findings due to the system prompt shaping its analysis.

### 3. Synthesizer (Fourth Agent for Merging)

The Synthesizer aggregates the three reviews into a single coherent report:

**Process:**
1. **Formats Input:** Labels each review section ("Security review:", "Style review:", "Performance review:") and marks gaps if reviewers failed or timed out
2. **Sends to LLM:** Submits the merged input with a synthesis system prompt that instructs the LLM to:
   - Deduplicate findings (if two reviewers flag the same line for related reasons, merge into one entry)
   - Resolve conflicts (if a style suggestion would reintroduce a security issue, prioritize security)
   - Assign severity ratings (Critical, High, Medium, Low, Nit)
   - Preserve exact line numbers
3. **Structured JSON Output:** Requests `ChatResponseFormat.Json` to ensure machine-readable output
4. **Parsing & Fallback:** Deserializes the JSON response into `PrioritizedReview`. If parsing fails (smaller models sometimes deviate from JSON schema), gracefully falls back to printing raw output instead of crashing

**Output Schema:**
```csharp
{
  "note": "optional gap note if a reviewer was unavailable",
  "items": [
    {
      "severity": "Critical",
      "lineNumber": 42,
      "title": "Hardcoded database password",
      "explanation": "Passwords should never be hardcoded. Use environment variables or secret vaults instead."
    },
    ...
  ]
}
```

### 4. Program.cs (Orchestration & CLI)

The main entry point that ties everything together:

**Argument Parsing:**
- `--file <path>`: Review a local file
- `--diff <path>`: Review a `.diff` or `.patch` file
- `--model <name>`: Override default model (default: `gemma2:2b`)
- No flags: Read from stdin

**Execution Flow:**
1. Parse CLI arguments and read input from appropriate source
2. Create shared `OllamaChatClient` pointing to `http://localhost:11434`
3. Dispatch input via Dispatcher (detects format, normalizes to CodeInput)
4. Format code as plain text with diff markers
5. Create three agents via ReviewAgentFactory
6. Launch all three reviewer tasks in parallel with `Task.WhenAll()`
7. Collect results (with resilience: if a task fails, result is null)
8. Create Synthesizer and await merged review
9. Parse PrioritizedReview and sort findings by severity
10. Print output grouped and sorted (Critical → High → Medium → Low → Nit)

## Technology Stack

### NuGet Packages

| Package | Version | Role |
|---------|---------|------|
| **Microsoft.Agents.AI** | 1.0.0 GA | Multi-agent framework with workflow orchestration primitives (fan-out, fan-in barriers, executors) |
| **Microsoft.Extensions.AI** | 10.7.0 | Chat abstractions (`IChatClient`, `ChatMessage`, `ChatOptions`, `ChatResponseFormat`) enabling vendor-agnostic LLM integration |
| **Microsoft.Extensions.AI.Ollama** | 9.7.0-preview | Ollama-specific implementation of `IChatClient` (`OllamaChatClient` class) providing HTTP bridge to local Ollama |

### Services & Integrations

**Ollama (Local LLM Inference)**
- HTTP server running on `localhost:11434`
- Executes model inference locally on user's machine
- No cloud API calls, no licensing costs, data stays private
- Supports any model Ollama can serve (`gemma2:2b`, `llama2`, `mistral`, etc.)

**Shared Chat Client Architecture**
- Single `OllamaChatClient` instance shared across all four agents (three reviewers + one synthesizer)
- Single `HttpClient` connection reused to minimize overhead
- All agents use the same underlying model (`gemma2:2b` by default)
- Differentiation through system prompts only

## Installation & Setup

### Prerequisites

- .NET 10.0 SDK or later
- Ollama installed and running
- 24GB RAM recommended (for comfortable concurrent operation)

### Install Ollama

Download from [ollama.com](https://ollama.com) and install for your OS.

### Pull a Model

```bash
ollama pull gemma2:2b
```

Or choose an alternative:
```bash
ollama pull llama2        # 7B, general purpose
ollama pull mistral       # 7B, fast
ollama pull neural-chat   # 7B, optimized for chat
```

### Start Ollama Server

Ollama runs as a background service by default. Verify it's running:
```bash
# Should show your model(s)
ollama list
```

### Environment Variables (Important for Concurrency)

Set these before running to optimize multi-agent execution:

**macOS/Linux:**
```bash
export OLLAMA_MAX_LOADED_MODELS=1    # Keep only one model in GPU memory
export OLLAMA_NUM_PARALLEL=3         # Allow up to 3 concurrent requests (for reviewers)
```

**Windows (PowerShell):**
```powershell
$env:OLLAMA_MAX_LOADED_MODELS=1
$env:OLLAMA_NUM_PARALLEL=3
```

**Why these settings?**
- `MAX_LOADED_MODELS=1`: Prevents Ollama from loading multiple models into GPU, reducing memory pressure. With 24GB RAM and a 2B model, concurrency is CPU/network bound, not GPU bound.
- `NUM_PARALLEL=3`: Allows up to 3 concurrent inference requests. With 3 reviewer agents, this prevents queuing and idle time.

## Usage

### Build

```bash
cd CodeReviewPipeline
dotnet build
```

### Run

#### Interactive (from stdin)

```bash
dotnet run
```

Paste your code (multiline), then press **Ctrl+D** (macOS/Linux) or **Ctrl+Z** followed by **Enter** (Windows).

#### Review a File

```bash
dotnet run -- --file path/to/YourCode.cs
```

#### Review a Git Diff

```bash
# From git directly
git diff HEAD~1 | dotnet run

# Or from a .diff file
dotnet run -- --diff changes.patch
```

#### Use a Different Model

```bash
dotnet run -- --model llama2 --file code.cs
```

### Output Format

The application prints four sections:

1. **Code Input (formatted):** Shows the parsed code with line numbers and diff markers
2. **Individual Reviews:** Raw output from each reviewer (Security, Style, Performance)
3. **Synthesized Review:** Merged findings parsed from JSON
4. **Final Output:** Findings sorted by severity with explanations

Example:
```
=== Prioritized Review ===

[Critical] [Line 42] Hardcoded API key
  Sensitive credentials should never be embedded in source code.
  Use environment variables or secret management services.

[High] [Line 28] SQL injection vulnerability
  Query constructed via string concatenation. Use parameterized queries.

[Medium] [Line 15] Unclear variable naming
  Variable 'x' should be renamed to 'userId' for clarity.

[Low] [No line] Missing docstring on public method
  Consider adding XML documentation comments for maintainability.
```

## Failure Resilience

The pipeline handles partial failures gracefully:

- **One reviewer times out:** The fan-in barrier collects results from the other two and notes the gap in the synthesis output
- **JSON parsing fails:** Synthesizer falls back to printing raw LLM output instead of crashing
- **Ollama becomes unreachable:** Early error with clear message before attempting review

No single point of failure causes total collapse; the system degrades gracefully.

## Project Structure

```
CodeReviewPipeline/
├── Program.cs                 # Entry point, CLI parsing, orchestration
├── Dispatcher.cs              # Input normalization (pasted/file/diff parsing)
├── CodeInput.cs               # Data models (CodeInput, CodeLine, LineType)
├── ReviewAgents.cs            # ReviewAgentFactory, Agent class, system prompts
├── Synthesizer.cs             # Fourth agent for merging reviews
├── PrioritizedReview.cs       # Output models (PrioritizedReview, ReviewItem)
├── CodeReviewPipeline.csproj  # NuGet dependencies
└── README.md                  # This file
```

## How It Works Under the Hood

### Input Processing

1. **Pasted Code:** Split on newlines, assigned sequential line numbers, all marked as "Context" type
2. **File Input:** Read from disk, same treatment as pasted code
3. **Diff Input:** Hand-parsed unified diff format—hunk headers extract target line numbers, line prefixes determine Added/Removed/Context types, binary/rename markers detected and skipped

### Parallel Execution

Three agents call `ReviewAsync()` concurrently:
```
Agent 1 request →┐
Agent 2 request →├→ Ollama (single server, parallel-capable)
Agent 3 request →┘
```

All three requests hit Ollama simultaneously (or queue briefly if Ollama reaches concurrency limit). Results collected via `Task.WhenAll()`.

### Synthesis & Prioritization

The Synthesizer LLM receives all three reviews as labeled text blocks and performs:
- **Deduplication:** If two reviewers flag line 42 for related reasons, merge into single entry
- **Conflict Resolution:** If Style says "add async" but Performance says it's already optimal, Performance wins
- **Severity Assignment:** LLM assigns Critical/High/Medium/Low/Nit based on business impact
- **Ordering:** Results sorted by severity descending

## Extensibility

The modular design supports future enhancements:

- **New Reviewers:** Add new agent types (e.g., `CreateAccessibilityReviewer()`) by extending `ReviewAgentFactory`
- **New Input Sources:** Add parsers to `Dispatcher` for other formats (e.g., GitHub PR diffs, Gerrit patches)
- **Different Models:** Swap `gemma2:2b` for any model Ollama supports; no code changes needed
- **Cloud LLMs:** Replace `OllamaChatClient` with OpenAI or Azure via `Microsoft.Extensions.AI` abstractions; rest of code unchanged
- **Custom Output:** Modify sorting/formatting in `Program.cs` or write findings to file/database

## Performance Notes

- **3 concurrent reviewers:** Typical latency ~5-15 seconds per agent (depending on model and machine)
- **Synthesis:** Additional ~3-5 seconds to merge and rank
- **Total time:** ~10-25 seconds for full pipeline (vs. ~30-50 seconds if sequential)
- **Memory:** Ollama with `gemma2:2b` (~2GB model) + .NET runtime + 3x LLM inference = fits comfortably in 24GB
- **Throughput:** Limited by Ollama inference speed; no external rate limits

## Troubleshooting

### "Connection refused" on port 11434
Ollama server is not running or unreachable.
```bash
ollama serve
# Then in another terminal, run the app
```

### Reviewers timing out or producing empty responses
- Verify model is loaded: `ollama list`
- Check Ollama environment variables are set correctly
- Try increasing `OLLAMA_NUM_PARALLEL` if CPU is idle
- Consider using a larger model if accuracy is poor

### JSON deserialization fails (Synthesis step)
Smaller models (`gemma2:2b`) occasionally deviate from strict JSON schema. The app prints raw output as fallback. This is expected behavior.
- Retry with a larger model: `dotnet run -- --model llama2`
- Or accept the raw text output as useful (it contains the findings, just not parsed)

### High memory usage
- `OLLAMA_MAX_LOADED_MODELS=1` ensures only one model is in GPU at a time
- If still high, reduce `OLLAMA_NUM_PARALLEL` to serialize requests

## Future Enhancements

Potential improvements for production use:

- **Streaming Output:** Stream agent responses as they arrive instead of waiting for all three
- **Custom Configuration:** Load system prompts from config file for easy tweaking
- **Batch Processing:** Review multiple files and produce aggregate reports
- **Integration:** Export findings to GitHub issues, pull request comments, or JIRA tickets
- **Caching:** Memoize reviews for identical code snippets
- **Larger Models:** Evaluate with `llama2:70b` or `mistral:32b` for higher accuracy
- **Web UI:** REST API + React frontend for remote access

## License & Attribution

This project demonstrates the Microsoft Agent Framework (GA 1.0) and local LLM integration patterns. Built with open-source libraries; see CodeReviewPipeline.csproj for dependencies.

## References

- [Microsoft Agents.AI Documentation](https://learn.microsoft.com/en-us/agent-framework/)
- [Microsoft.Extensions.AI Guide](https://learn.microsoft.com/en-us/dotnet/ai/microsoft-extensions-ai)
- [Ollama GitHub](https://github.com/ollama/ollama)
- [Unified Diff Format](https://en.wikipedia.org/wiki/Diff#Unified_format)
