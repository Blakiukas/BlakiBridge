using System.Diagnostics;
using System.Net.Http;
using System.Text.Json;

namespace BlakiBridge;

public sealed partial class LiveMain
{
#if STORE_PACKAGE
    private const string UpdatePage="ms-windows-store://pdp/?ProductId=9NL5F77NL75W";
#else
    private const string UpdatePage="https://github.com/Blakiukas/BlakiBridge/releases/latest";
    private static readonly HttpClient ReleaseClient=new() { Timeout=TimeSpan.FromSeconds(15) };
#endif

    internal static Version ParseStableRelease(string json)
    {
        using var document=JsonDocument.Parse(json);
        var release=document.RootElement;
        if(release.GetProperty("draft").GetBoolean() || release.GetProperty("prerelease").GetBoolean() ||
           !Version.TryParse(release.GetProperty("tag_name").GetString()?.TrimStart('v'),out var version) ||
           version.Build<0) throw new FormatException("Invalid release");
        return new Version(version.Major,version.Minor,version.Build,Math.Max(0,version.Revision));
    }

    private static async Task<(bool Available,string Number)> FindUpdate()
    {
        var current=typeof(LiveMain).Assembly.GetName().Version!;
#if STORE_PACKAGE
        var context=Windows.Services.Store.StoreContext.GetDefault();
        var updates=await context.GetAppAndOptionalStorePackageUpdatesAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(20));
        var main=updates.FirstOrDefault(u=>u.Package.Id.Name==Windows.ApplicationModel.Package.Current.Id.Name);
        if(main==null) return (false,"");
        var v=main.Package.Id.Version;
        var offered=new Version(v.Major,v.Minor,v.Build,v.Revision);
        return (true,offered>current ? " "+offered.ToString(3) : "");
#else
        using var request=new HttpRequestMessage(HttpMethod.Get,"https://api.github.com/repos/Blakiukas/BlakiBridge/releases/latest");
        request.Headers.UserAgent.ParseAdd("BlakiBridge");
        using var response=await ReleaseClient.SendAsync(request);
        response.EnsureSuccessStatusCode();
        var latest=ParseStableRelease(await response.Content.ReadAsStringAsync());
        return (latest>current," "+latest.ToString(3));
#endif
    }

    internal static string UpdateMessage(bool? available,string number) => available switch
    {
        true => UiText.Pick($"BlakiBridge{number} is available. Open the download page?",
            $"Yra nauja „BlakiBridge“ versija{number}. Atverti atsisiuntimo puslapį?",
            $"Доступна новая версия BlakiBridge{number}. Открыть страницу загрузки?"),
        false => UiText.Pick("BlakiBridge is up to date.","Naudoji naujausią „BlakiBridge“ versiją.","Установлена последняя версия BlakiBridge."),
        null => UiText.Pick("Could not check for updates. Try again later.","Nepavyko patikrinti atnaujinimų. Bandyk dar kartą vėliau.","Не удалось проверить обновления. Повторите попытку позже.")
    };

    private readonly BridgeSwitch dailyUpdates=new(){Dock=DockStyle.Bottom,Height=44};
    private readonly System.Windows.Forms.Timer updateTimer=new();
    private int scheduleId;

    private void ScheduleUpdates()
    {
        scheduleId++;
        updateTimer.Stop();
        if(!initialized || diagnostics || closing || !config.DailyUpdateChecks) return;
        updateTimer.Interval=30000;
        updateTimer.Start();
    }

    internal static bool CheckDue(DateTimeOffset? last,DateTimeOffset now) =>
        last is null || last>now || now-last.Value>=TimeSpan.FromDays(1);

    internal static string? NewNotice(bool available,string number,string previous)
    {
        if(!available) return null;
        string key=number.Trim().Length>0 ? number.Trim() : "store-"+AppVersion;
        return key==previous ? null : key;
    }

    private async void CheckInBackground(object? sender,EventArgs e)
    {
        if(closing || IsDisposed || diagnostics || !config.DailyUpdateChecks) return;
        updateTimer.Interval=900000;
        if(!updateCheck.Enabled || !CheckDue(config.LastUpdateCheckUtc,DateTimeOffset.UtcNow)) return;
        int id=scheduleId;
        updateCheck.Enabled=false;
        try
        {
            var result=await FindUpdate();
            if(closing || IsDisposed || id!=scheduleId) return;
            config.LastUpdateCheckUtc=DateTimeOffset.UtcNow;
            var key=NewNotice(result.Available,result.Number,config.LastUpdateNotice);
            if(key!=null)
            {
                tray.ShowBalloonTip(8000,"BlakiBridge"+result.Number,UiText.Pick(
                    "Update available. Open About and click the refresh icon to download.",
                    "Yra nauja versija. Skiltyje Apie programą spauskite atnaujinimo piktogramą.",
                    "Доступно обновление. Нажмите значок обновления в разделе «О программе»."),ToolTipIcon.Info);
                config.LastUpdateNotice=key;
            }
            config.Save();
            BridgeTrace.Write("daily_update_checked",new {result.Available});
        }
        catch(Exception error)
        {
            if(!closing && !IsDisposed && id==scheduleId)
            {
                updateTimer.Interval=3600000;
                BridgeTrace.Write("daily_update_failed",new {type=error.GetType().Name});
            }
        }
        finally { if(!closing && !IsDisposed) updateCheck.Enabled=true; }
    }

    private async void CheckForUpdates(object? sender,EventArgs e)
    {
        if(!updateCheck.Enabled) return;
        updateCheck.Enabled=false;
        try
        {
            var result=await FindUpdate();
            if(closing || IsDisposed || !Visible) return;
            var answer=MessageBox.Show(this,UpdateMessage(result.Available,result.Number),"BlakiBridge",
                result.Available ? MessageBoxButtons.YesNo : MessageBoxButtons.OK,MessageBoxIcon.Information);
            if(answer==DialogResult.Yes) Process.Start(new ProcessStartInfo(UpdatePage){UseShellExecute=true});
        }
        catch(Exception)
        {
            if(!closing && !IsDisposed && Visible)
                MessageBox.Show(this,UpdateMessage(null,""),"BlakiBridge",MessageBoxButtons.OK,MessageBoxIcon.Warning);
        }
        finally
        {
            if(!IsDisposed) updateCheck.Enabled=true;
        }
    }
}
