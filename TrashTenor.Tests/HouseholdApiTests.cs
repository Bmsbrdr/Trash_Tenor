using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using TrashTenor.Shared;

namespace TrashTenor.Tests;

public class HouseholdApiTests
{
    [Fact]
    public async Task BrowserAndAndroidShareImportsStatusAndConversation()
    {
        const string key = "test-household-key";
        var directory = Directory.CreateTempSubdirectory("trash-tenor-");
        try
        {
            await using var app = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            {
                builder.UseSetting("HOUSEHOLD_KEY",key);
                builder.UseSetting("DATABASE_URL","");
                builder.UseSetting("ConnectionStrings:Sqlite",$"Data Source={directory.FullName}/test.db;Pooling=False");
                builder.ConfigureServices(services => {
                    services.AddSingleton<TimeProvider>(new FixedClock());
                    services.PostConfigureAll<Microsoft.AspNetCore.Authentication.Cookies.CookieAuthenticationOptions>(o => o.TimeProvider=TimeProvider.System);
                });
            });
            using var browser = app.CreateClient();
            using var android = app.CreateClient();
            android.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",key);
            Assert.Equal(HttpStatusCode.Unauthorized,(await browser.GetAsync("/api/dashboard")).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized,(await browser.PostAsJsonAsync("/api/session",new KeyRequest("wrong"))).StatusCode);
            (await browser.PostAsJsonAsync("/api/session",new KeyRequest(key))).EnsureSuccessStatusCode();
            foreach (var sender in new[] { browser, android })
            {
                using var start = await android.PostAsync("/api/android-test/start", null);
                var parts = (await start.EnsureSuccessStatusCode().Content.ReadAsStringAsync()).Split(':');
                var code = parts[0];
                Assert.Matches("^[0-9]{6}$", code);
                async Task<HttpResponseMessage> Poll(string token)
                {
                    using var request = new HttpRequestMessage(HttpMethod.Post, "/api/android-test/poll");
                    request.Headers.Add("X-Test-Token", token);
                    return await android.SendAsync(request);
                }
                Assert.Equal(HttpStatusCode.NoContent, (await Poll(parts[1])).StatusCode);
                using var guest = app.CreateClient();
                Assert.Equal(HttpStatusCode.Unauthorized, (await guest.PostAsJsonAsync("/api/android-test/send", new { code })).StatusCode);
                (await sender.PostAsJsonAsync("/api/android-test/send", new { code })).EnsureSuccessStatusCode();
                Assert.Equal(HttpStatusCode.BadRequest, (await sender.PostAsJsonAsync("/api/android-test/send", new { code })).StatusCode);
                Assert.Equal(HttpStatusCode.NotFound, (await Poll("wrong")).StatusCode);
                Assert.Equal("notify", await (await Poll(parts[1])).Content.ReadAsStringAsync());
                Assert.Equal(HttpStatusCode.NotFound, (await Poll(parts[1])).StatusCode);
            }
            var response = await browser.PostAsJsonAsync("/api/people",new NameRequest("a"));
            var author = await response.Content.ReadFromJsonAsync<PersonDto>();
            Assert.NotNull(author);
            const string calendar = "BEGIN:VCALENDAR\r\nVERSION:2.0\r\nPRODID:-//TrashTenor//DE\r\nBEGIN:VEVENT\r\nUID:test\r\nDTSTAMP:20261201T120000Z\r\nDTSTART;VALUE=DATE:20261208\r\nSUMMARY:Altpapier\r\nEND:VEVENT\r\nEND:VCALENDAR";
            async Task<int> Import()
            {
                using var form = new MultipartFormDataContent { { new StringContent(calendar),"file","abholung.ics" } };
                var result = await browser.PostAsync("/api/import",form);
                result.EnsureSuccessStatusCode();
                return (await result.Content.ReadFromJsonAsync<ImportResult>())!.Added;
            }
            Assert.Equal(1,await Import());
            async Task<BinDto> Bin(HttpClient client)
            {
                var dashboard = await client.GetFromJsonAsync<DashboardDto>("/api/dashboard");
                var day = Assert.Single(dashboard!.Days);
                Assert.Equal(dashboard.Tomorrow,day.Date);
                Assert.Equal("A",day.Person);
                return Assert.Single(day.Bins);
            }
            var bin = await Bin(android);
            (await browser.PutAsJsonAsync($"/api/bins/{bin.Id}",new DoneRequest(true))).EnsureSuccessStatusCode();
            Assert.Equal(0,await Import());
            Assert.True((await Bin(android)).Done);
            (await android.PutAsJsonAsync($"/api/bins/{bin.Id}",new DoneRequest(false))).EnsureSuccessStatusCode();
            Assert.False((await Bin(browser)).Done);
            const string chat = "/api/days/2026-12-08/messages";
            (await android.PostAsJsonAsync(chat,new MessageRequest(author.Id,"Ich bin um 19 Uhr da."))).EnsureSuccessStatusCode();
            var message = Assert.Single((await browser.GetFromJsonAsync<List<MessageDto>>(chat))!);
            Assert.Equal(author.Name,message.Author);
            Assert.Equal(DateTimeKind.Utc,message.CreatedAt.Kind);
            Assert.Equal(HttpStatusCode.BadRequest,(await browser.DeleteAsync($"/api/entries/{bin.Id}")).StatusCode);
            (await browser.PostAsJsonAsync("/api/navi/import",new[]{new {date="2026-12-10",type="Papier", color="Grau"}})).EnsureSuccessStatusCode();
            var added = (await browser.GetFromJsonAsync<DashboardDto>("/api/dashboard"))!.Days.Last().Bins.Single();
            Assert.Equal("Blau",added.Color);
            (await browser.PutAsJsonAsync($"/api/entries/{added.Id}",new {date="2026-12-11",type="Glas"})).EnsureSuccessStatusCode();
            var moved = (await browser.GetFromJsonAsync<DashboardDto>("/api/dashboard"))!.Days.Last().Bins.Single();
            Assert.Equal("Glas",moved.Type);
            (await browser.DeleteAsync($"/api/entries/{moved.Id}")).EnsureSuccessStatusCode();
            (await browser.PostAsJsonAsync("/api/people",new NameRequest("B"))).EnsureSuccessStatusCode();
            (await browser.PostAsJsonAsync("/api/entries",new {date="2026-12-09",type="Bio"})).EnsureSuccessStatusCode();
            (await browser.PutAsJsonAsync("/api/days/2026-12-08/assignment",new {swap="2026-12-09"})).EnsureSuccessStatusCode();
            async Task<string?[]> Roster() => (await android.GetFromJsonAsync<DashboardDto>("/api/dashboard"))!
                .Days.Select(d => d.Person).ToArray();
            Assert.Equal(new[]{"B","A"},await Roster());
            (await browser.PostAsJsonAsync("/api/absences",new {personId=author.Id,start="2026-12-09",end="2026-12-10"})).EnsureSuccessStatusCode();
            Assert.Equal(new[]{"B","B"},await Roster());
            Assert.Equal(HttpStatusCode.BadRequest,(await browser.PutAsJsonAsync("/api/days/2026-12-09/assignment",new {personId=author.Id})).StatusCode);
            (await browser.PutAsJsonAsync($"/api/bins/{bin.Id}",new DoneRequest(true,author.Id))).EnsureSuccessStatusCode();
            Assert.Equal(HttpStatusCode.NotFound,(await android.GetAsync("/api/history")).StatusCode);
        }
        finally { directory.Delete(recursive:true); }
    }

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026,12,7,18,0,0,TimeSpan.Zero);
    }
}
