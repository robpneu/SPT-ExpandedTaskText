namespace ExpandedTaskText.Models;

public record EttConfig
{
    public bool DisplayAfterLore { get; set; }
    public string? ForceLanguage { get; set; }
}