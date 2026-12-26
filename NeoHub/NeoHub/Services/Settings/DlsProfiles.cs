using System.Net;
using System.Security.Cryptography;
using DSC.TLink.DLSProNet;
using Microsoft.AspNetCore.DataProtection;

namespace NeoHub.Services.Settings;

public sealed class DlsProfiles
{
    private readonly IDataProtectionProvider provider;

    public DlsProfiles(ISettingsPersistenceService settings)
    {
        provider = DataProtectionProvider.Create(new DirectoryInfo(Path.Combine(settings.PersistPath,"dls-keys")), builder =>
        {
            builder.SetApplicationName("NeoHub.DLS");
            if (OperatingSystem.IsWindows()) builder.ProtectKeysWithDpapi();
        });
    }

    private IDataProtector Protector(string integration) =>
        provider.CreateProtector("DlsProfile.v1", integration.ToUpperInvariant());

    private (string Account, string AccessCode) Credentials(string integration, DlsProfile profile)
    {
        try
        {
            var value = Protector(integration).Unprotect(profile.ProtectedCredentials);
            if (value.Length == 10) return (value[..4], value[4..]);
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException) { }
        throw new InvalidOperationException("Cannot open the saved DLS credentials. Re-enter both codes in Connections.");
    }

    public DlsProfile Save(string integration, DlsProfile? previous, string host, int port,
        string? panelId, DlsMode mode, string? account, string? access)
    {
        account = account?.Trim();
        access = access?.Trim();
        if (previous != null && (string.IsNullOrEmpty(account) || string.IsNullOrEmpty(access)))
        {
            var saved = Credentials(integration,previous);
            if (string.IsNullOrEmpty(account)) account = saved.Account;
            if (string.IsNullOrEmpty(access)) access = saved.AccessCode;
        }
        if (!IPAddress.TryParse(host?.Trim(),out var ip)) throw new ArgumentException("Enter the panel's DLS IP address.");
        if (port is < 1 or > 65535) throw new ArgumentException("DLS port must be between 1 and 65535.");
        var id = string.IsNullOrWhiteSpace(panelId) ? integration : panelId.Trim();
        if (id.Length != 12 || !id.All(char.IsAsciiHexDigit)) throw new ArgumentException("Enter the 12-digit hexadecimal DLS panel ID.");
        if (account?.Length != 4 || !account.All(char.IsAsciiHexDigit)) throw new ArgumentException("Enter a four-digit hexadecimal TLink account.");
        if (access?.Length != 6 || !access.All(char.IsAsciiHexDigit)) throw new ArgumentException("Enter a six-digit hexadecimal DLS access code.");
        return new DlsProfile {
            Host = ip.ToString(), Port = port, Mode = mode,
            PanelId = id.Equals(integration,StringComparison.OrdinalIgnoreCase) ? null : id.ToUpperInvariant(),
            ProtectedCredentials = Protector(integration).Protect(account + access)
        };
    }

    public DlsConnection Open(string integration, DlsProfile profile)
    {
        var saved = Credentials(integration,profile);
        return new DlsConnection {
            Address = IPAddress.Parse(profile.Host), Port = profile.Port, Mode = profile.Mode,
            PanelId = string.IsNullOrWhiteSpace(profile.PanelId) ? integration : profile.PanelId,
            Account = saved.Account, AccessCode = saved.AccessCode
        };
    }
}
