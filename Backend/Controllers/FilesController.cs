using AirBridge.Backend.Models;
using AirBridge.Backend.Services;
using Microsoft.AspNetCore.Mvc;

namespace AirBridge.Backend.Controllers;

[ApiController]
[Route("api/[controller]")]
public class FilesController : ControllerBase
{
    private readonly FileStorageService _storage;

    public FilesController(FileStorageService storage)
    {
        _storage = storage;
    }

    [HttpGet]
    public ActionResult<IReadOnlyList<FileItem>> GetSharedFiles()
    {
        return Ok(_storage.ListSharedFiles());
    }

    [HttpPost]
    public async Task<ActionResult<IReadOnlyList<FileItem>>> AddSharedFiles(
        [FromForm] List<IFormFile> files,
        CancellationToken cancellationToken)
    {
        if (files is null || files.Count == 0)
        {
            return BadRequest(new { message = "No files were provided." });
        }

        var added = new List<FileItem>(files.Count);
        foreach (var file in files)
        {
            await using var stream = file.OpenReadStream();
            added.Add(await _storage.AddSharedFileAsync(file.FileName, stream, cancellationToken));
        }

        return Created("/api/files", added);
    }

    [HttpDelete("{id}")]
    public IActionResult RemoveSharedFile(string id)
    {
        return _storage.DeleteSharedFile(id) ? NoContent() : NotFound();
    }

    [HttpGet("{id}/download")]
    public IActionResult DownloadSharedFile(string id)
    {
        var entry = _storage.GetSharedFile(id);
        if (entry is null) return NotFound();

        return PhysicalFile(
            entry.FullPath,
            "application/octet-stream",
            entry.Name,
            enableRangeProcessing: true);
    }
}
