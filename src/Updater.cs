using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Paperboy;

/// The update manifest the app polls: one small JSON file published with each release.
/// See update-manifest.sample.json and "Releasing an update" in the README.
public sealed class UpdateManifest
{
    [JsonPropertyName("version")] public string Version { get; set; } = "";
    [JsonPropertyName("notes")] public string? Notes { get; set; }
    /// Optional page with the full release notes.
    [JsonPropertyName("url")] public string? Url { get; set; }
    /// By architecture: "arm64", "x64", "x86".
    [JsonPropertyName("installers")] public System.Collections.Generic.Dictionary<string, UpdateInstaller>? Installers { get; set; }
}

public sealed class UpdateInstaller
{
    [JsonPropertyName("url")] public string Url { get; set; } = "";
    [JsonPropertyName("sha256")] public string Sha256 { get; set; } = "";
}

/// A newer version that has an installer for this machine.
public sealed record AvailableUpdate(Version Version, string DisplayVersion, string? Notes, Uri InstallerUrl, string Sha256);

/// Checks for, downloads and installs new versions of Paperboy.
/// The update source is one setting: the manifest URL (DefaultManifestUrl, or HKCU\Software\Paperboy\UpdateManifestUrl).
public sealed class Updater : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    void Changed([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    /// Where releases publish the manifest: next to the installers on the Paperboy page of tecnicl.com.
    public const string DefaultManifestUrl = "https://www.tecnicl.com/paperboy/downloads/paperboy-update.json";

    const string SettingsKey = @"Software\Paperboy";
    static readonly TimeSpan CheckEvery = TimeSpan.FromDays(1);

    /// The running version, from <Version> in Paperboy.csproj. Before Http, which puts it in the user agent.
    public static Version CurrentVersion { get; } = Normalize(Assembly.GetEntryAssembly()?.GetName().Version ?? new Version(0, 0));
    public static string CurrentDisplayVersion => Display(CurrentVersion);

    /// Separate from Net.Http: installers are tens of MB and can take longer than its 60 s timeout.
    static readonly HttpClient Http = CreateClient();

    static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd($"Paperboy/{CurrentDisplayVersion} (Windows)");
        return c;
    }

    /// The installers key for this PC: the OS architecture, not this process's.
    public static string Architecture => RuntimeInformation.OSArchitecture switch
    {
        System.Runtime.InteropServices.Architecture.Arm64 => "arm64",
        System.Runtime.InteropServices.Architecture.X86 => "x86",
        _ => "x64",
    };

    public string ManifestUrl
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(SettingsKey);
            return key?.GetValue("UpdateManifestUrl") is string s && s.Length > 0 ? s : DefaultManifestUrl;
        }
    }

    bool autoCheck;
    /// Check once a day in the background.
    public bool AutoCheck
    {
        get => autoCheck;
        set
        {
            if (autoCheck == value) return;
            autoCheck = value;
            using (var key = Registry.CurrentUser.CreateSubKey(SettingsKey))
                key.SetValue("AutoCheckUpdates", value ? 1 : 0, RegistryValueKind.DWord);
            Changed();
            if (value) MaybeAutoCheck();
        }
    }

    AvailableUpdate? available;
    public AvailableUpdate? Available { get => available; private set { available = value; Changed(); } }

    bool isChecking;
    public bool IsChecking { get => isChecking; private set { isChecking = value; Changed(); } }

    bool isInstalling;
    public bool IsInstalling { get => isInstalling; private set { isInstalling = value; Changed(); } }

    /// Download progress, 0–1, while installing.
    double progress;
    public double Progress { get => progress; private set { progress = value; Changed(); } }

    /// One line for the popup: the result of a check the user asked for, or an install error. Null hides it.
    string? status;
    public string? Status { get => status; private set { status = value; Changed(); } }

    /// Raised when a background check finds a version the user hasn't been told about yet.
    public event Action<AvailableUpdate>? Found;

    readonly Action quit;
    readonly DispatcherTimer timer;

    public Updater(Action quit)
    {
        this.quit = quit;
        using (var key = Registry.CurrentUser.OpenSubKey(SettingsKey))
            autoCheck = key?.GetValue("AutoCheckUpdates") is not int i || i != 0;

        // First look shortly after launch, so it doesn't compete with loading Bing; then hourly,
        // which only checks if a day has passed since the last one (the PC may sleep for days).
        timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
        timer.Tick += (_, _) =>
        {
            timer.Interval = TimeSpan.FromHours(1);
            MaybeAutoCheck();
        };
    }

    public void Start() => timer.Start();

    void MaybeAutoCheck()
    {
        if (!AutoCheck || IsChecking || IsInstalling) return;
        DateTime last;
        using (var key = Registry.CurrentUser.OpenSubKey(SettingsKey))
            if (!DateTime.TryParse(key?.GetValue("LastUpdateCheck") as string, null,
                                   System.Globalization.DateTimeStyles.RoundtripKind, out last))
                last = DateTime.MinValue;
        if (DateTime.UtcNow - last < CheckEvery) return;
        _ = CheckAsync(userInitiated: false);
    }

    /// Fetches the manifest and sets Available. A background check stays quiet about errors and "up to date".
    public async Task CheckAsync(bool userInitiated)
    {
        if (IsChecking || IsInstalling) return;
        IsChecking = true;
        if (userInitiated) Status = "Checking for updates…";
        try
        {
            var manifest = await FetchManifestAsync();
            using (var key = Registry.CurrentUser.CreateSubKey(SettingsKey))
                key.SetValue("LastUpdateCheck", DateTime.UtcNow.ToString("o"));

            var update = Evaluate(manifest);
            Available = update;
            if (update == null)
            {
                if (userInitiated) Status = $"Paperboy {CurrentDisplayVersion} is the latest version.";
                return;
            }
            Status = null;
            if (!userInitiated && Remembered("NotifiedUpdateVersion") != update.DisplayVersion)
            {
                Remember("NotifiedUpdateVersion", update.DisplayVersion);
                Found?.Invoke(update);
            }
        }
        catch (Exception e)
        {
            if (userInitiated) Status = $"Couldn't check for updates: {Describe(e)}";
        }
        finally
        {
            IsChecking = false;
        }
    }

    async Task<UpdateManifest> FetchManifestAsync()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, ManifestUrl);
        request.Headers.CacheControl = new System.Net.Http.Headers.CacheControlHeaderValue { NoCache = true };
        using var response = await Http.SendAsync(request);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"the update server returned {(int)response.StatusCode}");
        var json = await response.Content.ReadAsStringAsync();
        return JsonSerializer.Deserialize<UpdateManifest>(json) ?? throw new InvalidDataException("the update manifest is empty");
    }

    /// The manifest's version if it's newer than this one and has a usable installer for this PC.
    static AvailableUpdate? Evaluate(UpdateManifest manifest)
    {
        if (ParseVersion(manifest.Version) is not Version version || version <= CurrentVersion) return null;
        var installers = manifest.Installers;
        if (installers == null) return null;
        // An ARM64 PC can run the x64 build under emulation if there's no native one.
        if (!installers.TryGetValue(Architecture, out var installer) &&
            !(Architecture == "arm64" && installers.TryGetValue("x64", out installer)))
            return null;
        if (!Uri.TryCreate(installer!.Url, UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps) return null;
        var sha = installer.Sha256.Trim().ToLowerInvariant();
        if (sha.Length != 64) return null;
        return new AvailableUpdate(version, Display(version), string.IsNullOrWhiteSpace(manifest.Notes) ? null : manifest.Notes.Trim(),
                                   url, sha);
    }

    /// Downloads the installer to %TEMP%, checks its SHA-256, runs it silently and quits so it can replace the app.
    /// Paperboy is started again once the installer finishes.
    public async Task InstallAsync()
    {
        if (Available is not AvailableUpdate update || IsInstalling) return;
        IsInstalling = true;
        Progress = 0;
        Status = $"Downloading Paperboy {update.DisplayVersion}…";
        try
        {
            var dir = Path.Combine(Path.GetTempPath(), "Paperboy-update");
            Directory.CreateDirectory(dir);
            var setup = Path.Combine(dir, $"Paperboy-{update.DisplayVersion}-{Architecture}-setup.exe");
            await DownloadAsync(update.InstallerUrl, setup);

            var hash = await Task.Run(() =>
            {
                using var file = File.OpenRead(setup);
                return Convert.ToHexString(SHA256.HashData(file)).ToLowerInvariant();
            });
            if (hash != update.Sha256)
            {
                File.Delete(setup);
                throw new InvalidDataException("the download didn't match the expected checksum");
            }

            Status = $"Installing Paperboy {update.DisplayVersion}…";
            LaunchInstaller(setup, dir);
            quit();
        }
        catch (Exception e)
        {
            Status = $"Couldn't install the update: {Describe(e)}";
            IsInstalling = false;
        }
    }

    async Task DownloadAsync(Uri url, string dest)
    {
        using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"the download server returned {(int)response.StatusCode}");
        var total = response.Content.Headers.ContentLength;
        var tmp = dest + ".part";
        await using (var input = await response.Content.ReadAsStreamAsync())
        await using (var output = File.Create(tmp))
        {
            var buffer = new byte[81920];
            long done = 0;
            int read;
            var lastReport = Stopwatch.StartNew();
            while ((read = await input.ReadAsync(buffer)) > 0)
            {
                await output.WriteAsync(buffer.AsMemory(0, read));
                done += read;
                if (total > 0 && lastReport.ElapsedMilliseconds > 100)
                {
                    Progress = (double)done / total.Value;
                    lastReport.Restart();
                }
            }
        }
        File.Move(tmp, dest, overwrite: true);
        Progress = 1;
    }

    /// Runs the Inno Setup installer with no UI, then starts Paperboy again. Its [Run] entry is skipped
    /// when silent, so a small batch file waits for setup to finish and relaunches the installed copy.
    static void LaunchInstaller(string setup, string dir)
    {
        var app = Environment.ProcessPath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Paperboy", "Paperboy.exe");
        var log = Path.Combine(dir, "install.log");
        // %% so cmd doesn't expand a % in a path.
        static string Q(string path) => "\"" + path.Replace("%", "%%") + "\"";
        var script = Path.Combine(dir, "install.cmd");
        File.WriteAllText(script,
            "@echo off\r\nchcp 65001 >nul\r\n" +
            $"{Q(setup)} /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /LOG={Q(log)}\r\n" +
            $"start \"\" {Q(app)}\r\n",
            new UTF8Encoding(false));
        Process.Start(new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.SystemDirectory, "cmd.exe"),
            // cmd strips the outer quotes and keeps the inner ones, whatever the path contains.
            Arguments = $"/d /c \"\"{script}\"\"",
            WorkingDirectory = dir,
            UseShellExecute = false,
            CreateNoWindow = true,
        });
    }

    public void DismissStatus() => Status = null;

    // MARK: - Helpers

    /// "v1.2.3", "1.2.3-beta" or "1.2" → 1.2.3.0 / 1.2.3.0 / 1.2.0.0
    static Version? ParseVersion(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        s = s.Trim().TrimStart('v', 'V');
        var cut = s.IndexOfAny(new[] { '-', '+', ' ' });
        if (cut >= 0) s = s[..cut];
        return Version.TryParse(s, out var v) ? Normalize(v) : null;
    }

    /// Missing parts count as 0, so 1.2 == 1.2.0.0.
    static Version Normalize(Version v) =>
        new(v.Major, Math.Max(v.Minor, 0), Math.Max(v.Build, 0), Math.Max(v.Revision, 0));

    /// 1.2.3.0 → "1.2.3"
    static string Display(Version v) => v.Revision > 0 ? v.ToString(4) : v.ToString(3);

    static string Describe(Exception e) => e switch
    {
        TaskCanceledException => "the connection timed out",
        HttpRequestException { InnerException: not null } h => h.InnerException!.Message.TrimEnd('.'),
        _ => e.Message.TrimEnd('.'),
    };

    static string? Remembered(string name)
    {
        using var key = Registry.CurrentUser.OpenSubKey(SettingsKey);
        return key?.GetValue(name) as string;
    }

    static void Remember(string name, string value)
    {
        using var key = Registry.CurrentUser.CreateSubKey(SettingsKey);
        key.SetValue(name, value);
    }
}
