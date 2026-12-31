using System.Text.Json;
using AirBridge.Backend.Services;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.FileProviders;

namespace AirBridge.Backend;

public static class AirBridgeServer
{
    public const long MaxUploadBytes = 2L * 1024 * 1024 * 1024;

    public static WebApplication Build(
        string[] args,
        string[]? urls = null,
        string? contentRoot = null,
        string? storageRoot = null,
        string? uploadsRoot = null,
        IFileProvider? webRootFileProvider = null)
    {
        var options = new WebApplicationOptions
        {
            Args = args,
            ContentRootPath = string.IsNullOrWhiteSpace(contentRoot) ? null : contentRoot,
        };

        var builder = WebApplication.CreateBuilder(options);

        if (urls is { Length: > 0 })
        {
            builder.WebHost.UseUrls(urls);
        }

        if (!string.IsNullOrWhiteSpace(storageRoot) || !string.IsNullOrWhiteSpace(uploadsRoot))
        {
            var overrides = new Dictionary<string, string?>();
            if (!string.IsNullOrWhiteSpace(storageRoot))
            {
                overrides["Storage:Root"] = storageRoot;
            }
            if (!string.IsNullOrWhiteSpace(uploadsRoot))
            {
                overrides["Storage:Uploads"] = uploadsRoot;
            }
            builder.Configuration.AddInMemoryCollection(overrides);
        }

        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            kestrel.Limits.MaxRequestBodySize = MaxUploadBytes;
        });
        builder.Services.Configure<FormOptions>(form =>
        {
            form.MultipartBodyLengthLimit = MaxUploadBytes;
        });

        var mvc = builder.Services.AddControllers();
        var backendAssembly = typeof(AirBridgeServer).Assembly;
        if (!string.Equals(
                builder.Environment.ApplicationName,
                backendAssembly.GetName().Name,
                StringComparison.OrdinalIgnoreCase))
        {
            mvc.AddApplicationPart(backendAssembly);
        }

        builder.Services.AddSingleton<NetworkService>();
        builder.Services.AddSingleton<QRCodeService>();
        builder.Services.AddSingleton<FileStorageService>();
        builder.Services.AddSingleton<AccessControlService>();
        builder.Services.AddSingleton<SharedFilesChangeNotifier>();

        var app = builder.Build();

        app.UseExceptionHandler(errorApp =>
        {
            errorApp.Run(async context =>
            {
                var exception = context.Features.Get<IExceptionHandlerFeature>()?.Error;
                var statusCode = StatusCodes.Status500InternalServerError;
                var message = "An unexpected server error occurred.";

                if (exception is BadHttpRequestException badRequest)
                {
                    statusCode = badRequest.StatusCode;
                    message = statusCode == StatusCodes.Status413PayloadTooLarge
                        ? "Upload exceeds the 2 GB limit."
                        : badRequest.Message;
                }

                context.Response.StatusCode = statusCode;
                if (context.Request.Path.StartsWithSegments("/api"))
                {
                    context.Response.ContentType = "application/json";
                    await context.Response.WriteAsync(JsonSerializer.Serialize(new { message }));
                }
            });
        });

        app.Use(async (context, next) =>
        {
            if (context.Request.Path.StartsWithSegments("/api"))
            {
                var access = context.RequestServices.GetRequiredService<AccessControlService>();

                if (access.IsCrossSiteRequest(context.Request))
                {
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    await context.Response.WriteAsJsonAsync(new { message = "Cross-site requests are not allowed." });
                    return;
                }

                var isSafeMethod = HttpMethods.IsGet(context.Request.Method)
                    || HttpMethods.IsHead(context.Request.Method)
                    || HttpMethods.IsOptions(context.Request.Method);

                if (!isSafeMethod && !access.HasClientRequestHeader(context.Request))
                {
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    await context.Response.WriteAsJsonAsync(new { message = "Missing required client header." });
                    return;
                }
            }

            await next();
        });

        if (webRootFileProvider is not null)
        {
            app.UseDefaultFiles(new DefaultFilesOptions
            {
                FileProvider = webRootFileProvider,
            });
            app.UseStaticFiles(new StaticFileOptions
            {
                FileProvider = webRootFileProvider,
            });
        }
        else
        {
            app.UseDefaultFiles();
            app.UseStaticFiles();
        }

        app.MapControllers();

        return app;
    }
}
