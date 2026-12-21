#if DEBUG
namespace EasyNetdisk.Client;

// Exercises the actual content views without touching the user's secure store or cloud account.
public partial class MainPage
{
    async Task SmokeAsync()
    {
        var root = Environment.GetEnvironmentVariable("Disk__Root")!;
        var log = Path.Combine(root, "ui-smoke.txt");
        void Record(string message) => File.AppendAllText(log, message + Environment.NewLine);
        try
        {
            await Task.Delay(900);
            Record($"Viewport {Width} × {Height}");
            var local = new DiskClient("http://127.0.0.1:43629");
            var session = await local.RegisterAsync("ui" + Guid.NewGuid().ToString("N"), Guid.NewGuid().ToString());
            var dir = await local.CreateFolderAsync("临时测试");
            await Enter(local, new UserInfo(session.UserId, session.Username));
            if (left.Page?.Items.Single().Id != dir.Id) throw new Exception("Root list");
            Actions(left, left.Page.Items.Single());
            await Task.Delay(450);
            if (Sheet.Width < 180 || Sheet.Height < 80) throw new Exception("Sheet layout");
            Record($"PASS login, file list and action sheet {Sheet.Width} × {Sheet.Height}");
            Close();
            wide = dual = true;
            right.Tiles = true;
            right.Path.Add(dir);
            ShellView();
            await RefreshBoth();
            if (right.Page?.Total != 0) throw new Exception("Split pane");
            Record("PASS split pane");
            await local.DeleteAsync(dir.Id);
            foreach (bool desktop in new[]{true,false})
            {
                wide = desktop;
                foreach (int index in new[]{1,2,3,0})
                {
                    tab = index;
                    ShellView();
                    await RefreshBoth();
                    await Task.Delay(240);
                    if (body.Height < 100 || body.Width < 175) throw new Exception("Body layout");
                    if (tab == 2 && trash.Page?.Total != 1) throw new Exception("Trash");
                }
                Record("PASS tasks, trash, profile, files, wide=" + wide);
            }
            Record("PASS UI");
        }
        catch (Exception ex) { Record(ex.ToString()); }
        finally { Application.Current!.Quit(); }
    }
}
#endif
