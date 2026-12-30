using DSC.TLink;
using DSC.TLink.ITv2;
using NeoHub.Components;
using NeoHub.Services;
using NeoHub.Services.Settings;
using NeoHub.Services.Diagnostics;
using NeoHub.Api.WebSocket;
using NeoHub.Services.PanelConfiguration;
using MudBlazor.Services;

namespace NeoHub
{
    public class Program
    {
        public static void Main(string[] args)
        {
            var builder = WebApplication.CreateBuilder(args);

            // Migrate legacy settings format if needed (safe to remove once all deployments are migrated)
            SettingsMigration.MigrateIfNeeded(builder.Environment.ContentRootPath);

            // Load user settings from persist folder (overrides appsettings.json).
            // Path respects NEOHUB_PERSIST_PATH env var (used by HA addon to point to addon_config).
            builder.Configuration.AddJsonFile(
                SettingsPersistenceService.GetSettingsFilePath(builder.Environment.ContentRootPath),
                optional: true, 
                reloadOnChange: true);

            // Register settings
            builder.Services.Configure<PanelConnectionsSettings>(
                builder.Configuration.GetSection(PanelConnectionsSettings.SectionName));
            builder.Services.Configure<DiagnosticsSettings>(
                builder.Configuration.GetSection(DiagnosticsSettings.SectionName));
            builder.Services.Configure<ApplicationSettings>(
                builder.Configuration.GetSection(ApplicationSettings.SectionName));

            // Register settings services
            builder.Services.AddSingleton<ISettingsDiscoveryService, SettingsDiscoveryService>();
            builder.Services.AddSingleton<ISettingsPersistenceService, SettingsPersistenceService>();

            // Diagnostics log service (must be before logging configuration)
            builder.Services.AddSingleton<IDiagnosticsLogService, DiagnosticsLogService>();

            // Add custom logging provider
            builder.Logging.ClearProviders();
            builder.Logging.AddConsole();
            builder.Logging.AddDebug();
            builder.Logging.Services.AddSingleton<ILoggerProvider, DiagnosticsLoggerProvider>();

            // Allow Trace-level logs to reach the DiagnosticsLoggerProvider.
            // The provider does its own filtering via DiagnosticsSettings.MinimumLogLevel.
            // Without this, the framework's default "Information" floor discards Trace/Debug
            // before they ever reach the provider.
            builder.Logging.AddFilter<DiagnosticsLoggerProvider>(null, LogLevel.Trace);

            // HttpContextAccessor for Home Assistant ingress path base
            builder.Services.AddHttpContextAccessor();

            // Add Blazor services
            builder.Services.AddRazorComponents()
                .AddInteractiveServerComponents();

            // MediatR
            builder.Services.AddMediatR(cfg => cfg.RegisterServicesFromAssemblies(
                typeof(Program).Assembly,
                typeof(StartupExtensions).Assembly));

            // Application services
            builder.Services.AddSingleton<IPanelStateService, PanelStateService>();
            builder.Services.AddHostedService<AlarmStatusMonitor>();
            builder.Services.AddHostedService<DevicePoller>();
            builder.Services.AddSingleton<IPanelCommandService, PanelCommandService>();
            builder.Services.AddSingleton<IPanelUserService, PanelUserService>();
            builder.Services.AddSingleton<IPanelUserListFileService, PanelUserListFileService>();
            builder.Services.AddSingleton<PanelControlsService>();
            builder.Services.AddSingleton<IPanelOutputService>(sp => sp.GetRequiredService<PanelControlsService>());
            builder.Services.AddSingleton<DSC.TLink.DLSProNet.DLSProNetAPI>();
            builder.Services.AddSingleton<DlsProfiles>();
            builder.Services.AddSingleton<IPanelConfigurationService, PanelConfigurationService>();
            builder.Services.AddSingleton<IPanelConfigFileService, PanelConfigFileService>();
            builder.Services.AddSingleton<IPanelAccessCodeService, PanelAccessCodeService>();
            builder.Services.AddSingleton<ISessionMonitor, SessionMonitor>();
            builder.Services.AddSingleton<IConnectionSettingsProvider, ConnectionSettingsProvider>();

            // WebSocket API
            builder.Services.AddSingleton<PanelWebSocketHandler>();

            // TLink infrastructure
            var listenPort = builder.Configuration.GetValue(
                $"{ApplicationSettings.SectionName}:{nameof(ApplicationSettings.ListenPort)}",
                ConnectionSettings.DefaultListenPort);
            builder.UseITv2(listenPort);

            // Configure Kestrel — web UI ports
            var webIp = Environment.GetEnvironmentVariable("NEOHUB_WEB_IP");
            var clients = Environment.GetEnvironmentVariable("NEOHUB_CLIENTS");
            var restricted = webIp != null || clients != null;
            var allowedClients = (clients ?? "")
                .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .Select(value => System.Net.IPAddress.Parse(value).MapToIPv6()).ToHashSet();
            builder.WebHost.ConfigureKestrel((context, options) =>
            {
                var httpPort = context.Configuration.GetValue("HttpPort", 8080);
                var httpsPort = context.Configuration.GetValue("HttpsPort", 8443);
                var enableHttps = context.Configuration.GetValue("EnableHttps", false);

                if (restricted)
                {
                    options.ListenLocalhost(httpPort);
                    if (!string.IsNullOrWhiteSpace(webIp))
                    {
                        var address = System.Net.IPAddress.Parse(webIp);
                        if (!System.Net.IPAddress.IsLoopback(address)) options.Listen(address, httpPort);
                    }
                    if (enableHttps) options.ListenLocalhost(httpsPort, listener => listener.UseHttps());
                    return;
                }

                options.ListenAnyIP(httpPort);

                if (enableHttps)
                {
                    options.ListenAnyIP(httpsPort, listenOptions => listenOptions.UseHttps());
                }
            });

            // Add MudBlazor services
            builder.Services.AddMudServices();

            var app = builder.Build();

            var logger = app.Services.GetRequiredService<ILogger<Program>>();
            logger.LogInformation("NeoHub build {buildNumber} GitHub hash {hash} build datetime UTC {buildDateTime}", BuildInfo.BuildNumber, BuildInfo.GitCommit,  BuildInfo.BuildTimeUtc);
            // Force initialization
            app.Services.GetRequiredService<ISettingsDiscoveryService>();

            if (restricted)
            {
                app.Use(async (ctx, next) =>
                {
                    var peer = ctx.Connection.RemoteIpAddress;
                    if (peer == null || (!System.Net.IPAddress.IsLoopback(peer) && !allowedClients.Contains(peer.MapToIPv6())))
                    {
                        ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
                        return;
                    }
                    await next();
                });
            }
            app.UseWebSockets();

            // HA ingress support: set PathBase from X-Ingress-Path header
            app.Use(async (context, next) =>
            {
                var ingressPath = context.Request.Headers["X-Ingress-Path"].FirstOrDefault();
                if (!string.IsNullOrEmpty(ingressPath))
                {
                    context.Request.PathBase = ingressPath;
                }
                await next();
            });

            if (!app.Environment.IsDevelopment())
            {
                app.UseExceptionHandler("/Error");
                app.UseHsts();
            }

            // Allow only the compact keypad to be embedded by the configured HA frontend.
            var keypadOrigins = new List<string> { "'self'" };
            foreach (var value in (app.Configuration["Keypad:FrameOrigins"] ??
                "http://127.0.0.1:8123 http://localhost:8123").Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                if (!Uri.TryCreate(value, UriKind.Absolute, out var origin) ||
                    origin.Scheme is not ("http" or "https") || origin.UserInfo.Length != 0 ||
                    origin.PathAndQuery != "/" || origin.Fragment.Length != 0)
                    throw new InvalidOperationException("Keypad:FrameOrigins must contain space-separated HTTP(S) origins.");
                keypadOrigins.Add(origin.GetLeftPart(UriPartial.Authority));
            }
            app.Use(async (context, next) =>
            {
                if (context.Request.Path.StartsWithSegments("/keypad/card"))
                {
                    context.Response.OnStarting(() =>
                    {
                        if (context.GetEndpoint()?.Metadata.GetMetadata<Microsoft.AspNetCore.Components.Endpoints.ComponentTypeMetadata>()
                            ?.Type == typeof(NeoHub.Components.Pages.KeypadCard))
                        {
                            context.Response.Headers.Remove("X-Frame-Options");
                            context.Response.Headers.Append("Content-Security-Policy",
                                "frame-ancestors " + string.Join(" ", keypadOrigins));
                        }
                        return Task.CompletedTask;
                    });
                }
                await next();
            });
            app.UseHttpsRedirection();
            app.UseStaticFiles();
            app.UseAntiforgery();

            app.Map("/api/ws", async context =>
            {
                var handler = context.RequestServices.GetRequiredService<PanelWebSocketHandler>();
                await handler.HandleConnectionAsync(context);
            });

            app.MapRazorComponents<App>()
                .AddInteractiveServerRenderMode();

            app.Run();
        }
    }
}
