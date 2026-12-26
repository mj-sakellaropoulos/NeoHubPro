namespace DSC.TLink.DLSProNet;

public sealed class DlsProfile
{
    public string Host { get; set; } = "";
    public int Port { get; set; } = 3062;
    public DlsMode Mode { get; set; }
    public string? PanelId { get; set; }
    public string ProtectedCredentials { get; set; } = "";
}
