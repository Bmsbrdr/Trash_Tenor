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
                builder.ConfigureServices(services => services.AddSingleton<TimeProvider>(new FixedClock()));
            });
            using var browser = app.CreateClient();
            using var android = app.CreateClient();
            android.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",key);
            Assert.Equal(HttpStatusCode.Unauthorized,(await browser.GetAsync("/api/dashboard")).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized,(await browser.PostAsJsonAsync("/api/session",new KeyRequest("wrong"))).StatusCode);
            (await browser.PostAsJsonAsync("/api/session",new KeyRequest(key))).EnsureSuccessStatusCode();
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
        }
        finally { directory.Delete(recursive:true); }
    }

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026,12,7,18,0,0,TimeSpan.Zero);
    }
}
