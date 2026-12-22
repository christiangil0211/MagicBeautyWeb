namespace MagicBeauty.Store.Infrastructure.Social;

/// <summary>
/// Configuración de la sección <c>Instagram</c>. El token es secreto: va en la
/// configuración del App Service (<c>Instagram__AccessToken</c>) o en user-secrets
/// en local, nunca en el repositorio.
/// </summary>
public sealed class InstagramOptions
{
    public const string SectionName = "Instagram";

    /// <summary>Token de usuario del sistema de Meta (sin caducidad).</summary>
    public string AccessToken { get; set; } = string.Empty;

    /// <summary>Id de la cuenta profesional de Instagram en la Graph API.</summary>
    public string UserId { get; set; } = string.Empty;

    public string Username { get; set; } = "magicbeautycosmeticscali";

    public string GraphBaseUrl { get; set; } = "https://graph.facebook.com/";

    public string GraphVersion { get; set; } = "v25.0";

    public int StoriesCacheMinutes { get; set; } = 30;

    public int ReelsCacheMinutes { get; set; } = 60;

    /// <summary>Si Meta falla, el resultado vacío se guarda este tiempo para no insistir.</summary>
    public int FailureCacheMinutes { get; set; } = 5;

    public int ReelsLimit { get; set; } = 12;

    public int TimeoutSeconds { get; set; } = 10;

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(AccessToken) && !string.IsNullOrWhiteSpace(UserId);

    public string ProfileUrl => $"https://www.instagram.com/{Username}/";
}
