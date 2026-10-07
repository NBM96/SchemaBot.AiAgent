namespace SchemaBot.SettingService.Core;

public sealed class ToolServerStatus
{
    public string Name { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public bool Available { get; set; }
    public List<string> Tools { get; set; } = new();
    public string? Error { get; set; }
}
