namespace AppProof.Models;

public enum LocalAiCliKind
{
    Claude,
    Gemini,
    Codex
}

public sealed record LocalAiCliTool(LocalAiCliKind Kind, string CommandName, string MenuLabel);
