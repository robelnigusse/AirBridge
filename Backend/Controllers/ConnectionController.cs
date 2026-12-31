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
    private readonly IServer _server;

    public ConnectionController(
        NetworkService networkService,
        QRCodeService qrCodeService,
        IServer server)
    {
        _networkService = networkService;
        _qrCodeService = qrCodeService;
        _server = server;
    }

    [HttpGet("info")]
    public IActionResult GetConnectionInfo()
    {
        var ip = _networkService.GetLocalIPAddress();
        return Ok(new
        {
            IpAddress = ip,
            Url = BuildConnectionUrl(ip),
        });
    }

    [HttpGet("qr")]
    public IActionResult GetQRCode()
    {
        var ip = _networkService.GetLocalIPAddress();
        var qrCodeBytes = _qrCodeService.GenerateQRCode(BuildConnectionUrl(ip));
        Response.Headers.CacheControl = "no-store";
        return File(qrCodeBytes, "image/png");
    }

    private string BuildConnectionUrl(string ip)
    {
        var port = GetListeningHttpPort();
        return port is null or 80 ? $"http://{ip}" : $"http://{ip}:{port}";
    }

    private int? GetListeningHttpPort()
    {
        var addresses = _server.Features.Get<IServerAddressesFeature>()?.Addresses;
        if (addresses is not null)
        {
            foreach (var address in addresses)
            {
                if (Uri.TryCreate(address, UriKind.Absolute, out var uri) &&
                    uri.Scheme == Uri.UriSchemeHttp)
                {
                    return uri.Port;
                }
            }
        }

        var request = HttpContext.Request;
        return request.Host.Port ?? (request.IsHttps ? 443 : 80);
    }
}
