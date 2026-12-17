using Android.App;
using Android.Appwidget;
using Android.Content;
using Android.Widget;
using TrashTenor.Shared;

namespace TrashTenor.App.Platforms.Android;

[BroadcastReceiver(Label = "Trash Tenor · Abholung", Exported = false)]
[IntentFilter(new[] { "android.appwidget.action.APPWIDGET_UPDATE" })]
[MetaData("android.appwidget.provider", Resource = "@xml/pickup_info")]
public sealed class PickupWidget : AppWidgetProvider
{
    private static int[] Ids(Context context) =>
        AppWidgetManager.GetInstance(context)?.GetAppWidgetIds(new ComponentName(context, Java.Lang.Class.FromType(typeof(PickupWidget)))) ?? [];

    internal static bool Installed(Context context) => Ids(context).Length > 0;

    public override void OnUpdate(Context context, AppWidgetManager manager, int[] ids)
    {
        Render(context, null, ids);
        ReminderWorker.RefreshWidget();
    }

    internal static void Render(Context context, DashboardDto? data, int[]? ids = null)
    {
        ids ??= Ids(context);
        if (ids.Length == 0) return;
        int Id(string name, string kind = "id") => context.Resources!.GetIdentifier(name, kind, context.PackageName);
        using var views = new RemoteViews(context.PackageName, Id("pickup_widget", "layout"));
        using var intent = new Intent(context, typeof(MainActivity));
        using var tap = PendingIntent.GetActivity(context, 7, intent, PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent);
        views.SetOnClickPendingIntent(Id("pickup_panel"), tap);
        var day = data?.Days.FirstOrDefault(d => d.Date >= data.Today && d.Bins.Count > 0);
        var stamp = data is null ? "Zum Verbinden antippen" : $"Stand {HouseholdClock.Local(DateTimeOffset.UtcNow):dd.MM. HH:mm}   ·   Öffnen →";
        var title = data is null ? "Trash Tenor öffnen" : "Keine Abholungen";
        var bins = data is null ? "Haushalt verbinden" : "Kalender prüfen";
        var header = "TRASH TENOR";
        if (day is not null)
        {
            header += day.Bins.All(b => b.Done) ? "   ·   ERLEDIGT" : $"   ·   {day.Bins.Count(b => !b.Done)} OFFEN";
            var when = day.Date == data!.Today ? "Heute" : day.Date == data.Tomorrow ? "Morgen" : "Abholung";
            title = $"{when}, {day.Date:dd.MM.}  ·  {day.Person ?? "Offen"}";
            bins = string.Join("   ", day.Bins.Select(b => (b.Done ? "✓ " : "○ ") + b.Type));
        }
        views.SetTextViewText(Id("pickup_header"), header);
        views.SetTextViewText(Id("pickup_day"), title);
        views.SetTextViewText(Id("pickup_bins"), bins);
        views.SetTextViewText(Id("pickup_stamp"), stamp);
        AppWidgetManager.GetInstance(context)?.UpdateAppWidget(ids, views);
    }
}
