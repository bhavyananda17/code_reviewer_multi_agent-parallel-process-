# Parallel Code Review Pipeline

A C# console application implementing a parallel agent code review pipeline using Microsoft Agent Framework (GA 1.0) with local Ollama models.

## Architecture

```
Input (code/file/diff)
    ↓
Dispatcher (plain C#, non-LLM)
    ↓
    ├─→ Security Reviewer Agent (parallel)
    ├─→ Style Reviewer Agent (parallel)
    └─→ Performance Reviewer Agent (parallel)
    ↓
    ├─ Synthesizer Agent (awaits all reviews)
    ↓
PrioritizedReview (JSON)
    ↓
Console Output (sorted by severity)
```

## Prerequisites

- .NET 8.0 or later
- Ollama (local LLM inference server)
- 24GB RAM (recommended for comfortable development)

## Ollama Setup

### Install Ollama

Download and install Ollama from [ollama.com](https://ollama.com).

### Pull the Default Model

```bash
ollama pull gemma2:2b
```

Or choose another model:
```bash
ollama pull llama2
ollama pull mistral
ollama pull neural-chat
```

### Start Ollama Server

Ollama runs as a background service by default. You can start it explicitly:

```bash
ollama serve
```

By default, it listens on `http://localhost:11434`.

### Environment Variables (Important!)

Before running the application, set these environment variables to optimize concurrent agent execution:

#### macOS/Linux:
```bash
export OLLAMA_MAX_LOADED_MODELS=1
export OLLAMA_NUM_PARALLEL=3
```

#### Windows (PowerShell):
```powershell
$env:OLLAMA_MAX_LOADED_MODELS=1
$env:OLLAMA_NUM_PARALLEL=3
```

These settings ensure:
- `OLLAMA_MAX_LOADED_MODELS=1`: Keep only one model in GPU memory at a time (reduces memory pressure)
- `OLLAMA_NUM_PARALLEL=3`: Allow up to 3 parallel requests (for the three concurrent reviewers)

With 24GB RAM and a 2B parameter model, you should have headroom for all three reviewers plus the synthesizer running concurrently.

## Usage

### Build

```bash
dotnet build
```

### Run

#### From stdin (interactive):
```bash
dotnet run --project CodeReviewPipeline
# Paste your code, then press Ctrl+D (macOS/Linux) or Ctrl+Z+Enter (Windows)
```

#### From a file:
```bash
dotnet run --project CodeReviewPipeline -- --file path/to/code.cs
```

#### From a git diff:
```bash
dotnet run --project CodeReviewPipeline -- --diff path/to/changes.diff
```

Or use a unified diff string directly (the app auto-detects `@@` markers):
```bash
git diff HEAD~1 | dotnet run --project CodeReviewPipeline
```

#### Specify a different Ollama model:
```bash
dotnet run --project CodeReviewPipeline -- --model llama2 --file code.cs
```

### Output

The application produces three output sections:

1. **Code Input (formatted)**: The parsed code with line numbers and diff markers if applicable
2. **Individual Reviews**: Raw output from each specialist reviewer (Security, Style, Performance)
3. **Prioritized Review**: Synthesized findings, grouped and sorted by severity

Example:
```
[Critical] [Line 42] Hardcoded API key
  API keys should never be hardcoded in source. Use environment variables or secret management.

[High] [Line 28] N+1 query pattern in loop
  The inner query runs once per loop iteration. Consider batching or using a JOIN.

[Medium] [Line 15] Unclear variable name
  Rename 'x' to 'userId' for clarity.

[Low] [No line] Missing docstring on public method
  Consider adding XML documentation comments.
```

## Failure Resilience

If one reviewer times out or fails:
- The fan-in barrier collects results from the remaining reviewers
- The Synthesizer notes the gap: `[X] review unavailable — this reviewer failed or timed out`
- The application continues and returns partial findings instead of failing entirely

## Project Structure

- `Program.cs` - Console entry point, argument parsing, workflow orchestration
- `CodeInput.cs` - Data models for code input, line metadata, and line types
- `Dispatcher.cs` - Parses three input types (pasted code, file, unified diff) into normalized CodeInput
- `ReviewAgents.cs` - Factory and Agent wrapper for the three specialist reviewers
- `Synthesizer.cs` - Merges reviews with conflict resolution and structured JSON output
- `PrioritizedReview.cs` - Output models for synthesized findings

## Notes for Development

- **Hand-parsed diffs**: Unified diff parsing is hand-implemented (no external libraries) for educational clarity
- **Binary files and renames**: Detected and skipped with warnings; not supported yet
- **Ollama schema adherence**: JSON output from Ollama is mostly reliable but can occasionally deviate. Fallback displays raw output.
- **Line number preservation**: Diff line numbers come directly from `@@ +c,d @@` hunk headers; no manual recalculation

## Troubleshooting

### "Connection refused" on port 11434
Ensure Ollama server is running:
```bash
ollama serve
```

### Agents timing out or producing empty responses
- Check that the model is loaded: `ollama list`
- Verify Ollama environment variables are set correctly
- Increase `OLLAMA_NUM_PARALLEL` if you have spare CPU/GPU capacity

### JSON deserialization failures
The app falls back to printing raw LLM output. This is expected occasionally with smaller models. Try a larger model or set `OLLAMA_NUM_PARALLEL=2` to reduce concurrent load.

## Future Enhancements

- Support for rename detection (currently skipped)
- Binary file analysis (currently skipped)
- Integration with WorkflowBuilder for more sophisticated edge patterns
- Custom configuration file for system prompts
- Streaming output for long-running reviews
