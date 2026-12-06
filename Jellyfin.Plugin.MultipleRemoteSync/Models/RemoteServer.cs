namespace Jellyfin.Plugin.MultipleRemoteSync.Models;

/// <summary>
/// Credentials of a remote Jellyfin server (normal user login) plus the session obtained with them.
/// Stored in the plugin configuration.
/// </summary>
public class RemoteServer
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    /// <summary>Display name chosen by the user.</summary>
    public string Name { get; set; } = string.Empty;

    public string Url { get; set; } = string.Empty;

    public string Username { get; set; } = string.Empty;

    public string Password { get; set; } = string.Empty;

    // Session data filled after logging in.
    public string UserId { get; set; } = string.Empty;

    public string AccessToken { get; set; } = string.Empty;

    /// <summary>Name reported by the remote server.</summary>
    public string ServerName { get; set; } = string.Empty;

    /// <summary>Id reported by the remote server (used for links to its web client).</summary>
    public string ServerId { get; set; } = string.Empty;
}

public class RemoteServerRequest
{
    public string Name { get; set; } = string.Empty;

    public string Url { get; set; } = string.Empty;

    public string Username { get; set; } = string.Empty;

    /// <summary>Empty when editing keeps the stored password.</summary>
    public string Password { get; set; } = string.Empty;
}
