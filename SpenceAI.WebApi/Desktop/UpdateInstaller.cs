using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;

namespace SpenceAI.WebApi.Desktop;

public sealed record UpdateStatus(string State, string? Version = null, int? Percent = null, string? Message = null, string? Error = null);

/// <summary>
/// Downloads, SHA-256 verifies, extracts, and swaps the desktop app in place using a tiny detached helper script
/// so the running executable can be replaced safely after exiting. User data lives outside the app folder and
/// <c>appsettings.Local.json</c> inside the app folder is always preserved.
/// </summary>
public sealed class UpdateInstaller(
    IHttpClientFactory httpFactory,
    IHostApplicationLifetime lifetime,
    IConfiguration config,
    ILogger<UpdateInstaller> logger)
{
    public const string StateIdle = "idle";
    public const string StateDownloading = "downloading";
    public const string StateVerifying = "verifying";
    public const string StateExtracting = "extracting";
    public const string StateRestarting = "restarting";
    public const string StateFailed = "failed";

    readonly object gate = new();
    UpdateStatus status = new(StateIdle);

    public UpdateStatus Status
    {
        get
        {
            lock (gate) return status;
        }
    }

    public bool IsRunning => Status.State is StateDownloading or StateVerifying or StateExtracting or StateRestarting;

    /// <summary>Starts the update in the background. Returns an error message if it can't start, or null on success.</summary>
    public string? TryStart(UpdateInfo update)
    {
        var repo = config["Desktop:UpdateRepo"] ?? "bilal-py/spence-ai";
        if (string.IsNullOrEmpty(update.AssetName))
            return "No automatic installer is available for this computer. Use Download manually instead.";
        if (string.IsNullOrEmpty(update.ChecksumsUrl))
            return "This release is missing SHA256SUMS.txt, so Spence won't auto-install it. Use Download manually instead.";
        if (!IsAllowedDownloadUrl(update.Url, repo) || !IsAllowedDownloadUrl(update.ChecksumsUrl, repo))
            return "The update download URL isn't from the expected GitHub repository.";

        var appDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (!IsDirectoryWritable(appDir))
            return "Spence can't write to its own folder (check permissions). Use Download manually instead.";

        lock (gate)
        {
            if (status.State is StateDownloading or StateVerifying or StateExtracting or StateRestarting)
                return null; // Already running.
            status = new UpdateStatus(StateDownloading, update.Version, 0, $"Downloading Spence {update.Version}…");
        }

        _ = Task.Run(() => RunAsync(update, appDir, lifetime.ApplicationStopping));
        return null;
    }

    async Task RunAsync(UpdateInfo update, string appDir, CancellationToken ct)
    {
        var workDir = Path.Combine(Path.GetTempPath(), $"spence-update-{Environment.ProcessId}-{Guid.NewGuid():N}");
        var handoffToScript = false;

        try
        {
            Directory.CreateDirectory(workDir);
            var archivePath = Path.Combine(workDir, update.AssetName!);
            var extractDir = Path.Combine(workDir, "extracted");
            var backupDir = Path.Combine(workDir, "backup");

            using var http = httpFactory.CreateClient();
            http.Timeout = TimeSpan.FromMinutes(10);
            http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Spence-Desktop", DesktopHost.Version));

            // 1. Download SHA256SUMS.txt first so we fail fast if the release is incomplete.
            var sumsText = await http.GetStringAsync(update.ChecksumsUrl!, ct);
            var expectedHash = ParseChecksum(sumsText, update.AssetName!);
            if (expectedHash is null)
                throw new InvalidOperationException($"SHA256SUMS.txt doesn't contain a checksum for {update.AssetName}.");

            // 2. Download the archive with progress updates.
            await DownloadFileAsync(http, update.Url, archivePath, update.Version, ct);

            // 3. Verify SHA-256 checksum before touching anything else.
            SetStatus(new UpdateStatus(StateVerifying, update.Version, 100, "Verifying checksum…"));
            if (!await VerifySha256Async(archivePath, expectedHash, ct))
                throw new InvalidOperationException("The downloaded update failed its SHA-256 checksum check.");

            // 4. Extract into staging directory.
            SetStatus(new UpdateStatus(StateExtracting, update.Version, 100, "Extracting update…"));
            Directory.CreateDirectory(extractDir);
            await ExtractArchiveAsync(archivePath, extractDir, ct);

            var sourceDir = FindExtractedAppDir(extractDir);
            var exeName = OperatingSystem.IsWindows() ? "Spence.exe" : "Spence";
            var exePath = Path.Combine(appDir, exeName);
            if (!File.Exists(Path.Combine(sourceDir, exeName)))
                throw new InvalidOperationException($"The downloaded archive didn't contain {exeName}.");

            // 5. Write and launch the detached swap script, then exit so files unlock.
            var scriptPath = WriteSwapScript(workDir, Environment.ProcessId, sourceDir, appDir, backupDir, exePath);
            SetStatus(new UpdateStatus(StateRestarting, update.Version, 100, $"Restarting Spence {update.Version}…"));

            LaunchSwapScript(scriptPath);
            handoffToScript = true;

            // Give the browser poll a brief moment to see "restarting".
            await Task.Delay(TimeSpan.FromMilliseconds(700), CancellationToken.None);
            logger.LogInformation("Handed off update to {Script}; exiting for restart", scriptPath);
            lifetime.StopApplication();
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogError(ex, "In-app update to {Version} failed", update.Version);
            SetStatus(new UpdateStatus(StateFailed, update.Version, null, null, $"Update failed: {ex.Message}"));
        }
        finally
        {
            if (!handoffToScript)
            {
                TryDeleteDirectory(workDir);
            }
        }
    }

    async Task DownloadFileAsync(HttpClient http, string url, string destinationPath, string version, CancellationToken ct)
    {
        using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();

        var totalBytes = response.Content.Headers.ContentLength;
        await using var input = await response.Content.ReadAsStreamAsync(ct);
        await using var output = File.Create(destinationPath);

        var buffer = new byte[81920];
        long read = 0;
        var lastPercent = -1;
        int count;
        while ((count = await input.ReadAsync(buffer, ct)) > 0)
        {
            await output.WriteAsync(buffer.AsMemory(0, count), ct);
            read += count;
            if (totalBytes is > 0)
            {
                var pct = (int)Math.Clamp(read * 100 / totalBytes.Value, 0, 100);
                if (pct != lastPercent)
                {
                    lastPercent = pct;
                    SetStatus(new UpdateStatus(StateDownloading, version, pct, $"Downloading Spence {version}… {pct}%"));
                }
            }
        }
    }

    static async Task ExtractArchiveAsync(string archivePath, string extractDir, CancellationToken ct)
    {
        if (archivePath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            await Task.Run(() => ZipFile.ExtractToDirectory(archivePath, extractDir, overwriteFiles: true), ct);
            return;
        }

        if (archivePath.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase))
        {
            using var proc = Process.Start(new ProcessStartInfo("tar")
            {
                ArgumentList = { "-xzf", archivePath, "-C", extractDir },
                RedirectStandardError = true,
                UseShellExecute = false,
            }) ?? throw new InvalidOperationException("Couldn't start tar to extract the update.");

            var err = await proc.StandardError.ReadToEndAsync(ct);
            await proc.WaitForExitAsync(ct);
            if (proc.ExitCode != 0)
                throw new InvalidOperationException($"tar failed to extract the update: {err.Trim()}");
            return;
        }

        throw new InvalidOperationException($"Unsupported update archive format: {Path.GetFileName(archivePath)}");
    }

    static string FindExtractedAppDir(string extractDir)
    {
        var nested = Path.Combine(extractDir, "Spence");
        return Directory.Exists(nested) ? nested : extractDir;
    }

    static string WriteSwapScript(string workDir, int pid, string sourceDir, string appDir, string backupDir, string exePath)
    {
        if (OperatingSystem.IsWindows())
        {
            var path = Path.Combine(workDir, "update.ps1");
            File.WriteAllText(path, BuildWindowsScript(pid, sourceDir, appDir, backupDir, exePath, workDir), Encoding.UTF8);
            return path;
        }

        var shPath = Path.Combine(workDir, "update.sh");
        File.WriteAllText(shPath, BuildPosixScript(pid, sourceDir, appDir, backupDir, exePath, workDir), new UTF8Encoding(false));
        return shPath;
    }

    static void LaunchSwapScript(string scriptPath)
    {
        if (OperatingSystem.IsWindows())
        {
            Process.Start(new ProcessStartInfo("powershell.exe")
            {
                ArgumentList = { "-NoProfile", "-NonInteractive", "-WindowStyle", "Hidden", "-ExecutionPolicy", "Bypass", "-File", scriptPath },
                UseShellExecute = false,
                CreateNoWindow = true,
            });
            return;
        }

        Process.Start(new ProcessStartInfo("/bin/sh")
        {
            ArgumentList = { scriptPath },
            UseShellExecute = false,
        });
    }

    void SetStatus(UpdateStatus next)
    {
        lock (gate) status = next;
    }

    static bool IsDirectoryWritable(string dir)
    {
        try
        {
            var probe = Path.Combine(dir, $".spence-write-test-{Guid.NewGuid():N}");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            return true;
        }
        catch
        {
            return false;
        }
    }

    static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        }
        catch
        {
        }
    }

    // ---------- Pure helpers (easy to reason about and verify) ----------

    public static bool IsAllowedDownloadUrl(string? url, string repo)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return false;
        if (!string.Equals(uri.Scheme, "https", StringComparison.OrdinalIgnoreCase))
            return false;
        if (!string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase))
            return false;
        return uri.AbsolutePath.StartsWith($"/{repo}/releases/download/", StringComparison.OrdinalIgnoreCase);
    }

    public static string? ParseChecksum(string checksumsText, string assetName)
    {
        foreach (var raw in checksumsText.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = raw.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2) continue;
            var file = Path.GetFileName(parts[^1].TrimStart('*'));
            if (string.Equals(file, assetName, StringComparison.OrdinalIgnoreCase) && parts[0].Length == 64)
                return parts[0].ToLowerInvariant();
        }

        return null;
    }

    public static async Task<bool> VerifySha256Async(string filePath, string expectedHex, CancellationToken ct)
    {
        await using var stream = File.OpenRead(filePath);
        var actual = Convert.ToHexString(await SHA256.HashDataAsync(stream, ct));
        return string.Equals(actual, expectedHex, StringComparison.OrdinalIgnoreCase);
    }

    public static string BuildWindowsScript(int pid, string sourceDir, string appDir, string backupDir, string exePath, string workDir)
    {
        static string Q(string s) => "'" + s.Replace("'", "''") + "'";
        return $$"""
            $ErrorActionPreference = 'Stop'
            $pidToWait = {{pid}}
            $src = {{Q(sourceDir)}}
            $dst = {{Q(appDir)}}
            $bak = {{Q(backupDir)}}
            $exe = {{Q(exePath)}}
            $work = {{Q(workDir)}}

            try { Wait-Process -Id $pidToWait -Timeout 30 -ErrorAction SilentlyContinue } catch {}
            Start-Sleep -Milliseconds 400

            try {
              New-Item -ItemType Directory -Force -Path $bak | Out-Null
              Get-ChildItem -LiteralPath $dst -Force | Where-Object { $_.Name -ne 'appsettings.Local.json' } | ForEach-Object {
                Copy-Item -LiteralPath $_.FullName -Destination (Join-Path $bak $_.Name) -Recurse -Force
              }

              Get-ChildItem -LiteralPath $src -Force | Where-Object { $_.Name -ne 'appsettings.Local.json' } | ForEach-Object {
                $target = Join-Path $dst $_.Name
                if (Test-Path -LiteralPath $target) { Remove-Item -LiteralPath $target -Recurse -Force }
                Copy-Item -LiteralPath $_.FullName -Destination $target -Recurse -Force
              }
            } catch {
              try {
                if (Test-Path -LiteralPath $bak) {
                  Get-ChildItem -LiteralPath $bak -Force | ForEach-Object {
                    $target = Join-Path $dst $_.Name
                    if (Test-Path -LiteralPath $target) { Remove-Item -LiteralPath $target -Recurse -Force }
                    Copy-Item -LiteralPath $_.FullName -Destination $target -Recurse -Force
                  }
                }
              } catch {}
            }

            Start-Process -FilePath $exe -WorkingDirectory $dst
            Start-Sleep -Seconds 2
            Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
            """;
    }

    public static string BuildPosixScript(int pid, string sourceDir, string appDir, string backupDir, string exePath, string workDir)
    {
        static string Q(string s) => "'" + s.Replace("'", "'\"'\"'") + "'";
        return $$"""
            #!/bin/sh
            PID_TO_WAIT={{pid}}
            SRC={{Q(sourceDir)}}
            DST={{Q(appDir)}}
            BAK={{Q(backupDir)}}
            EXE={{Q(exePath)}}
            WORK={{Q(workDir)}}

            i=0
            while kill -0 "$PID_TO_WAIT" 2>/dev/null && [ $i -lt 150 ]; do
              sleep 0.2
              i=$((i + 1))
            done
            sleep 0.4

            mkdir -p "$BAK"
            cp -a "$DST"/. "$BAK"/ 2>/dev/null || true

            LOCAL_TMP=""
            if [ -f "$DST/appsettings.Local.json" ]; then
              LOCAL_TMP="$WORK/appsettings.Local.json.keep"
              cp -a "$DST/appsettings.Local.json" "$LOCAL_TMP"
            fi

            if cp -af "$SRC"/. "$DST"/; then
              if [ -n "$LOCAL_TMP" ]; then
                cp -af "$LOCAL_TMP" "$DST/appsettings.Local.json"
              fi
              chmod +x "$EXE" 2>/dev/null || true
            else
              cp -af "$BAK"/. "$DST"/ 2>/dev/null || true
            fi

            nohup "$EXE" >/dev/null 2>&1 &
            sleep 2
            rm -rf "$WORK"
            """;
    }
}
