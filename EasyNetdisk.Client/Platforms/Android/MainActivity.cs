using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;

namespace EasyNetdisk.Client
{
    [Activity(Theme = "@style/Maui.SplashTheme", MainLauncher = true, Exported = true,
        LaunchMode = LaunchMode.SingleTop, ConfigurationChanges = ConfigChanges.ScreenSize |
        ConfigChanges.Orientation | ConfigChanges.UiMode | ConfigChanges.ScreenLayout |
        ConfigChanges.SmallestScreenSize | ConfigChanges.Density)]
    [IntentFilter([Intent.ActionSend, Intent.ActionSendMultiple],
        Categories = [Intent.CategoryDefault], DataMimeType = "*/*")]
    public class MainActivity : MauiAppCompatActivity
    {
        protected override void OnCreate(Bundle? savedInstanceState)
        {
            base.OnCreate(savedInstanceState);
            if (savedInstanceState is null) AndroidFiles.Receive(Intent);
        }

        protected override void OnNewIntent(Intent? intent)
        {
            base.OnNewIntent(intent);
            AndroidFiles.Receive(intent);
        }
    }
}
