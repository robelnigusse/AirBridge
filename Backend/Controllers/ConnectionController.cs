using AirBridge.Backend.Services;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Mvc;

namespace AirBridge.Backend.Controllers;

[ApiController]
[Route("api/[controller]")]
public class ConnectionController : ControllerBase
{
    private readonly NetworkService _networkService;
    private readonly QRCodeService _qrCodeService;
    private readonly AccessControlService _access;
    private readonly IServer _server;

    public ConnectionController(
        NetworkService networkService,
        QRCodeService qrCodeService,
        AccessControlService access,
        IServer server)
    {
        _networkService = networkService;
        _qrCodeService = qrCodeService;
        _access = access;
        _server = server;
    }

    [HttpGet("info")]
    public IActionResult GetConnectionInfo()
    {
        Response.Headers.CacheControl = "no-store";

        var isHost = _access.IsHostRequest(HttpContext);
        var authenticated = isHost || _access.IsAuthenticatedClient(HttpContext);

        if (!authenticated)
        {
            return Ok(new
            {
                isHost = false,
                authenticated = false,
                hasNetwork = false,
                ipAddress = string.Empty,
                url = string.Empty,
                maxUploadBytes = AirBridgeServer.MaxUploadBytes,
            });
        }

        var ip = _networkService.TryGetLocalIPAddress();
        if (string.IsNullOrWhiteSpace(ip))
        {
            return Ok(new
            {
                isHost,
                authenticated = true,
                hasNetwork = false,
                ipAddress = string.Empty,
                url = string.Empty,
                maxUploadBytes = AirBridgeServer.MaxUploadBytes,
            });
        }

        var url = BuildConnectionUrl(ip);

        if (!isHost)
        {
            return Ok(new
            {
                isHost = false,
                authenticated = true,
                hasNetwork = true,
                ipAddress = ip,
                url,
                maxUploadBytes = AirBridgeServer.MaxUploadBytes,
            });
        }

        var credentials = _access.GetCredentials();
        var pairingUrl = BuildPairingUrl(url, credentials.Token);

        return Ok(new
        {
            isHost = true,
            authenticated = true,
            hasNetwork = true,
            ipAddress = ip,
            url,
            pairingUrl,
            pin = credentials.Pin,
            maxUploadBytes = AirBridgeServer.MaxUploadBytes,
        });
    }

    [HttpGet("qr")]
    public IActionResult GetQRCode()
    {
        Response.Headers.CacheControl = "no-store";

        if (!_access.IsHostRequest(HttpContext))
        {
            return _access.IsAuthenticatedClient(HttpContext)
                ? StatusCode(StatusCodes.Status403Forbidden, new { message = "Only the host PC can view the pairing QR code." })
                : Unauthorized(new { message = "Only the host PC can view the pairing QR code." });
        }

        var ip = _networkService.TryGetLocalIPAddress();
        if (string.IsNullOrWhiteSpace(ip))
        {
            return StatusCode(
                StatusCodes.Status503ServiceUnavailable,
                new { message = "No active local IPv4 network address found." });
        }

        var credentials = _access.GetCredentials();
        var pairingUrl = BuildPairingUrl(BuildConnectionUrl(ip), credentials.Token);
        var qrCodeBytes = _qrCodeService.GenerateQRCode(pairingUrl);
        return File(qrCodeBytes, "image/png");
    }

    [HttpPost("rotate")]
    public IActionResult RotatePairingCode()
    {
        if (!_access.IsHostRequest(HttpContext))
        {
            return _access.IsAuthenticatedClient(HttpContext)
                ? StatusCode(StatusCodes.Status403Forbidden, new { message = "Only the host PC can reset the pairing code." })
                : Unauthorized(new { message = "Only the host PC can reset the pairing code." });
        }

        var credentials = _access.RotateCredentials();
        var ip = _networkService.TryGetLocalIPAddress();
        var url = string.IsNullOrWhiteSpace(ip) ? string.Empty : BuildConnectionUrl(ip);
        var pairingUrl = string.IsNullOrWhiteSpace(url) ? string.Empty : BuildPairingUrl(url, credentials.Token);

        return Ok(new
        {
            hasNetwork = !string.IsNullOrWhiteSpace(ip),
            ipAddress = ip ?? string.Empty,
            url,
            pairingUrl,
            pin = credentials.Pin,
        });
    }

    private string BuildConnectionUrl(string ip)
    {
        var port = GetListeningHttpPort();
        return port is null or 80 ? $"http://{ip}" : $"http://{ip}:{port}";
    }

    private static string BuildPairingUrl(string baseUrl, string token)
    {
        return $"{baseUrl}/?token={Uri.EscapeDataString(token)}";
    }

    private int? GetListeningHttpPort()
    {
        var addresses = _server.Features.Get<IServerAddressesFeature>()?.Addresses;
        if (addresses is not null)
        {
            foreach (var address in addresses)
            {
                var normalized = address
                    .Replace("://+:", "://localhost:", StringComparison.Ordinal)
                    .Replace("://*:", "://localhost:", StringComparison.Ordinal);

                if (Uri.TryCreate(normalized, UriKind.Absolute, out var uri) &&
                    uri.Scheme == Uri.UriSchemeHttp &&
                    uri.Port > 0)
                {
                    return uri.Port;
                }
            }
        }

        var request = HttpContext.Request;
        return request.Host.Port ?? (request.IsHttps ? 443 : 80);
    }
}
