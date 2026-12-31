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
        if (!_access.IsAuthenticatedClient(HttpContext))
        {
            return Unauthorized(new { message = "Pair this device with the PC to send files." });
        }

        var saved = await MultipartUploadHelper.ReadFilesAsync(
            Request,
            AirBridgeServer.MaxUploadBytes,
            (fileName, stream, maxBytes, ct) => _storage.SaveUploadAsync(fileName, stream, maxBytes, ct),
            cancellationToken);

        if (saved.Count == 0)
        {
            return BadRequest(new { message = "No files were provided." });
        }

        return Created("/api/uploads", saved);
    }
}
