using System.ComponentModel.DataAnnotations;

namespace Logistics.Web.Auth;

/// <summary>
/// Sign-in settings. The signing key comes from the environment (JWT_SIGNING_KEY), never from source code.
/// The host refuses to start if the key is missing or shorter than 32 characters.
/// </summary>
public sealed class AuthSettings
{
    public const string Issuer = "logistics-dev";
    public const string Audience = "logistics-api";

    [Required(AllowEmptyStrings = false)]
    [MinLength(32, ErrorMessage = "JWT_SIGNING_KEY must be at least 32 characters.")]
    public string SigningKey { get; set; } = "";
}

public sealed record TokenRequest(string? UserName, string? Password);
