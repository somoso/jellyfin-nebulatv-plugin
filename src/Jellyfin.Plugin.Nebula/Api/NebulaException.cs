using System.Net;

namespace Jellyfin.Plugin.Nebula.Api;

/// <summary>Nebula refused or failed a request.</summary>
public class NebulaException(string message, HttpStatusCode? status = null) : Exception(message)
{
    public HttpStatusCode? Status { get; } = status;
}

/// <summary>The stored credentials don't work (any more), so the user has to link again.</summary>
public sealed class NebulaAuthException(string message, HttpStatusCode? status = null) : NebulaException(message, status);
