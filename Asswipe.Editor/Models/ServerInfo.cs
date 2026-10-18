namespace Asswipe.Editor.Models;

public class ServerInfo
{
    public string Name { get; set; } = string.Empty;
    public string Address { get; set; } = string.Empty;
    public string PlayerCount { get; set; } = "0/64";
    public int Ping { get; set; }
}