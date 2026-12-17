using Android.App;
using Android.Content;
using Android.Runtime;
using AndroidX.Work;
using System.Diagnostics.CodeAnalysis;
using TrashTenor.Shared;

namespace TrashTenor.App.Platforms.Android;

[Register("com/bmsbrdr/trashtenor/ReminderWorker")]
public sealed class ReminderWorker(Context context, WorkerParameters parameters) : Worker(context, parameters)
{
    private const string WorkName = "trash-tenor-reminders";
    private const string Channel = "trash-tenor-pickup";
    private const int NotificationId = 1;
    private const string DeliveredKey = "reminders.last-delivered";
    private static readonly object DeliveryLock = new();
    private static int connectionRevision;
    private readonly CancellationTokenSource stopped = new();

    [DynamicDependency(DynamicallyAccessedMemberTypes.PublicConstructors, typeof(ReminderWorker))]
    internal static void Schedule()
    {
        var network = new Constraints.Builder().SetRequiredNetworkType(NetworkType.Connected!).Build();
        var request = (PeriodicWorkRequest)new PeriodicWorkRequest.Builder(
            Java.Lang.Class.FromType(typeof(ReminderWorker)), 15, Java.Util.Concurrent.TimeUnit.Minutes!)
            .SetConstraints(network)
            .SetBackoffCriteria(BackoffPolicy.Exponential!, 30, Java.Util.Concurrent.TimeUnit.Seconds!)
            .Build();
        WorkManager.GetInstance(Platform.AppContext).EnqueueUniquePeriodicWork(WorkName, ExistingPeriodicWorkPolicy.Keep!, request);
    }

    internal static void RefreshWidget()
    {
        if (!PickupWidget.Installed(Platform.AppContext)) return;
        var request = (OneTimeWorkRequest)new OneTimeWorkRequest.Builder(
            Java.Lang.Class.FromType(typeof(ReminderWorker))).Build();
        WorkManager.GetInstance(Platform.AppContext).EnqueueUniqueWork("pickup-refresh", ExistingWorkPolicy.Keep!, request);
    }

    internal static void Configure(string name, bool chats, bool confirmations)
    {
        lock (DeliveryLock)
        {
            ResetDelivery();
            Preferences.Default.Set("reminders.person", name);
            Preferences.Default.Set("reminders.chat", chats);
            Preferences.Default.Set("reminders.confirmations", confirmations);
        }
    }

    internal static void Stop()
    {
        WorkManager.GetInstance(Platform.AppContext).CancelUniqueWork(WorkName);
        ResetDelivery();
        PickupWidget.Render(Platform.AppContext, null);
    }

    internal static void ResetDelivery()
    {
        lock (DeliveryLock)
        {
            connectionRevision++;
            Preferences.Default.Remove(DeliveredKey);
            Preferences.Default.Remove("reminders.person");
            Preferences.Default.Remove("reminders.chat");
            Preferences.Default.Remove("reminders.message");
            Preferences.Default.Remove("reminders.confirmations");
            Preferences.Default.Remove("reminders.snapshot");
            (Platform.AppContext.GetSystemService(Context.NotificationService) as NotificationManager)?.Cancel(3);
            (Platform.AppContext.GetSystemService(Context.NotificationService) as NotificationManager)?.Cancel(2);
            CancelNotification(Platform.AppContext);
        }
    }

    public override void OnStopped()
    {
        stopped.Cancel();
        base.OnStopped();
    }

    public override Result DoWork()
    {
        try
        {
            return Check().GetAwaiter().GetResult();
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or System.Text.Json.JsonException)
        {
            return ReminderRules.Window(DateTimeOffset.UtcNow) is null || stopped.IsCancellationRequested
                ? Result.InvokeSuccess()
                : Result.InvokeRetry();
        }
        catch (Exception ex) when (ex is System.Security.Cryptography.CryptographicException or Java.Security.GeneralSecurityException)
        {
            return Result.InvokeFailure();
        }
    }

    private async Task<Result> Check()
    {
        if (!PickupWidget.Installed(ApplicationContext) &&
            !Preferences.Default.Get("reminders.chat", false) &&
            !Preferences.Default.Get("reminders.confirmations", false) &&
            ReminderRules.Window(DateTimeOffset.UtcNow) is null)
            return Result.InvokeSuccess();

        int revision;
        lock (DeliveryLock)
            revision = connectionRevision;

        var connection = await HouseholdConnection.Load().ConfigureAwait(false);
        if (connection is null)
            return Result.InvokeSuccess();

        var dashboard = await connection.GetDashboard(stopped.Token).ConfigureAwait(false);
        if (dashboard is null)
            return Result.InvokeSuccess();

        lock (DeliveryLock)
        {
            if (revision != connectionRevision || stopped.IsCancellationRequested)
                return Result.InvokeSuccess();

            PickupWidget.Render(ApplicationContext, dashboard);
            var now = DateTimeOffset.UtcNow;
            var window = ReminderRules.Window(now);
            if (Preferences.Default.Get("reminders.chat", false))
            {
                var last = Preferences.Default.Get("reminders.message", -1);
                if (last < 0 || (dashboard.LastMessageId > last &&
                    Notify(ApplicationContext, "Neue Nachricht im Terminchat.", 2, "Trash Tenor")))
                    Preferences.Default.Set("reminders.message", dashboard.LastMessageId);
            }
            if (Preferences.Default.Get("reminders.confirmations", false))
            {
                var previous = Preferences.Default.Get("reminders.snapshot", "");
                var (snapshot, message) = ReminderRules.Confirmations(dashboard, previous);
                if (message is null || Notify(ApplicationContext, message, 3, "Tonne herausgestellt"))
                    Preferences.Default.Set("reminders.snapshot", snapshot);
            }
            var text = ReminderRules.Text(dashboard, now, Preferences.Default.Get("reminders.person", ""));
            if (window is null || text is null)
                CancelNotification(ApplicationContext);
            else if (Preferences.Default.Get(DeliveredKey, "") != window && Notify(ApplicationContext, text))
                Preferences.Default.Set(DeliveredKey, window);
        }

        return Result.InvokeSuccess();
    }

    private static void CancelNotification(Context context) =>
        (context.GetSystemService(Context.NotificationService) as NotificationManager)?.Cancel(NotificationId);

    internal static bool NotifyTest() =>
        Notify(Platform.AppContext, "Die Testnachricht aus deinem Haushalt ist angekommen.", 4, "Trash Tenor · Test");

    private static bool Notify(Context context, string text, int id = NotificationId, string title = "Abholung morgen")
    {
        if (context.GetSystemService(Context.NotificationService) is not NotificationManager manager ||
            (OperatingSystem.IsAndroidVersionAtLeast(24) && !manager.AreNotificationsEnabled()) ||
            (OperatingSystem.IsAndroidVersionAtLeast(33) &&
                context.CheckSelfPermission(global::Android.Manifest.Permission.PostNotifications) != global::Android.Content.PM.Permission.Granted))
            return false;

        Notification.Builder builder;
        if (OperatingSystem.IsAndroidVersionAtLeast(26))
        {
            using var channel = new NotificationChannel(Channel, "Abholungen und Chat", NotificationImportance.Default);
            manager.CreateNotificationChannel(channel);
            if (manager.GetNotificationChannel(Channel)?.Importance == NotificationImportance.None)
                return false;
            builder = new Notification.Builder(context, Channel);
        }
        else
        {
            builder = new Notification.Builder(context);
        }

        using (builder)
        using (var intent = new Intent(context, typeof(MainActivity)))
        using (var tap = PendingIntent.GetActivity(context, 0, intent, PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent))
        using (var style = new Notification.BigTextStyle().BigText(text))
        using (var notification = builder.SetContentTitle(title)
            .SetContentText(text)
            .SetStyle(style)
            .SetSmallIcon(context.Resources!.GetIdentifier("ic_bin", "drawable", context.PackageName))
            .SetContentIntent(tap)
            .SetAutoCancel(true)
            .Build())
        {
            manager.Notify(id, notification);
        }
        return true;
    }
}
