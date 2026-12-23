
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.FileProviders;
using Microsoft.OpenApi.Models;

using Sonali.API.DomainService.Base;
using Sonali.API.Hubs;
using Sonali.API.Infrastructure.DAL.Base;
using Sonali.API.Infrastructure.DAL.Cache;
using Sonali.API.Infrastructure.Data.Configurations;
using Sonali.API.Infrastructure.Data.Data;
using Sonali.API.Infrastructure.Data.Services;
using Sonali.API.Middlewares;
using Sonali.API.ServicesRegister;
using Sonali.API.Utilities;
using StackExchange.Redis;

var builder = WebApplication.CreateBuilder(args);

var configuration = builder.Configuration;

// --------------------------------------------------
// 1. Read application configuration
// --------------------------------------------------

StaticInfos.MsSqlConnectionString =
    configuration["MsSqlConnectionString"]
    ?? throw new InvalidOperationException(
        "MsSqlConnectionString is not configured.");

ReportFileSettings.BasePath =
    configuration["ReportFile:BasePath"]
    ?? throw new InvalidOperationException(
        "ReportFile:BasePath is not configured.");

var uploadPath =
    configuration["FileUpload:BasePath"]
    ?? throw new InvalidOperationException(
        "FileUpload:BasePath is not configured.");

var redisConnectionString =
    configuration["RedisConnectionString"]
    ?? throw new InvalidOperationException(
        "Redis connection string is not configured.");

builder.Services.AddSingleton<IConnectionMultiplexer>(sp =>
{
    var redisConfiguration =
        ConfigurationOptions.Parse(redisConnectionString);

    redisConfiguration.AbortOnConnectFail = false;
    redisConfiguration.ConnectRetry = 5;
    redisConfiguration.ConnectTimeout = 5000;
    redisConfiguration.ReconnectRetryPolicy =
        new ExponentialRetry(5000);

    return ConnectionMultiplexer.Connect(redisConfiguration);
});

builder.Services.AddHostedService<RedisMonitorService>();

var reportPdfPath = Path.Combine(
    ReportFileSettings.BasePath, "PDF");

// --------------------------------------------------
// 2. Create required directories
// --------------------------------------------------

Directory.CreateDirectory(uploadPath);
Directory.CreateDirectory(ReportFileSettings.BasePath);
Directory.CreateDirectory(reportPdfPath);

// Create configured temporary report directories
var tempFolders = configuration
    .GetSection("TempFileCleanup:Folders")
    .Get<string[]>() ?? Array.Empty<string>();

foreach (var folder in tempFolders)
{
    Directory.CreateDirectory(folder);
}

// --------------------------------------------------
// 3. Configure application settings
// --------------------------------------------------

builder.Services.Configure<JwtSettings>(
    configuration.GetSection("Jwt"));

builder.Services.Configure<FileUploadSettings>(
    configuration.GetSection("FileUpload"));

builder.Services.Configure<TempFileCleanupSettings>(
    configuration.GetSection("TempFileCleanup"));

// --------------------------------------------------
// 4. Database configuration
// --------------------------------------------------

builder.Services.AddDbContext<AppDbContext>(options =>
{
    options.UseSqlServer(
        StaticInfos.MsSqlConnectionString);
});

// --------------------------------------------------
// 5. Register application services
// --------------------------------------------------

ServiceRegister.Register(builder);
ValidatorRegister.Register(builder);

builder.Services.AddScoped<FluentValidationActionFilter>();

// --------------------------------------------------
// 6. Controllers and JSON configuration
// --------------------------------------------------

builder.Services.AddControllers(options =>
{
    options.Filters.Add<FluentValidationActionFilter>();

}).AddJsonOptions(options =>
{
    options.JsonSerializerOptions.Converters.Add(
        new NullableDecimalConverter());

    options.JsonSerializerOptions.Converters.Add(
        new DateOnlyJsonConverter());
});

// --------------------------------------------------
// 7. CORS
// --------------------------------------------------

var angularOrigins = configuration
    .GetSection("Cors:AllowedOrigins")
    .Get<string[]>() ?? Array.Empty<string>();

builder.Services.AddCors(options =>
{
    options.AddDefaultPolicy(policy =>
    {
        policy.WithOrigins(angularOrigins)
              .AllowAnyHeader()
              .AllowAnyMethod()
              .AllowCredentials();
    });
});

// --------------------------------------------------
// 8. Swagger
// --------------------------------------------------

builder.Services.AddEndpointsApiExplorer();

builder.Services.AddSwaggerGen(options =>
{
    options.AddSecurityDefinition("Bearer",
        new OpenApiSecurityScheme
        {
            Name = "Authorization",
            Type = SecuritySchemeType.ApiKey,
            Scheme = "Bearer",
            BearerFormat = "JWT",
            In = ParameterLocation.Header,
            Description =
                "Enter 'Bearer' followed by your JWT token."
        });

    options.AddSecurityRequirement(
        new OpenApiSecurityRequirement
        {
            {
                new OpenApiSecurityScheme
                {
                    Reference = new OpenApiReference
                    {
                        Type = ReferenceType.SecurityScheme,
                        Id = "Bearer"
                    }
                },
                Array.Empty<string>()
            }
        });
});

// --------------------------------------------------
// 9. AutoMapper
// --------------------------------------------------

builder.Services.AddAutoMapper(cfg =>
{
    cfg.AddProfile<MappingProfile>();
});

// --------------------------------------------------
// 10. Background services and SignalR
// --------------------------------------------------

builder.Services.AddHostedService<TempFileCleanupService>();

//builder.Services.AddSignalR();
// --------------------------------------------------
// SignalR + Redis Backplane
// --------------------------------------------------

builder.Services
    .AddSignalR()
    .AddStackExchangeRedis(options =>
    {
        options.Configuration =
            ConfigurationOptions.Parse(redisConnectionString);

        options.Configuration.ChannelPrefix =
            RedisChannel.Literal("Sonali.SignalR");
    });

// --------------------------------------------------
// 11. Build application
// --------------------------------------------------

var app = builder.Build();

// --------------------------------------------------
// 12. Swagger
// --------------------------------------------------

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

// --------------------------------------------------
// 13. Static files outside wwwroot
// --------------------------------------------------

app.UseStaticFiles(new StaticFileOptions
{
    FileProvider = new PhysicalFileProvider(uploadPath),
    RequestPath = "/uploads"
});

app.UseStaticFiles(new StaticFileOptions
{
    FileProvider = new PhysicalFileProvider(reportPdfPath),
    RequestPath = "/reports/pdf"
});

// --------------------------------------------------
// 14. HTTP pipeline
// --------------------------------------------------

app.UseRouting();

app.UseCors();

// Your existing custom JWT middleware
app.UseMiddleware<ApiResponseMiddleware>();

app.UseMiddleware<JwtMiddleware>();

app.UseAuthorization();

app.UseMiddleware<FileValidationMiddleware>();

// --------------------------------------------------
// 15. Endpoints
// --------------------------------------------------

app.MapHub<ChatHub>("/chathub");

app.MapControllers();

app.Run();

/// <summary>
/// Required for WebApplicationFactory integration tests.
/// </summary>
public partial class Program { }
