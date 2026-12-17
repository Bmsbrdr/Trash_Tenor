using System.Security.Cryptography;
using System.Text.Json;
using Android.Content.PM;

namespace TrashTenor.App;

internal sealed partial class HouseholdPage
{
    private readonly Button update = new() { Text = "Nach Updates suchen" };
    private static readonly HttpClient Releases = new() { Timeout = TimeSpan.FromMinutes(5) };
    private const string Repo = "Bmsbrdr/Trash_Tenor";
    private const string ApkName = "Trash-Tenor.apk";
    private const string StateKey = "updates.lastChecked";
    private const long MaxSize = 300_000_000;

    private async Task CheckUpdate(bool manual)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (!update.IsEnabled || (!manual && now - Preferences.Default.Get(StateKey, 0L) is >= 0 and < 86400))
            return;
        update.IsEnabled = false;
        update.Text = "Suche nach Updates …";
        var installing = false;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{Repo}/releases/latest");
            request.Headers.UserAgent.ParseAdd("TrashTenor-Android/1.0");
            using var response = await Releases.SendAsync(request, timeout.Token);
            response.EnsureSuccessStatusCode();
            using var doc = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(timeout.Token));
            var tag = doc.RootElement.GetProperty("tag_name").GetString()!;
            if (!tag.StartsWith("android-v", StringComparison.Ordinal) ||
                !Version.TryParse(tag[9..], out var version) || version.Build < 0)
                throw new InvalidDataException();
            Preferences.Default.Set(StateKey, now);
            if (version <= AppInfo.Current.Version)
            {
                if (manual) await DisplayAlertAsync("Aktuell", $"Version {AppInfo.Current.VersionString} ist installiert.", "OK");
                return;
            }
            var asset = doc.RootElement.GetProperty("assets").EnumerateArray()
                .Single(x => x.GetProperty("name").GetString() == ApkName);
            var digest = asset.GetProperty("digest").GetString();
            var size = asset.GetProperty("size").GetInt64();
            if (size is <= 0 or > MaxSize || digest is null || !digest.StartsWith("sha256:"))
                throw new InvalidDataException();
            if (!await DisplayAlertAsync($"Update auf {version}", $"Die neue Version von GitHub herunterladen ({size / 1000000} MB)? Android fragt vor der Installation nach.", "Herunterladen", "Später"))
                return;
            installing = true;
            if (Content == dashboard) ShowSetup();
            connect.IsEnabled = forget.IsEnabled = false;
            var context = Platform.AppContext;
            var pm = context.PackageManager!;
            if (OperatingSystem.IsAndroidVersionAtLeast(26) && !pm.CanRequestPackageInstalls())
            {
                if (await DisplayAlertAsync("Installation erlauben", "Erlaube Trash Tenor als Installationsquelle. Kehre danach über Verbindung zu „Nach Updates suchen“ zurück.", "Einstellungen", "Abbrechen"))
                    Platform.CurrentActivity?.StartActivity(new Android.Content.Intent(
                        Android.Provider.Settings.ActionManageUnknownAppSources,
                        Android.Net.Uri.Parse("package:" + context.PackageName)));
                return;
            }
            var dir = Directory.CreateDirectory(Path.Combine(FileSystem.CacheDirectory, "sharing-root"));
            var path = Path.Combine(dir.FullName, ApkName);
            var url = $"https://github.com/{Repo}/releases/download/android-v{version}/{ApkName}";
            using var transfer = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            await Download(url, path, size, digest, transfer.Token);
            await Task.Run(() => VerifyPackage(pm, path, version));
            if (!await Launcher.Default.OpenAsync(new OpenFileRequest("Trash Tenor aktualisieren",
                new ReadOnlyFile(path, "application/vnd.android.package-archive"))))
                throw new InvalidOperationException();
        }
        catch (Exception)
        {
            if (manual || installing)
                await DisplayAlertAsync("Update nicht möglich", "Die Version konnte nicht geladen, geprüft oder installiert werden. Versuche es später erneut oder öffne die GitHub-Releases im Browser.", "OK");
        }
        finally
        {
            if (installing)
            {
                connect.IsEnabled = true;
                forget.IsEnabled = true;
            }
            update.IsEnabled = true;
            update.Text = "Nach Updates suchen";
        }
    }

    private async Task Download(string url, string path, long size, string digest, CancellationToken token)
    {
        using var response = await Releases.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token);
        response.EnsureSuccessStatusCode();
        await using var input = await response.Content.ReadAsStreamAsync(token);
        await using var output = File.Create(path);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[81920];
        long received = 0;
        var percent = -1;
        int count;
        while ((count = await input.ReadAsync(buffer, token).ConfigureAwait(false)) != 0)
        {
            received += count;
            if (received > size) throw new InvalidDataException();
            hash.AppendData(buffer, 0, count);
            await output.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
            var progress = (int)(100 * received / size);
            if (progress != percent)
            {
                percent = progress;
                MainThread.BeginInvokeOnMainThread(() => update.Text = $"Download · {progress} %");
            }
        }
        if (received != size || !digest.Equals("sha256:" + Convert.ToHexString(hash.GetHashAndReset()), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException();
    }

    // GET_SIGNATURES also works on Android 6–8. Android verifies the update again on install.
#pragma warning disable CS0618, CA1422
    private static void VerifyPackage(PackageManager pm, string path, Version version)
    {
        var installed = pm.GetPackageInfo(AppInfo.Current.PackageName, PackageInfoFlags.Signatures);
        var candidate = pm.GetPackageArchiveInfo(path, PackageInfoFlags.Signatures);
        if (installed is null || candidate is null || candidate.PackageName != installed.PackageName ||
            candidate.VersionName != version.ToString() || candidate.VersionCode <= installed.VersionCode ||
            installed.Signatures is not { Count: 1 } original || candidate.Signatures is not { Count: 1 } incoming ||
            !original[0].Equals(incoming[0]))
            throw new InvalidDataException();
    }
#pragma warning restore CS0618, CA1422
}
