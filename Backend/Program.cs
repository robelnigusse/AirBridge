using AirBridge.Backend.Services;
using Microsoft.AspNetCore.Http.Features;

const long maxUploadBytes = 2L * 1024 * 1024 * 1024;

var builder = WebApplication.CreateBuilder(args);

builder.WebHost.ConfigureKestrel(options =>
{
    options.Limits.MaxRequestBodySize = maxUploadBytes;
});
builder.Services.Configure<FormOptions>(options =>
{
    options.MultipartBodyLengthLimit = maxUploadBytes;
});

builder.Services.AddControllers();
builder.Services.AddOpenApi();
builder.Services.AddSingleton<NetworkService>();
builder.Services.AddSingleton<QRCodeService>();
builder.Services.AddSingleton<FileStorageService>();

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.UseDefaultFiles();
app.UseStaticFiles();

app.UseAuthorization();

app.MapControllers();

app.Run();
