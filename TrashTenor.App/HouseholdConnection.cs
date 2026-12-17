using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using TrashTenor.Shared;

namespace TrashTenor.App;

internal sealed record HouseholdConnection(Uri Origin, string Key)
{
    private const string StorageKey = "household.connection";
    private static readonly HttpClient Http = new(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false
    }) { Timeout = TimeSpan.FromSeconds(90) };

    internal static Uri? ParseOrigin(string raw)
    {
        if (!Uri.TryCreate(raw.Trim(), UriKind.Absolute, out var uri) ||
            uri.UserInfo.Length != 0 || uri.AbsolutePath != "/" ||
            uri.Query.Length != 0 || uri.Fragment.Length != 0 ||
            uri.HostNameType == UriHostNameType.Unknown || string.IsNullOrEmpty(uri.Host))
            return null;

        if (uri.Scheme == Uri.UriSchemeHttps)
            return uri;
#if DEBUG
        if (uri.Scheme == Uri.UriSchemeHttp && (uri.IsLoopback || uri.Host == "10.0.2.2"))
            return uri;
#endif
        return null;
    }

    internal static async Task<HouseholdConnection?> Load()
    {
        var stored = await SecureStorage.Default.GetAsync(StorageKey);
        if (stored is null) return null;
        var connection = JsonSerializer.Deserialize(stored, AppJson.Default.HouseholdConnection);
        return connection is not null && ParseOrigin(connection.Origin.AbsoluteUri) is not null ? connection : null;
    }

    internal Task Save() => SecureStorage.Default.SetAsync(StorageKey, JsonSerializer.Serialize(this, AppJson.Default.HouseholdConnection));
    internal static void Clear() => SecureStorage.Default.Remove(StorageKey);

    internal async Task<string?> SignIn()
    {
        using var response = await Http.PostAsJsonAsync(new Uri(Origin, "api/session"), new KeyRequest(Key), AppJson.Default.KeyRequest);
        if (response.StatusCode == HttpStatusCode.Unauthorized)
            return null;
        response.EnsureSuccessStatusCode();
        return response.Headers.TryGetValues("Set-Cookie", out var cookies)
            ? cookies.SingleOrDefault(cookie => cookie.StartsWith("trash-tenor.session=", StringComparison.Ordinal))
            : null;
    }

    internal async Task<string> TestRequest(string? token, CancellationToken cancellation)
    {
        var path = token is null ? "api/android-test/start" : "api/android-test/poll";
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(Origin, path));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Key);
        if (token is not null) request.Headers.Add("X-Test-Token", token);
        using var response = await Http.SendAsync(request, cancellation);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync(cancellation);
    }

    internal async Task<DashboardDto?> GetDashboard(CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(Origin, "api/dashboard"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Key);
        using var response = await Http.SendAsync(request, cancellationToken);
        if (response.StatusCode == HttpStatusCode.Unauthorized)
            return null;
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync(AppJson.Default.DashboardDto, cancellationToken);
    }
}

[System.Text.Json.Serialization.JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[System.Text.Json.Serialization.JsonSerializable(typeof(HouseholdConnection))]
[System.Text.Json.Serialization.JsonSerializable(typeof(KeyRequest))]
[System.Text.Json.Serialization.JsonSerializable(typeof(DashboardDto))]
internal partial class AppJson : System.Text.Json.Serialization.JsonSerializerContext { }
