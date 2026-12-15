using AppProof.Services;

namespace AppProof.Models;

public enum LocalAiCliKind
{
    Claude,
    Gemini,
    Codex
}

public sealed record LocalAiCliTool(LocalAiCliKind Kind, string CommandName)
{
    public string MenuLabel => Kind switch
    {
        LocalAiCliKind.Claude => Loc.Get("Ai_CliLabelClaude"),
        LocalAiCliKind.Gemini => Loc.Get("Ai_CliLabelGemini"),
        LocalAiCliKind.Codex => Loc.Get("Ai_CliLabelCodex"),
        _ => CommandName
    };
}
