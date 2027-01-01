using AirBridge.Backend.Services;
using Microsoft.AspNetCore.Mvc;

namespace AirBridge.Backend.Controllers;

public sealed record PairRequest(string? Token, string? Pin);

[ApiController]
[Route("api/[controller]")]
public class AuthController : ControllerBase
{
    private readonly AccessControlService _access;

    public AuthController(AccessControlService access)
    {
        _access = access;
    }

    [HttpGet("status")]
    public IActionResult GetStatus()
    {
        var isHost = _access.IsHostRequest(HttpContext);
        var authenticated = isHost || _access.IsAuthenticatedClient(HttpContext);
        return Ok(new { isHost, authenticated });
    }

    [HttpPost("pair")]
    public IActionResult Pair([FromBody] PairRequest request)
    {
        if (_access.IsHostRequest(HttpContext))
        {
            return Ok(new { isHost = true, authenticated = true });
        }

        PairResult result;
        if (!string.IsNullOrWhiteSpace(request.Token))
        {
            result = _access.TryPairWithToken(request.Token, HttpContext);
        }
        else if (!string.IsNullOrWhiteSpace(request.Pin))
        {
            result = _access.TryPairWithPin(request.Pin, AccessControlService.GetClientKey(HttpContext), HttpContext);
        }
        else
        {
            return BadRequest(new { message = "Enter the 6-digit pairing code shown on the PC." });
        }

        if (result.Succeeded && result.SessionId is not null)
        {
            _access.SetSessionCookie(Response, result.SessionId);
            return Ok(new { isHost = false, authenticated = true });
        }

        if (result.FailureReason == PairFailureReason.RateLimited)
        {
            var seconds = Math.Max(1, (int)Math.Ceiling(result.RetryAfter?.TotalSeconds ?? 60));
            Response.Headers.RetryAfter = seconds.ToString();
            return StatusCode(
                StatusCodes.Status429TooManyRequests,
                new { message = $"Too many wrong codes. Wait {seconds} seconds and try again." });
        }

        var errorMessage = !string.IsNullOrWhiteSpace(request.Token)
            ? "That pairing link expired or is invalid. Enter the 6-digit code shown on the PC."
            : "That pairing code didn't match. Check the PC screen and try again.";

        return Unauthorized(new { message = errorMessage });
    }
}
