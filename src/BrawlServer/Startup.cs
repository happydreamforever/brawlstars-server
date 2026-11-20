using System;
using System.IO;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using BrawlServer.Chat;
using BrawlServer.Persistence;
using BrawlServer.Promo;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;

namespace BrawlServer
{
    public sealed class Startup
    {
        public Startup(IConfiguration configuration)
        {
            Configuration = configuration;
        }

        public IConfiguration Configuration { get; }

        public void ConfigureServices(IServiceCollection services)
        {
            string dataDir = Program.ResolvePath(Configuration["DataDir"], "data");

            services.AddSingleton(new JsonStore(dataDir));
            services.AddSingleton(new ChatOptions
            {
                HistorySize = Configuration.GetValue("Chat:HistorySize", 100),
                HistoryOnJoin = Configuration.GetValue("Chat:HistoryOnJoin", 50),
                MaxMessageLength = Configuration.GetValue("Chat:MaxMessageLength", 500),
                RateLimitMessages = Configuration.GetValue("Chat:RateLimitMessages", 5),
                RateLimitWindowSeconds = Configuration.GetValue("Chat:RateLimitWindowSeconds", 10),
            });
            services.AddSingleton<ChatHub>();
            services.AddSingleton(new PromoOptions { GameKey = Configuration["GameKey"] ?? "2090-d117-e482-7924" });
            services.AddSingleton<PromoService>();
        }

        public void Configure(IApplicationBuilder app, IWebHostEnvironment env, ILoggerFactory loggerFactory)
        {
            var chatHub = app.ApplicationServices.GetRequiredService<ChatHub>();
            var promo = app.ApplicationServices.GetRequiredService<PromoService>();
            var adminKey = Configuration["AdminKey"] ?? "local-dev-admin-key";
            var logger = loggerFactory.CreateLogger<Startup>();

            app.UseWebSockets(new WebSocketOptions
            {
                KeepAliveInterval = TimeSpan.FromSeconds(20),
                ReceiveBufferSize = 32 * 1024,
            });

            // Root path multiplexes: WebSocket upgrade with ?chat=1 -> chat hub,
            // anything else -> static client hosting (index.html for "/").
            app.Use(async (context, next) =>
            {
                if (context.Request.Path == "/" &&
                    context.Request.Query.ContainsKey("chat") &&
                    context.WebSockets.IsWebSocketRequest)
                {
                    await chatHub.AcceptAsync(context);
                    return;
                }
                await next();
            });

            // Static hosting of the Unity WebGL client build.
            string wwwroot = Program.ResolvePath(Configuration["Wwwroot"], "wwwroot");
            if (Directory.Exists(wwwroot))
            {
                var provider = new FileExtensionContentTypeProvider();
                provider.Mappings[".data"] = "application/octet-stream";
                provider.Mappings[".wasm"] = "application/wasm";
                provider.Mappings[".br"] = "application/octet-stream";
                provider.Mappings[".gz"] = "application/octet-stream";
                provider.Mappings[".unityweb"] = "application/octet-stream";
                provider.Mappings[".json"] = "application/json";
                provider.Mappings[".txt"] = "text/plain";

                var fileServerOptions = new FileServerOptions
                {
                    FileProvider = new PhysicalFileProvider(wwwroot),
                    RequestPath = "",
                    EnableDirectoryBrowsing = false,
                    EnableDefaultFiles = true,
                    StaticFileOptions = { ContentTypeProvider = provider, ServeUnknownFileTypes = true }
                };
                fileServerOptions.DefaultFilesOptions.DefaultFileNames = new[] { "index.html" };
                app.UseFileServer(fileServerOptions);
            }
            else
            {
                logger.LogWarning("Wwwroot '{Wwwroot}' does not exist; client hosting disabled.", wwwroot);
            }

            app.UseRouting();

            app.UseEndpoints(endpoints =>
            {
                endpoints.MapGet("/health", async context =>
                {
                    context.Response.ContentType = "application/json";
                    await context.Response.WriteAsync("{\"status\":\"ok\"}");
                });

                endpoints.MapGet("/admin/stats", async context =>
                {
                    if (!Authorized(context, adminKey)) { context.Response.StatusCode = 401; return; }
                    context.Response.ContentType = "application/json";
                    await context.Response.WriteAsync("{\"chat\":" + chatHub.StatsJson() + ",\"promo\":" + promo.StatsJson() + "}");
                });

                endpoints.MapGet("/admin/codes", async context =>
                {
                    if (!Authorized(context, adminKey)) { context.Response.StatusCode = 401; return; }
                    context.Response.ContentType = "application/json";
                    await context.Response.WriteAsync(promo.CodesJson());
                });

                endpoints.MapPost("/admin/codes", async context =>
                {
                    if (!Authorized(context, adminKey)) { context.Response.StatusCode = 401; return; }
                    string body;
                    using (var reader = new StreamReader(context.Request.Body, Encoding.UTF8))
                        body = await reader.ReadToEndAsync();
                    try
                    {
                        promo.AddOrUpdateCode(body);
                        context.Response.StatusCode = 200;
                        await context.Response.WriteAsync("{\"success\":true}");
                    }
                    catch (Exception e)
                    {
                        context.Response.StatusCode = 400;
                        context.Response.ContentType = "application/json";
                        await context.Response.WriteAsync("{\"success\":false,\"error\":\"" + JsonStore.Escape(e.Message) + "\"}");
                    }
                });

                // Promo redemption endpoint consumed by the recovered client
                // (PromoCodeManager -> POST {base}/promo/redeem-promo).
                endpoints.MapPost("/promo/redeem-promo", async context =>
                {
                    string body;
                    using (var reader = new StreamReader(context.Request.Body, Encoding.UTF8))
                        body = await reader.ReadToEndAsync();
                    var response = promo.Redeem(body);
                    context.Response.ContentType = "application/json";
                    context.Response.StatusCode = 200;
                    await context.Response.WriteAsync(response);
                    logger.LogInformation("Promo redeem: {Body} -> {Response}", body, response);
                });
            });
        }

        private static bool Authorized(HttpContext context, string adminKey)
        {
            string provided = context.Request.Headers["X-Admin-Key"];
            return !string.IsNullOrEmpty(provided) && string.Equals(provided, adminKey, StringComparison.Ordinal);
        }
    }
}
