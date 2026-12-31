using AirBridge.Backend.Models;
using AirBridge.Backend.Services;
using Microsoft.AspNetCore.Mvc;

namespace AirBridge.Backend.Controllers;

[ApiController]
[Route("api/[controller]")]
public class UploadsController : ControllerBase
{
    private readonly FileStorageService _storage;

    public UploadsController(FileStorageService storage)
    {
        _storage = storage;
    }

    [HttpPost]
    public async Task<ActionResult<IReadOnlyList<FileItem>>> UploadFiles(
        [FromForm] List<IFormFile> files,
        CancellationToken cancellationToken)
    {
        if (files is null || files.Count == 0)
        {
            return BadRequest(new { message = "No files were provided." });
        }

        var saved = new List<FileItem>(files.Count);
        foreach (var file in files)
        {
            await using var stream = file.OpenReadStream();
            saved.Add(await _storage.SaveUploadAsync(file.FileName, stream, cancellationToken));
        }

        return Created("/api/uploads", saved);
    }
}
