using Dealoware.Domain.Photos;

namespace Dealoware.Infrastructure.Photos;

/// <summary>
/// T23 (task document 3.5, "The decoder runs apart"): the one-shot process that opens one uploaded
/// file, <c>dotnet Dealoware.Api.dll photo-decode</c>: the file on its input, <see cref="PhotoPipe"/>'s
/// answer on its output, nothing else. Only the engine starts it (<see cref="PhotoProcess"/>). It
/// reads no setting, opens no connection and does not start the web host.
/// </summary>
public static class PhotoDecodeCommand
{
    public const string CommandName = "photo-decode";

    /// <summary>The picture could not be made of this file.</summary>
    internal const int Failed = 1;

    /// <summary>The picture library does not load here, which is no fault of the file.</summary>
    internal const int NoLibrary = 3;

    public static bool IsPhotoDecodeArgs(string[] args)
        => args.Length > 0
           && string.Equals(args[0], CommandName, StringComparison.OrdinalIgnoreCase);

    public static int Run()
    {
        using var input = Console.OpenStandardInput();
        using var output = Console.OpenStandardOutput();
        return Run(input, output);
    }

    /// <summary>All on the thread that calls it, which the engine has given a low priority.</summary>
    internal static int Run(Stream input, Stream output)
    {
        try
        {
            var photo = ReadFile(input) is { } file
                ? PhotoPictures.Make(file)
                : ReencodedPhoto.Refuse(PhotoFileRefusals.TooLarge);
            PhotoPipe.Write(photo, output);
            output.Flush();
            return 0;
        }
        catch (Exception ex) when (ex is DllNotFoundException or TypeInitializationException or EntryPointNotFoundException or BadImageFormatException)
        {
            return NoLibrary;
        }
        catch (Exception)
        {
            return Failed;
        }
    }

    private static byte[]? ReadFile(Stream input)
    {
        using var file = new MemoryStream();
        var chunk = new byte[81_920];
        int read;
        while ((read = input.Read(chunk)) > 0)
        {
            if (file.Length + read > PhotoLimits.MaxUploadBytes)
                return null;
            file.Write(chunk, 0, read);
        }

        return file.ToArray();
    }
}
