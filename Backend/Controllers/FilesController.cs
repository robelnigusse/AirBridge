using AirBridge.Backend.Models;
using AirBridge.Backend.Services;
using Microsoft.AspNetCore.Mvc;

namespace AirBridge.Backend.Controllers;

[ApiController]
[Route("api/[controller]")]
public class FilesController : ControllerBase
{
    private readonly FileStorageService _storage;
    private readonly AccessControlService _access;
    private readonly SharedFilesChangeNotifier _notifier;
    private readonly IHostApplicationLifetime _lifetime;

    public FilesController(
        FileStorageService storage,
        AccessControlService access,
        SharedFilesChangeNotifier notifier,
        IHostApplicationLifetime lifetime)
    {
        _storage = storage;
        _access = access;
        _notifier = notifier;
        _lifetime = lifetime;
    }

    [HttpGet]
    public ActionResult<IReadOnlyList<FileItem>> GetSharedFiles()
    {
        var isHost = _access.IsHostRequest(HttpContext);
        var session = isHost ? null : _access.GetAuthenticatedSession(HttpContext);
        if (!isHost && session is null)
        {
            return Unauthorized(new { message = "Pair this device with the PC to view shared files." });
        }

        return Ok(_storage.ListSharedFiles(session?.DeviceId));
    }

    [HttpGet("events")]
    public async Task StreamChanges()
    {
        var isHost = _access.IsHostRequest(HttpContext);
        var session = isHost ? null : _access.GetAuthenticatedSession(HttpContext);
        if (!isHost && session is null)
        {
            Response.StatusCode = StatusCodes.Status401Unauthorized;
            await Response.WriteAsJsonAsync(new { message = "Pair this device with the PC first." });
            return;
        }

        Response.Headers.ContentType = "text/event-stream";
        Response.Headers.CacheControl = "no-cache";
        Response.Headers["X-Accel-Buffering"] = "no";

        var becameOnline = session?.IncrementStreams() ?? false;
        if (becameOnline)
        {
            _access.NotifyDeviceActivity();
        }

        var revocationToken = session?.RevocationCts.Token ?? CancellationToken.None;
        var (subscriptionId, reader) = _notifier.Subscribe(session?.DeviceId);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(
            HttpContext.RequestAborted,
            _lifetime.ApplicationStopping,
            revocationToken);
        var ct = linked.Token;

        try
        {
            await Response.WriteAsync($"retry: 3000\nevent: ready\ndata: {_notifier.CurrentVersion}\n\n", ct);
            await Response.Body.FlushAsync(ct);

            while (!ct.IsCancellationRequested)
            {
                using var heartbeat = CancellationTokenSource.CreateLinkedTokenSource(ct);
                heartbeat.CancelAfter(TimeSpan.FromSeconds(20));

                try
                {
                    if (await reader.WaitToReadAsync(heartbeat.Token))
                    {
                        long latestVersion = _notifier.CurrentVersion;
                        while (reader.TryRead(out var version))
                        {
                            latestVersion = version;
                        }

                        await Response.WriteAsync($"event: files-changed\ndata: {latestVersion}\n\n", ct);
                        await Response.Body.FlushAsync(ct);
                    }
                    else
                    {
                        break;
                    }
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    session?.Touch(DateTimeOffset.UtcNow);
                    await Response.WriteAsync(": ping\n\n", ct);
                    await Response.Body.FlushAsync(ct);
                }
            }
        }
        catch (OperationCanceledException)
        {
            if (revocationToken.IsCancellationRequested &&
                !HttpContext.RequestAborted.IsCancellationRequested &&
                !_lifetime.ApplicationStopping.IsCancellationRequested)
            {
                try
                {
                    using var writeTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(1));
                    await Response.WriteAsync("event: revoked\ndata: disconnected\n\n", writeTimeout.Token);
                    await Response.Body.FlushAsync(writeTimeout.Token);
                }
                catch
                {
                    // Best-effort revocation notice.
                }
            }
        }
        finally
        {
            _notifier.Unsubscribe(subscriptionId);
            if (session is not null)
            {
                var wentOffline = session.DecrementStreams();
                if (wentOffline)
                {
                    _access.NotifyDeviceActivity();
                }
            }
        }
    }

    [HttpPost]
    [DisableFormValueModelBinding]
    public async Task<ActionResult<IReadOnlyList<FileItem>>> AddSharedFiles(CancellationToken cancellationToken)
    {
        if (!_access.IsHostRequest(HttpContext))
        {
            return _access.IsAuthenticatedClient(HttpContext)
                ? StatusCode(StatusCodes.Status403Forbidden, new { message = "Only the host PC can add shared files." })
                : Unauthorized(new { message = "Only the host PC can add shared files." });
        }

        var added = await MultipartUploadHelper.ReadFilesAsync(
            Request,
            AirBridgeServer.MaxUploadBytes,
            (fileName, stream, maxBytes, ct) => _storage.AddSharedFileAsync(fileName, stream, maxBytes, ct),
            cancellationToken);

        if (added.Count == 0)
        {
            return BadRequest(new { message = "No files were provided." });
        }

        _notifier.NotifyChanged();
        return Created("/api/files", added);
    }

    [HttpDelete("{id}")]
    public IActionResult RemoveSharedFile(string id)
    {
        if (!_access.IsHostRequest(HttpContext))
        {
            return _access.IsAuthenticatedClient(HttpContext)
                ? StatusCode(StatusCodes.Status403Forbidden, new { message = "Only the host PC can remove shared files." })
                : Unauthorized(new { message = "Only the host PC can remove shared files." });
        }

        var targets = _storage.GetSharedFileTargets(id);
        var result = _storage.DeleteSharedFile(id);
        switch (result)
        {
            case DeleteFileResult.Deleted:
                _notifier.NotifyChanged(targets);
                return NoContent();
            case DeleteFileResult.InUse:
                return Conflict(new { message = "That file is currently being downloaded. Try again in a moment." });
            default:
                return NotFound(new { message = "That file is no longer shared." });
        }
    }

    [HttpGet("{id}/download")]
    public IActionResult DownloadSharedFile(string id)
    {
        var isHost = _access.IsHostRequest(HttpContext);
        var session = isHost ? null : _access.GetAuthenticatedSession(HttpContext);
        if (!isHost && session is null)
        {
            return Unauthorized(new { message = "Pair this device with the PC to download files." });
        }

        var entry = _storage.GetSharedFile(id, session?.DeviceId);
        if (entry is null) return NotFound(new { message = "That file is no longer shared." });

        if (session is not null)
        {
            var registration = session.RevocationCts.Token.Register(() => HttpContext.Abort());
            HttpContext.Response.RegisterForDispose(registration);
        }

        return PhysicalFile(
            entry.FullPath,
            "application/octet-stream",
            entry.Name,
            enableRangeProcessing: true);
    }
}
