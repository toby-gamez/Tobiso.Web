#addin nuget:?package=FluentFTP&version=34.0.0
#addin nuget:?package=Newtonsoft.Json&version=13.0.1

using FluentFTP;
using Newtonsoft.Json;
using System.Net;
using System.Text;
using System.IO;

public class Config
{
    public string FtpHost { get; set; }
    public string FtpUsername { get; set; }
    public string FtpPassword { get; set; }
    public string FtpRemoteDirectory { get; set; }
    public string CleanDirectory { get; set; }
    public string OfflineFilePath { get; set; }
    public string PublishDirectory { get; set; }
    public string PublishProfilePath { get; set; }
    public string ProjectPath { get; set; }
    // "Explicit" (FTPS via AUTH TLS, default), "Implicit" (FTPS on port 990) or "None" (plain FTP:
    // credentials and the deployed binaries travel unencrypted - only for hosts without TLS support).
    public string FtpEncryption { get; set; } = "Explicit";
    // Uploaded content (images, videos, documents...) lives in the app's wwwroot on the server and is
    // wiped by CleanRemote, so it is downloaded before the deploy and uploaded back afterwards.
    // Remote folder holding the data folders; defaults to <FtpRemoteDirectory>/wwwroot.
    public string DataRemoteDirectory { get; set; }
    // Folders under DataRemoteDirectory to back up and restore.
    public string[] DataFolders { get; set; } = new[] { "images", "videos", "documents", "files" };
    // Local folder for backups; each deploy gets its own timestamped subfolder, kept after the deploy.
    public string DataBackupDirectory { get; set; } = "./data-backup";
}

// Every FTP connection goes through here so none of them can silently fall back to plain FTP.
FtpClient CreateFtpClient(Config config)
{
    var client = new FtpClient(config.FtpHost, new NetworkCredential(config.FtpUsername, config.FtpPassword));
    var mode = (config.FtpEncryption ?? "Explicit").Trim();
    if (mode.Equals("None", StringComparison.OrdinalIgnoreCase))
    {
        Warning("FTP encryption is disabled (ftpEncryption=None): credentials and binaries are sent in clear text.");
        client.EncryptionMode = FtpEncryptionMode.None;
    }
    else
    {
        client.EncryptionMode = mode.Equals("Implicit", StringComparison.OrdinalIgnoreCase)
            ? FtpEncryptionMode.Implicit : FtpEncryptionMode.Explicit;
        client.DataConnectionEncryption = true;
        // Accept only certificates the OS trusts for this host name.
        client.ValidateCertificate += (c, e) => e.Accept = e.PolicyErrors == System.Net.Security.SslPolicyErrors.None;
    }
    return client;
}

var configFilePath = "./build-ftp-files.json";
var configJson = System.IO.File.ReadAllText(configFilePath);
var config = JsonConvert.DeserializeObject<Config>(configJson);

// Use Cake's MakeAbsolute to resolve the project path from the build directory to the project directory
// Use the path from the JSON config so the script isn't tied to a single hardcoded project
config.ProjectPath = MakeAbsolute(File(config.ProjectPath)).FullPath;

var dataRemoteDirectory = (string.IsNullOrWhiteSpace(config.DataRemoteDirectory)
    ? config.FtpRemoteDirectory.TrimEnd('/') + "/wwwroot"
    : config.DataRemoteDirectory).TrimEnd('/');
var dataBackupPath = MakeAbsolute(Directory(config.DataBackupDirectory))
    .Combine(DateTime.Now.ToString("yyyyMMdd-HHmmss")).FullPath;

Task("Clean")
    .Does(() =>
    {
        CleanDirectory(config.CleanDirectory);
    });

Task("AddOfflineFile")
    .IsDependentOn("Clean")
    .Does(() =>
    {
        var offlineContent = @"<!DOCTYPE html>
<html>
<head>
    <title>Application Offline</title>
</head>
<body>
    <h1>The application is offline for maintenance.</h1>
</body>
</html>";
        var directoryPath = System.IO.Path.GetDirectoryName(config.OfflineFilePath);
        EnsureDirectoryExists(directoryPath);
        System.IO.File.WriteAllText(config.OfflineFilePath, offlineContent);
        Information($"Created offline file at {config.OfflineFilePath}");
    });

Task("Build")
    .IsDependentOn("AddOfflineFile")
    .Does(() =>
    {
        StartProcess("dotnet", new ProcessSettings 
        {
            Arguments = $"build {config.ProjectPath} --configuration Release"
        });
    });

Task("Publish")
    .IsDependentOn("Build")
    .Does(() =>
    {
        StartProcess("dotnet", new ProcessSettings 
        {
            Arguments = $"publish {config.ProjectPath} --configuration Release -o {config.PublishDirectory} --no-build"
        });
    });

Task("BackupData")
    .IsDependentOn("Publish")
    .Does(async () =>
    {
        if (string.IsNullOrEmpty(config.FtpPassword))
        {
            throw new ArgumentException("FTP password must be provided in the config file.");
        }

        using var client = CreateFtpClient(config);
        await client.ConnectAsync();
        LogInformation($"Backing up data from {dataRemoteDirectory} to {dataBackupPath}");

        int downloaded = 0;
        var failed = new List<string>();
        foreach (var folder in config.DataFolders)
        {
            var remoteFolder = dataRemoteDirectory + "/" + folder;
            if (!await client.DirectoryExistsAsync(remoteFolder))
            {
                LogInformation($"Remote folder {remoteFolder} does not exist, skipping.");
                continue;
            }

            var remoteFiles = (await client.GetListingAsync(remoteFolder, FtpListOption.Recursive))
                .Where(i => i.Type == FtpFileSystemObjectType.File)
                .ToList();
            LogInformation($"{remoteFolder}: {remoteFiles.Count} files");

            foreach (var item in remoteFiles)
            {
                var relative = item.FullName.Substring(dataRemoteDirectory.Length).TrimStart('/');
                var localPath = System.IO.Path.Combine(dataBackupPath, relative.Replace('/', System.IO.Path.DirectorySeparatorChar));
                try
                {
                    var status = await client.DownloadFileAsync(localPath, item.FullName, FtpLocalExists.Overwrite, FtpVerify.Retry);
                    if (status == FtpStatus.Failed) throw new Exception("download returned Failed");
                    downloaded++;
                }
                catch (Exception ex)
                {
                    failed.Add(item.FullName);
                    LogError($"Failed to download {item.FullName}: {ex.Message}");
                }
            }
        }

        // Nothing has been deleted yet: abort before CleanRemote rather than lose data.
        if (failed.Count > 0)
        {
            throw new Exception($"Data backup incomplete ({failed.Count} files failed), deploy aborted before cleaning the server.");
        }
        LogInformation($"Data backup done: {downloaded} files in {dataBackupPath}");
    });

Task("CleanRemote")
    .IsDependentOn("BackupData")
    .Does(async () =>
    {
        if (string.IsNullOrEmpty(config.FtpPassword))
        {
            throw new ArgumentException("FTP password must be provided in the config file.");
        }

        using var client = CreateFtpClient(config);
        await client.ConnectAsync();
        LogInformation($"Connected to FTP server {config.FtpHost}");

        if (!config.FtpRemoteDirectory.EndsWith("wwwroot") && !config.FtpRemoteDirectory.Contains("site"))
        {
            throw new InvalidOperationException("Remote directory path seems unsafe to clean. Please double-check.");
        }

        LogInformation($"Cleaning remote directory: {config.FtpRemoteDirectory}");

        var remoteItems = await client.GetListingAsync(config.FtpRemoteDirectory, FluentFTP.FtpListOption.Recursive);

        foreach (var item in remoteItems.OrderByDescending(i => i.FullName))
        {
            try
            {
                if (item.Type.ToString().ToLowerInvariant().Contains("file"))
                {
                    await client.DeleteFileAsync(item.FullName);
                    LogInformation($"Deleted file: {item.FullName}");
                }
                else if (item.Type.ToString().ToLowerInvariant().Contains("dir"))
                {
                    await client.DeleteDirectoryAsync(item.FullName);
                    LogInformation($"Deleted directory: {item.FullName}");
                }
            }
            catch (Exception ex)
            {
                LogError($"Failed to delete {item.FullName}: {ex.Message}");
            }
        }

        LogInformation("Remote directory cleaned.");
    });

Task("UploadToFTP")
    .IsDependentOn("CleanRemote")
    .Does(async () =>
    {
        if (string.IsNullOrEmpty(config.FtpPassword))
        {
            throw new ArgumentException("FTP password must be provided in the config file.");
        }

        if (!System.IO.File.Exists(config.OfflineFilePath))
        {
            throw new FileNotFoundException("Offline file not found", config.OfflineFilePath);
        }

        try
        {
            using var client = CreateFtpClient(config);
            await client.ConnectAsync();
            LogInformation($"Connecting to FTP server {config.FtpHost}");
            
            var remoteOfflineFilePath = config.FtpRemoteDirectory + "/app_offline.htm";
            LogInformation($"Uploading {config.OfflineFilePath} to {remoteOfflineFilePath}");
            var uploadResult = await client.UploadFileAsync(config.OfflineFilePath, remoteOfflineFilePath);
            
            if (uploadResult == FtpStatus.Success)
            {
                LogInformation($"Successfully uploaded {config.OfflineFilePath} to {remoteOfflineFilePath}");
            }
            else
            {
                throw new Exception($"Failed to upload {config.OfflineFilePath} to {remoteOfflineFilePath}");
            }

            var files = System.IO.Directory.GetFiles(config.PublishDirectory, "*.*", System.IO.SearchOption.AllDirectories)
                .Where(f => !f.Contains("DataProtection-Keys"))
                .ToArray();
            int totalFiles = files.Length;
            int filesLeft = totalFiles;
            LogInformation($"Total files to upload: {totalFiles}");

            foreach (var file in files)
            {
                var remotePath = config.FtpRemoteDirectory + file.Replace(config.PublishDirectory, "").Replace("\\", "/");
                var remoteDirectory = System.IO.Path.GetDirectoryName(remotePath).Replace("\\", "/");
                await client.CreateDirectoryAsync(remoteDirectory);

                if (await client.FileExistsAsync(remotePath))
                {
                    await client.DeleteFileAsync(remotePath);
                }

                try
                {
                    uploadResult = await client.UploadFileAsync(file, remotePath);

                    if (uploadResult == FtpStatus.Success)
                    {
                        LogInformation($"Successfully uploaded {file} to {remotePath}");
                    }
                    else
                    {
                        throw new Exception($"Failed to upload {file} to {remotePath}");
                    }
                }
                catch (Exception ex)
                {
                    LogError($"Error uploading file {file} to {remotePath}: {ex.Message}");
                    if (ex.InnerException != null)
                    {
                        LogError($"Inner Exception: {ex.InnerException.Message}");
                    }
                }

                filesLeft--;
                UpdateProgressBar(totalFiles, totalFiles - filesLeft);
            }
        }
        catch (Exception ex)
        {
            LogError($"Error while uploading the file to the server: {ex.Message}");
            if (ex.InnerException != null)
            {
                LogError($"Inner Exception: {ex.InnerException.Message}");
            }
            throw;
        }
    });

Task("RestoreData")
    .IsDependentOn("UploadToFTP")
    .Does(async () =>
    {
        if (!System.IO.Directory.Exists(dataBackupPath))
        {
            LogInformation("No data backup to restore.");
            return;
        }

        using var client = CreateFtpClient(config);
        await client.ConnectAsync();

        var files = System.IO.Directory.GetFiles(dataBackupPath, "*", System.IO.SearchOption.AllDirectories);
        LogInformation($"Restoring {files.Length} data files from {dataBackupPath} to {dataRemoteDirectory}");

        var failed = new List<string>();
        int done = 0;
        foreach (var file in files)
        {
            var relative = System.IO.Path.GetRelativePath(dataBackupPath, file).Replace('\\', '/');
            var remotePath = dataRemoteDirectory + "/" + relative;
            try
            {
                var status = await client.UploadFileAsync(file, remotePath, FtpRemoteExists.Overwrite, true, FtpVerify.Retry);
                if (status == FtpStatus.Failed) throw new Exception("upload returned Failed");
            }
            catch (Exception ex)
            {
                failed.Add(file);
                LogError($"Failed to restore {file} to {remotePath}: {ex.Message}");
            }
            done++;
            UpdateProgressBar(files.Length, done);
        }

        // Keep the site offline if data is missing; the backup stays on disk for a manual re-upload.
        if (failed.Count > 0)
        {
            throw new Exception($"{failed.Count} data files were not restored. Backup kept in {dataBackupPath}; app_offline.htm left in place.");
        }
        LogInformation($"Data restored: {files.Length} files. Backup kept in {dataBackupPath}");
    });

Task("BringOnline")
    .IsDependentOn("RestoreData")
    .Does(async () =>
    {
        using var client = CreateFtpClient(config);
        await client.ConnectAsync();
        var remoteOfflineFilePath = config.FtpRemoteDirectory + "/app_offline.htm";
        LogInformation($"Deleting {remoteOfflineFilePath} from FTP server");
        await client.DeleteFileAsync(remoteOfflineFilePath);
        LogInformation($"Successfully deleted {remoteOfflineFilePath} from FTP server");
    });

Task("RemoveOfflineFile")
    .IsDependentOn("BringOnline")
    .Does(() =>
    {
        if (System.IO.File.Exists(config.OfflineFilePath))
        {
            DeleteFile(config.OfflineFilePath);
            Information($"Deleted offline file at {config.OfflineFilePath}");
        }
        else
        {
            Warning($"Offline file {config.OfflineFilePath} does not exist.");
        }
    });

Task("Default")
    .IsDependentOn("RemoveOfflineFile");

RunTarget("Default");

void UpdateProgressBar(int total, int current)
{
    int progressBarWidth = 50;
    int progress = (int)((double)current / total * progressBarWidth);
    string progressBar = "[" + new string('#', progress) + new string(' ', progressBarWidth - progress) + $"] {current}/{total}";
    ClearConsoleLine();
    Console.Write(progressBar);
    Console.SetCursorPosition(0, Console.CursorTop);
}

void ClearConsoleLine()
{
    Console.SetCursorPosition(0, Console.CursorTop);
    Console.Write(new string(' ', Console.WindowWidth));
    Console.SetCursorPosition(0, Console.CursorTop);
}

void LogInformation(string message)
{
    ClearConsoleLine();
    Console.WriteLine(message);
    UpdateProgressBar(1, 0);
}

void LogError(string message)
{
    ClearConsoleLine();
    Console.WriteLine(message);
    UpdateProgressBar(1, 0);
}