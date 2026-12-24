namespace Auth;

public sealed class AuthOptions
{
    /// <summary>Issuer URL; metadata is read from {Authority}/.well-known/openid-configuration.</summary>
    public string Authority { get; set; } = "";

    public string Audience { get; set; } = "";

    /// <summary>Claim that identifies the user.</summary>
    public string UsernameClaim { get; set; } = "preferred_username";

    /// <summary>
    /// How long after `exp` a token is still accepted. Zero on the gateway; the internal services allow a little,
    /// so a token that expires in the middle of a booking does not leave it half done.
    /// </summary>
    public TimeSpan ClockSkew { get; set; } = TimeSpan.Zero;
}
