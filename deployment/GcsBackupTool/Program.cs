using Google.Apis.Auth.OAuth2;
using Google.Cloud.Storage.V1;

if (args.Length == 0 || args[0] is "-h" or "--help")
{
    PrintUsage();
    return 2;
}

string command = args[0].ToLowerInvariant();
Dictionary<string, string> options;
try
{
    options = ParseOptions(args.Skip(1).ToArray());
}
catch (ArgumentException ex)
{
    Console.Error.WriteLine($"ERROR: {ex.Message}");
    PrintUsage();
    return 2;
}

if (!options.TryGetValue("key-file", out string? keyFile) ||
    !options.TryGetValue("bucket", out string? bucketName) ||
    !options.TryGetValue("object", out string? objectName) ||
    !options.TryGetValue("file", out string? localFile))
{
    Console.Error.WriteLine("ERROR: Missing required arguments.");
    PrintUsage();
    return 2;
}

if (!File.Exists(keyFile))
{
    Console.Error.WriteLine($"ERROR: Service account key file not found: {keyFile}");
    return 1;
}

try
{
    GoogleCredential credential = await GoogleCredential.FromFileAsync(keyFile, CancellationToken.None);

    using StorageClient storage = await StorageClient.CreateAsync(credential);

    return command switch
    {
        "upload" => await UploadAsync(storage, bucketName, objectName, localFile),
        "download" => await DownloadAsync(storage, bucketName, objectName, localFile),
        _ => FailUsage($"Unknown command '{command}'. Expected 'upload' or 'download'.")
    };
}
catch (Exception ex)
{
    Console.Error.WriteLine($"ERROR: GCS {command} failed: {ex.Message}");
    Console.Error.WriteLine(ex.ToString());
    return 1;
}

static async Task<int> UploadAsync(
    StorageClient storage,
    string bucketName,
    string objectName,
    string localFile)
{
    var fileInfo = new FileInfo(localFile);
    if (!fileInfo.Exists || fileInfo.Length == 0)
    {
        Console.Error.WriteLine($"ERROR: Local backup file does not exist or is empty: {localFile}");
        return 1;
    }

    Console.WriteLine(
        $"Uploading '{localFile}' ({FormatMegabytes(fileInfo.Length)}) -> gs://{bucketName}/{objectName}...");

    await using FileStream sourceStream = File.OpenRead(localFile);
    var uploaded = await storage.UploadObjectAsync(
        bucket: bucketName,
        objectName: objectName,
        contentType: "application/octet-stream",
        source: sourceStream);

    Console.WriteLine(
        $"Uploaded gs://{bucketName}/{objectName} " +
        $"({uploaded.Size ?? (ulong)fileInfo.Length} bytes, generation={uploaded.Generation}, updated={uploaded.UpdatedDateTimeOffset:O})");
    return 0;
}

static async Task<int> DownloadAsync(
    StorageClient storage,
    string bucketName,
    string objectName,
    string localFile)
{
    string? directory = Path.GetDirectoryName(Path.GetFullPath(localFile));
    if (!string.IsNullOrEmpty(directory))
    {
        Directory.CreateDirectory(directory);
    }

    Google.Apis.Storage.v1.Data.Object metadata = await storage.GetObjectAsync(bucketName, objectName);
    Console.WriteLine(
        $"Downloading gs://{bucketName}/{objectName} " +
        $"({FormatMegabytes((long)(metadata.Size ?? 0))}, generation={metadata.Generation}, updated={metadata.UpdatedDateTimeOffset:O})...");

    string partPath = $"{localFile}.part";
    try
    {
        await using (FileStream destinationStream = new(
            partPath,
            FileMode.Create,
            FileAccess.Write,
            FileShare.None,
            bufferSize: 1024 * 1024,
            useAsync: true))
        {
            await storage.DownloadObjectAsync(bucketName, objectName, destinationStream);
            await destinationStream.FlushAsync();
        }

        var downloadedInfo = new FileInfo(partPath);
        if (!downloadedInfo.Exists || downloadedInfo.Length == 0)
        {
            throw new IOException("Downloaded file is empty.");
        }

        if (metadata.Size.HasValue && (ulong)downloadedInfo.Length != metadata.Size.Value)
        {
            throw new IOException(
                $"Downloaded size mismatch: expected {metadata.Size.Value} bytes, got {downloadedInfo.Length} bytes.");
        }

        File.Move(partPath, localFile, overwrite: true);
        Console.WriteLine(
            $"Downloaded gs://{bucketName}/{objectName} " +
            $"({downloadedInfo.Length} bytes, generation={metadata.Generation}, updated={metadata.UpdatedDateTimeOffset:O}) -> {localFile}");
        return 0;
    }
    catch
    {
        TryDelete(partPath);
        throw;
    }
}

static Dictionary<string, string> ParseOptions(string[] optionArgs)
{
    var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    for (int i = 0; i < optionArgs.Length; i++)
    {
        string arg = optionArgs[i];
        if (!arg.StartsWith("--", StringComparison.Ordinal))
        {
            throw new ArgumentException($"Unexpected argument '{arg}'.");
        }

        string key = arg[2..];
        if (i + 1 >= optionArgs.Length)
        {
            throw new ArgumentException($"Missing value for '--{key}'.");
        }

        result[key] = optionArgs[++i];
    }

    return result;
}

static int FailUsage(string message)
{
    Console.Error.WriteLine($"ERROR: {message}");
    PrintUsage();
    return 2;
}

static void PrintUsage()
{
    Console.Error.WriteLine(
        "Usage: GcsBackupTool <upload|download> --key-file <path> --bucket <name> --object <name> --file <path>");
}

static string FormatMegabytes(long bytes) => $"{bytes / (1024.0 * 1024.0):0.00} MB";

static void TryDelete(string path)
{
    try
    {
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }
    catch
    {
        // Best-effort cleanup of partial download.
    }
}
