using System.Diagnostics;
using System.Reflection;
using System.Runtime.Loader;
using Dealoware.Domain.Photos;
using Dealoware.Infrastructure.Photos;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

[assembly: HostingStartup(typeof(Dealoware.PhotoProof.ProofStartup))]

/// <summary>
/// .NET runs this before the engine's own first line when DOTNET_STARTUP_HOOKS names this file. It
/// only makes the assembly findable by its name, since the image does not list it.
/// </summary>
internal static class StartupHook
{
    public static void Initialize()
    {
        var self = Assembly.GetExecutingAssembly();
        AssemblyLoadContext.Default.Resolving += (_, name) => name.Name == self.GetName().Name ? self : null;
    }
}

namespace Dealoware.PhotoProof
{
    /// <summary>Puts <c>/photo-proof</c> before the engine's own routes, in the running engine of the built image.</summary>
    public sealed class ProofStartup : IHostingStartup, IStartupFilter
    {
        private const string Files = "/files";

        public void Configure(IWebHostBuilder builder)
            => builder.ConfigureServices(services => services.AddSingleton<IStartupFilter>(this));

        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (context, following) =>
            {
                if (context.Request.Path.StartsWithSegments("/photo-proof", out var rest))
                    await AnswerAsync(context, rest.Value!.Trim('/').Split('/'));
                else
                    await following(context);
            });
            next(app);
        };

        private static async Task AnswerAsync(HttpContext context, string[] asked)
        {
            var services = context.RequestServices;
            byte[] file = [0xFF, 0xD8, 0xFF, 0xE0];
            IPhotoReencoder reencoder;
            switch (asked)
            {
                case ["file", var name]:
                    // The engine's own, as it is registered.
                    file = await File.ReadAllBytesAsync(Path.Combine(Files, Path.GetFileName(name)));
                    reencoder = services.GetRequiredService<IPhotoReencoder>();
                    break;
                case ["crash"]:
                    reencoder = Instead(["/bin/sh", "-c", "kill -SEGV $$"], PhotoProcess.TimeLimit);
                    break;
                case ["never-ends"]:
                    reencoder = Instead(["/bin/sleep", "1000"], TimeSpan.FromSeconds(5));
                    break;
                case ["fills-the-memory"]:
                    // Keeps its whole input until a line ends, and none ever does.
                    reencoder = Instead(["/usr/bin/tail", "/dev/zero"], PhotoProcess.TimeLimit);
                    break;
                default:
                    context.Response.StatusCode = 404;
                    return;
            }

            var clock = Stopwatch.StartNew();
            var photo = await reencoder.ReencodeAsync(file, context.RequestAborted);
            await context.Response.WriteAsJsonAsync(new
            {
                refused = photo.Refused,
                largeWidth = photo.Large?.Width,
                largeHeight = photo.Large?.Height,
                largeBytes = photo.Large?.Jpeg.Length,
                smallBytes = photo.Small?.Jpeg.Length,
                milliseconds = clock.ElapsedMilliseconds
            });

            // The engine's own way to start and to watch its decoder, with another program in its place.
            PhotoProcess Instead(string[] command, TimeSpan timeLimit) => new(
                new PhotoProcessCommand(command[0], command[1..]),
                services.GetRequiredService<ILogger<PhotoProcess>>(),
                timeLimit);
        }
    }
}
