using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Net.Http.Headers;

namespace AirBridge.Backend.Services;

public static class MultipartUploadHelper
{
    private const int DefaultBoundaryLengthLimit = 128;

    public static async Task<List<T>> ReadFilesAsync<T>(
        HttpRequest request,
        long maxBytes,
        Func<string?, Stream, long, CancellationToken, Task<T>> handleFileAsync,
        CancellationToken cancellationToken)
    {
        if (request.ContentLength is { } contentLength && contentLength > maxBytes)
        {
            throw new BadHttpRequestException(
                $"Upload exceeds the {maxBytes / (1024 * 1024 * 1024)} GB limit.",
                StatusCodes.Status413PayloadTooLarge);
        }

        if (!MediaTypeHeaderValue.TryParse(request.ContentType, out var mediaType) ||
            !mediaType.MediaType.Equals("multipart/form-data", StringComparison.OrdinalIgnoreCase))
        {
            throw new BadHttpRequestException(
                "Expected a multipart/form-data upload.",
                StatusCodes.Status400BadRequest);
        }

        var boundary = HeaderUtilities.RemoveQuotes(mediaType.Boundary).Value;
        if (string.IsNullOrWhiteSpace(boundary) || boundary.Length > DefaultBoundaryLengthLimit)
        {
            throw new BadHttpRequestException(
                "Missing or invalid multipart boundary.",
                StatusCodes.Status400BadRequest);
        }

        var reader = new MultipartReader(boundary, request.Body)
        {
            BodyLengthLimit = maxBytes,
        };

        var results = new List<T>();
        long remainingBytes = maxBytes;

        try
        {
            while (await reader.ReadNextSectionAsync(cancellationToken) is { } section)
            {
                if (!ContentDispositionHeaderValue.TryParse(section.ContentDisposition, out var contentDisposition))
                {
                    continue;
                }

                if (!contentDisposition.DispositionType.Equals("form-data", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var hasFileName = contentDisposition.FileName.HasValue || contentDisposition.FileNameStar.HasValue;
                if (!hasFileName)
                {
                    continue;
                }

                var fileName = contentDisposition.FileNameStar.HasValue
                    ? contentDisposition.FileNameStar.Value
                    : HeaderUtilities.RemoveQuotes(contentDisposition.FileName).Value;

                var item = await handleFileAsync(fileName, section.Body, remainingBytes, cancellationToken);
                results.Add(item);

                if (item is Models.FileItem fileItem)
                {
                    remainingBytes = Math.Max(0, remainingBytes - fileItem.Size);
                }
            }
        }
        catch (InvalidDataException ex)
        {
            throw new BadHttpRequestException(ex.Message, StatusCodes.Status400BadRequest, ex);
        }

        return results;
    }
}
