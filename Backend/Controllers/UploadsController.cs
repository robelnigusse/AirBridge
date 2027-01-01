using AirBridge.Backend.Models;
using AirBridge.Backend.Services;
using Microsoft.AspNetCore.Mvc;

namespace AirBridge.Backend.Controllers;

[ApiController]
[Route("api/[controller]")]
public class UploadsController : ControllerBase
{
    private readonly FileStorageService _storage;
    private readonly AccessControlService _access;

    public UploadsController(FileStorageService storage, AccessControlService access)
    {
        _storage = storage;
        _access = access;
    }

    [HttpPost]
    [DisableFormValueModelBinding]
    public async Task<ActionResult<IReadOnlyList<FileItem>>> UploadFiles(CancellationToken cancellationToken)
    {
        var isHost = _access.IsHostRequest(HttpContext);
        var session = isHost ? null : _access.GetAuthenticatedSession(HttpContext);
        if (!isHost && session is null)
        {
            return Unauthorized(new { message = "Pair this device with the PC to send files." });
        }

        using var linked = session is not null
            ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, session.RevocationCts.Token)
            : null;
        var effectiveToken = linked?.Token ?? cancellationToken;

        var saved = await MultipartUploadHelper.ReadFilesAsync(
            Request,
            AirBridgeServer.MaxUploadBytes,
            (fileName, stream, maxBytes, ct) => _storage.SaveUploadAsync(fileName, stream, maxBytes, ct),
            effectiveToken);

        if (saved.Count == 0)
        {
            return BadRequest(new { message = "No files were provided." });
        }

        return Created("/api/uploads", saved);
    }
}
