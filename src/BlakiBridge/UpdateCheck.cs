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
