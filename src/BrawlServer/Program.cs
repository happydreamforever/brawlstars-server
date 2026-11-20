using System.IO;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

namespace BrawlServer
{
    public static class Program
    {
        public static void Main(string[] args)
        {
            CreateHostBuilder(args).Build().Run();
        }

        public static IHostBuilder CreateHostBuilder(string[] args) =>
            Host.CreateDefaultBuilder(args)
                .ConfigureAppConfiguration((context, config) =>
                {
                    config.AddJsonFile("appsettings.json", optional: true, reloadOnChange: false);
                    config.AddEnvironmentVariables(prefix: "BRAWL_");
                    config.AddCommandLine(args);
                })
                .ConfigureWebHostDefaults(webBuilder =>
                {
                    webBuilder
                        .PreferHostingUrls(false)
                        .UseUrls("http://0.0.0.0:8187")
                        .UseStartup<Startup>();
                });

        internal static string ResolvePath(string configured, string fallback)
        {
            if (string.IsNullOrWhiteSpace(configured)) return Path.GetFullPath(fallback);
            return Path.IsPathRooted(configured) ? Path.GetFullPath(configured) : Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), configured));
        }
    }
}
