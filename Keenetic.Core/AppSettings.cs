using System.Text.Json.Serialization;

namespace Keenetic.Core;

/// <summary>
/// Настройки подключения к роутеру. Хранятся в settings.json (см. <see cref="SettingsStore"/>).
/// </summary>
public sealed class AppSettings
{
    // ---- RCI (KeeneticOS CLI/JSON) ----
    public string BaseUrl { get; set; } = "https://192.168.1.1";
    public string Login { get; set; } = "admin";
    public string Password { get; set; } = "";

    // ---- SSH (Entware) ----
    public string SshHost { get; set; } = "";
    public int SshPort { get; set; } = 222;
    public string SshUser { get; set; } = "root";
    public string SshPass { get; set; } = "";

    // ---- Веб-панель nfqws-keenetic-web ----
    public string NfqwsWebUrl { get; set; } = "";
    public string NfqwsWebLogin { get; set; } = "root";
    public string NfqwsWebPass { get; set; } = "";

    /// <summary>Пакет nfqws. Пусто — определить автоматически (nfqws2-keenetic → nfqws-keenetic).</summary>
    public string NfqwsPackage { get; set; } = "";

    /// <summary>Пакет веб-панели (обновляется вместе с nfqws, если установлен).</summary>
    public string NfqwsWebPackage { get; set; } = "nfqws-keenetic-web";

    /// <summary>Принимать самоподписанный TLS-сертификат роутера.</summary>
    public bool AllowUntrustedTls { get; set; }

    /// <summary>Таймаут одной SSH-команды: opkg может работать долго.</summary>
    public int CommandTimeoutSeconds { get; set; } = 300;

    /// <summary>Хост SSH: явный SshHost, иначе берётся из BaseUrl.</summary>
    [JsonIgnore]
    public string EffectiveSshHost => !string.IsNullOrWhiteSpace(SshHost) ? SshHost.Trim() : HostFromBaseUrl;

    [JsonIgnore]
    public string HostFromBaseUrl
    {
        get
        {
            try { return new Uri(BaseUrl).Host; }
            catch { return ""; }
        }
    }

    [JsonIgnore]
    public string EffectiveSshUser => string.IsNullOrWhiteSpace(SshUser) ? "root" : SshUser.Trim();

    [JsonIgnore]
    public TimeSpan CommandTimeout => TimeSpan.FromSeconds(CommandTimeoutSeconds > 0 ? CommandTimeoutSeconds : 300);

    public AppSettings Clone() => (AppSettings)MemberwiseClone();
}
