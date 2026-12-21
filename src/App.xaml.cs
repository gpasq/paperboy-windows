using System;
using System.Threading;
using System.Windows;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace Paperboy;

public partial class App : Application
{
    const string InstanceName = "Paperboy.SingleInstance";
    const string ShowEventName = "Paperboy.ShowPopup";

    Mutex? mutex;
    EventWaitHandle? showEvent;
    Forms.NotifyIcon? tray;
    MainWindow? popup;
    WallpaperStore? store;
    Updater? updater;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Only one copy in the tray; launching it again opens the existing popup.
        mutex = new Mutex(true, InstanceName, out var first);
        if (!first)
        {
            if (EventWaitHandle.TryOpenExisting(ShowEventName, out var other)) other.Set();
            Shutdown();
            return;
        }
        showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        new Thread(() =>
        {
            while (showEvent.WaitOne()) Dispatcher.BeginInvoke(() => popup?.ShowPopup());
        }) { IsBackground = true }.Start();

        Theme.Apply(Resources);
        SystemEvents.UserPreferenceChanged += (_, args) =>
        {
            if (args.Category is UserPreferenceCategory.General or UserPreferenceCategory.Color or UserPreferenceCategory.VisualStyle)
                Dispatcher.BeginInvoke(() => Theme.Apply(Resources));
        };

        store = new WallpaperStore();
        updater = new Updater(Quit);
        popup = new MainWindow(store, updater);

        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Open Paperboy", null, (_, _) => popup.ShowPopup());
        menu.Items.Add("Refresh", null, async (_, _) => await store.RefreshAsync());
        var updateItem = menu.Items.Add("Check for Updates…", null, (_, _) => popup.ShowUpdates());
        menu.Opening += (_, _) =>
        {
            updateItem.Text = updater.Available is { } u ? $"Update to {u.DisplayVersion}…" : "Check for Updates…";
            updateItem.Enabled = !updater.IsInstalling;
        };
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Quit Paperboy", null, (_, _) => Quit());

        tray = new Forms.NotifyIcon
        {
            Icon = LoadTrayIcon(),
            Text = "Paperboy",
            ContextMenuStrip = menu,
            Visible = true,
        };
        tray.MouseUp += (_, args) =>
        {
            if (args.Button == Forms.MouseButtons.Left) popup.Toggle();
        };

        // A new version found in the background: say so once, and open the popup's Install banner on click.
        updater.Found += update =>
        {
            tray.BalloonTipTitle = $"Paperboy {update.DisplayVersion} is available";
            tray.BalloonTipText = "Click to install it.";
            tray.BalloonTipIcon = Forms.ToolTipIcon.None;
            tray.ShowBalloonTip(10000);
        };
        tray.BalloonTipClicked += (_, _) => popup.ShowPopup();

        store.Start();
        updater.Start();
    }

    static System.Drawing.Icon LoadTrayIcon()
    {
        var info = GetResourceStream(new Uri("pack://application:,,,/Resources/AppIcon.ico"));
        using var stream = info!.Stream;
        return new System.Drawing.Icon(stream, Forms.SystemInformation.SmallIconSize);
    }

    public void Quit()
    {
        if (tray != null)
        {
            tray.Visible = false;
            tray.Dispose();
        }
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        mutex?.Dispose();
        base.OnExit(e);
    }
}
