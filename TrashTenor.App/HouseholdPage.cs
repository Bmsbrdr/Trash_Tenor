using CookieManager = Android.Webkit.CookieManager;
using IValueCallback = Android.Webkit.IValueCallback;
using MixedContentHandling = Android.Webkit.MixedContentHandling;
using TrashTenor.App.Platforms.Android;

namespace TrashTenor.App;

internal sealed class HouseholdPage : ContentPage
{
    private readonly Entry server = new()
    {
        Placeholder = "https://dein-dienst.onrender.com",
        Keyboard = Keyboard.Url,
        IsSpellCheckEnabled = false,
        IsTextPredictionEnabled = false
    };
    private readonly Entry key = new() { Placeholder = "Zugangsschlüssel", IsPassword = true };
    private readonly Label status = new() { TextColor = Color.FromArgb("#8a3325") };
    private readonly Button connect = new() { Text = "Verbinden" };
    private readonly Button forget = new() { Text = "Verbindung löschen", IsVisible = false };
    private readonly WebView web = new();
    private readonly View setup;
    private readonly View dashboard;
    private HouseholdConnection? saved;
    private Uri? activeOrigin;

    internal HouseholdPage()
    {
        BackgroundColor = Color.FromArgb("#faf7ee");
        SafeAreaEdges = new SafeAreaEdges(SafeAreaRegions.Container);
        setup = new ScrollView
        {
            Content = new VerticalStackLayout
            {
                Padding = new Thickness(24, 32),
                Spacing = 12,
                Children =
                {
                    new Label { Text = "Trash Tenor", FontSize = 32, FontAttributes = FontAttributes.Bold },
                    new Label { Text = "Serveradresse" },
                    server,
                    new Label { Text = "Haushaltsschlüssel" },
                    key,
                    status,
                    connect,
                    forget
                }
            }
        };
        var settings = new Button { Text = "Verbindung", HorizontalOptions = LayoutOptions.End };
        var notifications = new Button { Text = "Erinnerungen", HorizontalOptions = LayoutOptions.Start };
        var buttons = new Grid
        {
            Padding = new Thickness(8, 2),
            ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Star) }
        };
        buttons.Add(notifications);
        buttons.Add(settings, 1);
        var body = new Grid { RowDefinitions = { new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Star) } };
        body.Add(buttons);
        body.Add(web, 0, 1);
        dashboard = body;

        Content = setup;
        connect.Clicked += async (_, _) => await Connect();
        forget.Clicked += async (_, _) => await Forget();
        settings.Clicked += (_, _) => ShowSetup();
        notifications.Clicked += async (_, _) => await EnableNotifications();
        web.Navigating += (_, args) =>
        {
            if (args.Url == "about:blank") return;
            args.Cancel = activeOrigin is null ||
                !Uri.TryCreate(args.Url, UriKind.Absolute, out var uri) ||
                !string.Equals(uri.GetLeftPart(UriPartial.Authority), activeOrigin.GetLeftPart(UriPartial.Authority),
                    StringComparison.OrdinalIgnoreCase) || uri.UserInfo.Length != 0;
        };
        web.HandlerChanged += (_, _) =>
        {
            if (web.Handler?.PlatformView is Android.Webkit.WebView native)
            {
                native.Settings.AllowFileAccess = false;
                native.Settings.MixedContentMode = MixedContentHandling.NeverAllow;
                CookieManager.Instance?.SetAcceptThirdPartyCookies(native, false);
            }
        };
        Loaded += RestoreLoaded;
    }

    private async Task Restore()
    {
        Loaded -= RestoreLoaded;
        if (saved is not null || !connect.IsEnabled)
            return;

        try
        {
            saved = await HouseholdConnection.Load();
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or System.Security.Cryptography.CryptographicException or Java.Security.GeneralSecurityException)
        {
            HouseholdConnection.Clear();
            status.Text = "Bitte richte die Verbindung erneut ein.";
        }

        if (saved is null)
            return;

        server.Text = saved.Origin.AbsoluteUri;
        forget.IsVisible = true;
        await Connect();
    }

    private async void RestoreLoaded(object? sender, EventArgs args) => await Restore();

    private void ShowSetup()
    {
        activeOrigin = null;
        web.Source = null;
        status.Text = "";
        forget.IsVisible = saved is not null;
        Content = setup;
    }

    private async Task Connect()
    {
        var origin = HouseholdConnection.ParseOrigin(server.Text ?? "");
        var enteredKey = key.Text ?? "";
        if (origin is null)
        {
            status.Text = "Bitte gib die HTTPS-Adresse des Trash-Tenor-Servers ein.";
            return;
        }
        var secret = enteredKey.Length > 0 ? enteredKey : origin == saved?.Origin ? saved.Key : "";
        if (string.IsNullOrEmpty(secret))
        {
            status.Text = "Bitte gib den Haushaltsschlüssel ein.";
            return;
        }

        connect.IsEnabled = false;
        forget.IsEnabled = false;
        status.Text = "Verbindung wird aufgebaut …";
        try
        {
            var connection = new HouseholdConnection(origin, secret);
            var cookie = await connection.SignIn();
            if (cookie is null)
            {
                status.Text = "Bitte prüfe den Haushaltsschlüssel und die Serveradresse.";
                return;
            }

            var cookies = CookieManager.Instance!;
            if (saved is not null && saved.Origin != origin)
                await SetCookie(cookies, saved.Origin, "trash-tenor.session=; Max-Age=0; Path=/");
            if (!await SetCookie(cookies, origin, cookie))
            {
                status.Text = "Die Anmeldung konnte im WebView nicht gespeichert werden.";
                return;
            }
            cookies.Flush();
            var firstSetup = saved is null;
            var changed = connection != saved;
            await connection.Save();
            saved = connection;
            key.Text = "";
            if (firstSetup)
                await Permissions.RequestAsync<Permissions.PostNotifications>();
            activeOrigin = origin;
            web.Source = origin.AbsoluteUri;
            Content = dashboard;
            if (changed)
                ReminderWorker.ResetDelivery();
            ReminderWorker.Schedule();
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            status.Text = "Der Server ist gerade nicht erreichbar. Bitte versuche es erneut.";
        }
        catch (Exception ex) when (ex is System.Security.Cryptography.CryptographicException or Java.Security.GeneralSecurityException)
        {
            status.Text = "Die Verbindung konnte auf diesem Gerät nicht gespeichert werden.";
        }
        finally
        {
            connect.IsEnabled = true;
            forget.IsEnabled = true;
        }
    }

    private async Task Forget()
    {
        if (saved is null)
            return;
        HouseholdConnection.Clear();
        ReminderWorker.Stop();
        var cookies = CookieManager.Instance!;
        await SetCookie(cookies, saved.Origin, "trash-tenor.session=; Max-Age=0; Path=/");
        cookies.Flush();
        saved = null;
        key.Text = "";
        ShowSetup();
    }

    private async Task EnableNotifications()
    {
        var permission = await Permissions.RequestAsync<Permissions.PostNotifications>();
        if (permission != PermissionStatus.Granted)
        {
            await DisplayAlertAsync("Erinnerungen", "Erlaube Benachrichtigungen in den Android-App-Einstellungen.", "OK");
            return;
        }
        var name = await DisplayPromptAsync("Persönliche Erinnerungen",
            "Dein Kürzel für Abholdienste. Leer lassen für alle Dienste.",
            initialValue: Preferences.Default.Get("reminders.person", ""), maxLength: 20);
        if (name == null) return;
        var chats = await DisplayAlertAsync("Terminchat", "Auch über neue Chatnachrichten im Hintergrund informieren?", "Ja", "Nein");
        var confirmations = await DisplayAlertAsync("Bestätigungen", "Melden, wenn eine Tonne als herausgestellt markiert wird? Auch eigene Bestätigungen werden gemeldet.", "Ja", "Nein");
        ReminderWorker.Configure(name.Trim(), chats, confirmations);
    }

    private static Task<bool> SetCookie(CookieManager cookies, Uri origin, string value)
    {
        var callback = new CookieCallback();
        cookies.SetCookie(origin.AbsoluteUri, value, callback);
        return callback.Completion.Task;
    }

    private sealed class CookieCallback : Java.Lang.Object, IValueCallback
    {
        internal TaskCompletionSource<bool> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void OnReceiveValue(Java.Lang.Object? value) => Completion.TrySetResult(value is Java.Lang.Boolean allowed && allowed.BooleanValue());
    }
}
