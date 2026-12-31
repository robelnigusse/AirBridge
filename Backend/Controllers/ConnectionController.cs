using Microsoft.AspNetCore.Mvc;
using AirBridge.Backend.Services;

namespace AirBridge.Backend.Controllers;

[ApiController]
[Route("api/[controller]")]
public class ConnectionController : ControllerBase
{
    private readonly NetworkService _networkService;
    private readonly QRCodeService _qrCodeService;

    public ConnectionController(NetworkService networkService, QRCodeService qrCodeService)
    {
        _qrCodeService = qrCodeService;
        _networkService = networkService;
    }

    [HttpGet("info")]
    public IActionResult GetConnectionInfo()
    {
        var ip = _networkService.GetLocalIPAddress();

        return Ok(new
        {
            IpAddress = ip,
            Url = $"http://{ip}:5173"
        });
    }
    [HttpGet("qr")]
    public IActionResult GetQRCode()
    {
        var ip = _networkService.GetLocalIPAddress();
        var url = $"http://{ip}:5173";

        var qrCodeBytes = _qrCodeService.GenerateQRCode(url);

        return File(qrCodeBytes, "image/png");
    }
}