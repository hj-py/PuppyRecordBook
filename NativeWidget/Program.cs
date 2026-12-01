using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Text;
using System.IO;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;

static class Program
{
    static System.Threading.Mutex? singleInstanceMutex;
    const string SingleInstanceName = "PuppyRecordBook.NativeWidget.SingleInstance";
    const string ShowWindowEventName = "PuppyRecordBook.NativeWidget.ShowWindow";

    [STAThread]
    static void Main(string[] args)
    {
        if (args.Contains("--self-test"))
        {
            try { NativeSyncTests.Run(); }
            catch (Exception error) { Console.WriteLine("Native tests failed: " + error.Message); Environment.ExitCode = 1; }
            return;
        }
        if (args.Length == 2 && args[0] == "--google-emulator-test") { GoogleEmulatorTest.Run(args[1]); return; }
        if (args.Length == 3 && args[0] == "--inspect-snapshots") { SyncDiagnostics.Run(args[1], args[2]); return; }
        if (args.Length == 4 && args[0] == "--prepare-copy") { SyncDiagnostics.Run(args[1], args[2], args[3]); return; }
        try
        {
            singleInstanceMutex = new System.Threading.Mutex(true, SingleInstanceName, out var createdNew);
            if (!createdNew)
            {
                using var showWindowEvent = new System.Threading.EventWaitHandle(false, System.Threading.EventResetMode.AutoReset, ShowWindowEventName);
                showWindowEvent.Set();
                return;
            }

            Application.SetHighDpiMode(HighDpiMode.SystemAware);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new WidgetForm(ShowWindowEventName));
        }
        catch (Exception ex)
        {
            LogStartupCrash(ex);
            try
            {
                MessageBox.Show(
                    "Puppy Quick Log could not start. I saved a crash log in AppData\\PuppyRecordBook.",
                    "Puppy Quick Log",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
            }
            catch
            {
                // Nothing else can be shown if Windows Forms itself failed.
            }
        }
    }

    static void LogStartupCrash(Exception ex)
    {
        try
        {
            var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PuppyRecordBook");
            Directory.CreateDirectory(folder);
            var crashPath = Path.Combine(folder, $"native-widget-crash-{DateTime.Now:yyyyMMdd-HHmmss}.txt");
            File.WriteAllText(crashPath, ex.ToString());
        }
        catch
        {
        }
    }
}

public class WidgetForm : Form
{
    readonly AppState state;
    readonly string statePath;
    readonly Label title = new();
    readonly Label status = new();
    readonly Label summary = new();
    readonly Label feedingPlanText = new();
    readonly CheckBox feedingPlanToggle = new();
    FlowLayoutPanel? feedingPlanCard;
    readonly FlowLayoutPanel mainPanel = new();
    readonly FlowLayoutPanel quickButtons = new();
    readonly FlowLayoutPanel recordsPanel = new();
    readonly Button syncButton = new();
    readonly Button settingsButton = new();
    readonly NotifyIcon trayIcon = new();
    readonly Timer renderTimer = new();
    readonly Timer pullTimer = new();
    readonly Timer syncDebounceTimer = new();
    readonly Timer reminderTimer = new();
    readonly Timer showWindowTimer = new();
    readonly Dictionary<string, Button> actionButtons = new();
    readonly HttpClient http = new(CreateFirebaseHttpHandler()) { Timeout = TimeSpan.FromSeconds(20) };
    readonly System.Threading.EventWaitHandle showWindowEvent;
    readonly FirebaseTokenSession tokenSession;
    string lastRecordSignature = "";
    string lastVetReminderKey = "";
    DateTime renderedDay = DateTime.Today;
    int lastPayloadEstimate;
    bool pendingPush;
    bool syncInProgress;
    bool pullInProgress;
    bool localSaveFailure;
    int localChangeRevision;
    int retryDelaySeconds = 15;
    DateTime nextRetryAt = DateTime.MinValue;
    DateTime nextPullAt = DateTime.MinValue;
    DateTime lastPullStartedAt = DateTime.MinValue;
    string lastRemoteVersion = "";
    int pullFailureCount;
    string joinedBook = "";
    bool googleSignInProgress;

    readonly Dictionary<string, TypeInfo> types = new()
    {
        ["pee"] = new("Pee", "P", Color.FromArgb(127, 166, 184)),
        ["poop"] = new("Poop", "P", Color.FromArgb(123, 95, 69)),
        ["walk"] = new("Walk", "W", Color.FromArgb(97, 120, 97)),
        ["play"] = new("Play", "Pl", Color.FromArgb(214, 138, 106)),
        ["sleep"] = new("Sleep", "S", Color.FromArgb(111, 120, 150)),
        ["train"] = new("Train", "T", Color.FromArgb(129, 112, 68)),
        ["food"] = new("Food", "F", Color.FromArgb(214, 155, 65)),
        ["snack"] = new("Snack", "Sn", Color.FromArgb(214, 155, 65)),
        ["water"] = new("Water", "Wa", Color.FromArgb(87, 153, 173)),
        ["box"] = new("Box", "B", Color.FromArgb(138, 119, 104)),
        ["tooth"] = new("Brush teeth", "Bt", Color.FromArgb(111, 143, 180)),
        ["vaccine"] = new("Vet", "Vet", Color.FromArgb(79, 111, 147)),
    };

    readonly HashSet<string> timedTypes = new() { "walk", "play", "sleep", "train", "box" };
    readonly string[] quickActionTypes = { "pee", "poop", "walk", "food", "snack", "tooth" };

    public WidgetForm(string showWindowEventName)
    {
        tokenSession = new FirebaseTokenSession(http, vault: new FirebaseCredentialVault(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PuppyRecordBook")));
        showWindowEvent = new System.Threading.EventWaitHandle(false, System.Threading.EventResetMode.AutoReset, showWindowEventName);
        var root = AppDomain.CurrentDomain.BaseDirectory;
        statePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PuppyRecordBook", "native-widget-state.json");
        Directory.CreateDirectory(Path.GetDirectoryName(statePath)!);
        state = AppState.Load(statePath);
        pendingPush = state.Sync.PendingPush;
        CopyIconIfNeeded(root);
        BuildUi(root);
        Render();
        _ = pendingPush ? SyncNow() : PullQuietly();

        renderTimer.Interval = 1000;
        renderTimer.Tick += (_, _) =>
        {
            if (state.ActiveSessions.Count > 0 || renderedDay != DateTime.Today) Render();
        };
        renderTimer.Start();

        syncDebounceTimer.Interval = 250;
        syncDebounceTimer.Tick += async (_, _) =>
        {
            syncDebounceTimer.Stop();
            if (pendingPush) await SyncNow();
        };

        pullTimer.Interval = 1000;
        pullTimer.Tick += async (_, _) =>
        {
            if (pendingPush && DateTime.UtcNow >= nextRetryAt) await SyncNow();
            else if (!pendingPush && DateTime.UtcNow >= nextPullAt) await PullQuietly();
        };
        pullTimer.Start();

        reminderTimer.Interval = 30000;
        reminderTimer.Tick += (_, _) => ShowDueVetReminder();
        reminderTimer.Start();

        showWindowTimer.Interval = 500;
        showWindowTimer.Tick += (_, _) =>
        {
            if (showWindowEvent.WaitOne(0))
            {
                RestoreFromTray();
            }
        };
        showWindowTimer.Start();
        Activated += async (_, _) =>
        {
            if (!pendingPush && DateTime.UtcNow - lastPullStartedAt >= TimeSpan.FromSeconds(5)) await PullQuietly();
        };
    }

    void BuildUi(string root)
    {
        Text = "Puppy Quick Log v35";
        ClientSize = new Size(340, 540);
        MinimumSize = new Size(340, 540);
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.Manual;
        Location = new Point(40, 40);
        BackColor = Color.FromArgb(247, 243, 234);
        Font = AppFont(9F);
        Icon = File.Exists(Path.Combine(root, "leo-widget.ico")) ? new Icon(Path.Combine(root, "leo-widget.ico")) : Icon;
        TopMost = true;

        trayIcon.Icon = Icon;
        trayIcon.Text = "Puppy Quick Log";
        trayIcon.Visible = true;
        trayIcon.DoubleClick += (_, _) => RestoreFromTray();
        trayIcon.ContextMenuStrip = new ContextMenuStrip();
        trayIcon.ContextMenuStrip.Items.Add("Open", null, (_, _) => RestoreFromTray());
        trayIcon.ContextMenuStrip.Items.Add("Sync", null, async (_, _) => await SyncNow());
        trayIcon.ContextMenuStrip.Items.Add("Settings", null, (_, _) => ShowSettingsDialog());
        trayIcon.ContextMenuStrip.Items.Add("Exit", null, (_, _) =>
        {
            trayIcon.Visible = false;
            Application.Exit();
        });

        Resize += (_, _) =>
        {
            if (WindowState == FormWindowState.Minimized)
            {
                Hide();
                trayIcon.ShowBalloonTip(1200, "Puppy Quick Log", "Still running here.", ToolTipIcon.Info);
            }
        };

        mainPanel.Dock = DockStyle.Fill;
        mainPanel.FlowDirection = FlowDirection.TopDown;
        mainPanel.WrapContents = false;
        mainPanel.Padding = new Padding(12, 10, 8, 10);
        mainPanel.AutoScroll = true;
        Controls.Add(mainPanel);

        var header = new TableLayoutPanel { ColumnCount = 3, Width = 294, Height = 66, Margin = new Padding(0) };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 178));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 62));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 54));
        var eyebrow = new Label { Text = "PUPPY BOOK v35", ForeColor = Color.FromArgb(117, 111, 100), Font = AppFont(8F, FontStyle.Bold), AutoSize = false, Width = 170, Height = 18 };
        title.Font = AppFont(17F, FontStyle.Bold);
        title.AutoSize = false;
        title.Width = 170;
        title.Height = 34;
        title.AutoEllipsis = true;
        var titleStack = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, Width = 172, Height = 58, WrapContents = false };
        titleStack.Controls.Add(eyebrow);
        titleStack.Controls.Add(title);
        syncButton.Text = "Sync";
        syncButton.Height = 32;
        syncButton.Width = 56;
        syncButton.BackColor = Color.FromArgb(37, 35, 31);
        syncButton.ForeColor = Color.White;
        syncButton.Font = AppFont(8.5F, FontStyle.Bold);
        syncButton.FlatStyle = FlatStyle.Flat;
        syncButton.Click += async (_, _) => await SyncNow();
        settingsButton.Text = "Set";
        settingsButton.Height = 32;
        settingsButton.Width = 48;
        settingsButton.BackColor = Color.FromArgb(232, 223, 207);
        settingsButton.ForeColor = Color.FromArgb(37, 35, 31);
        settingsButton.Font = AppFont(8F, FontStyle.Bold);
        settingsButton.FlatStyle = FlatStyle.Flat;
        settingsButton.Click += (_, _) => ShowSettingsDialog();
        header.Controls.Add(titleStack, 0, 0);
        header.Controls.Add(syncButton, 1, 0);
        header.Controls.Add(settingsButton, 2, 0);
        mainPanel.Controls.Add(header);

        var overview = Card();
        status.Text = "Overview of the day";
        status.Font = AppFont(9F, FontStyle.Bold);
        status.AutoSize = false;
        status.Size = new Size(258, status.Font.Height + 5);
        status.AutoEllipsis = true;
        summary.AutoSize = true;
        summary.ForeColor = Color.FromArgb(117, 111, 100);
        overview.Controls.Add(status);
        overview.Controls.Add(summary);
        mainPanel.Controls.Add(overview);

        feedingPlanCard = Card();
        feedingPlanCard.BackColor = Color.FromArgb(241, 246, 239);
        var feedingPlanHeader = new TableLayoutPanel { ColumnCount = 2, Width = 258, Height = 24, Margin = new Padding(0) };
        feedingPlanHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        feedingPlanHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 70));
        feedingPlanHeader.Controls.Add(new Label { Text = "Feeding plan", Font = AppFont(9F, FontStyle.Bold), AutoSize = true }, 0, 0);
        feedingPlanToggle.Text = "Show";
        feedingPlanToggle.Checked = state.ShowFeedingPlan;
        feedingPlanToggle.AutoSize = true;
        feedingPlanToggle.Font = AppFont(8F, FontStyle.Bold);
        feedingPlanToggle.ForeColor = Color.FromArgb(64, 83, 63);
        feedingPlanToggle.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        feedingPlanToggle.CheckedChanged += (_, _) =>
        {
            state.ShowFeedingPlan = feedingPlanToggle.Checked;
            feedingPlanText.Visible = state.ShowFeedingPlan;
            Save();
        };
        feedingPlanHeader.Controls.Add(feedingPlanToggle, 1, 0);
        feedingPlanCard.Controls.Add(feedingPlanHeader);
        feedingPlanText.AutoSize = true;
        feedingPlanText.MaximumSize = new Size(258, 0);
        feedingPlanText.ForeColor = Color.FromArgb(64, 83, 63);
        feedingPlanText.Font = AppFont(8F, FontStyle.Bold);
        feedingPlanCard.Controls.Add(feedingPlanText);
        mainPanel.Controls.Add(feedingPlanCard);

        quickButtons.Width = 274;
        quickButtons.AutoSize = true;
        quickButtons.WrapContents = true;
        quickButtons.Padding = new Padding(0);
        var quickCard = Card();
        quickCard.Controls.Add(quickButtons);
        mainPanel.Controls.Add(quickCard);

        foreach (var key in quickActionTypes)
        {
            AddQuickActionButton(key);
        }

        var recordsCard = Card();
        var today = new Label { Text = "Today", Font = AppFont(9F, FontStyle.Bold), AutoSize = true };
        recordsPanel.AutoSize = true;
        recordsPanel.FlowDirection = FlowDirection.TopDown;
        recordsPanel.WrapContents = false;
        recordsPanel.Dock = DockStyle.Top;
        recordsCard.Controls.Add(today);
        recordsCard.Controls.Add(recordsPanel);
        mainPanel.Controls.Add(recordsCard);

    }

    void AddQuickActionButton(string key)
    {
        if (actionButtons.ContainsKey(key) || !types.ContainsKey(key)) return;
        var button = new Button
        {
            Text = types[key].Label,
            Width = 85,
            Height = 36,
            Margin = new Padding(3),
            Font = AppFont(9F, FontStyle.Bold),
            BackColor = key == "food" || key == "snack" ? Color.FromArgb(255, 245, 223) : key == "water" ? Color.FromArgb(232, 245, 248) : Color.FromArgb(255, 253, 248),
            FlatStyle = FlatStyle.Flat,
        };
        button.FlatAppearance.BorderColor = Color.FromArgb(222, 214, 199);
        button.Click += async (_, _) => await HandleQuickAction(key);
        actionButtons[key] = button;
        quickButtons.Controls.Add(button);
    }

    FlowLayoutPanel Card() => new()
    {
        FlowDirection = FlowDirection.TopDown,
        WrapContents = false,
        AutoSize = true,
        Width = 294,
        Padding = new Padding(9),
        Margin = new Padding(0, 10, 0, 0),
        BackColor = Color.FromArgb(251, 247, 239),
    };

    Font AppFont(float size, FontStyle style = FontStyle.Regular)
    {
        using var fonts = new InstalledFontCollection();
        var family = fonts.Families.Any(item => string.Equals(item.Name, "Noto Sans", StringComparison.OrdinalIgnoreCase))
            ? "Noto Sans"
            : "Segoe UI";
        return new Font(family, size, style);
    }

    void ShowSettingsDialog()
    {
        var wasTopMost = TopMost;
        TopMost = false;
        using var dialog = new Form
        {
            Text = "Settings",
            ClientSize = new Size(360, 500),
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            MinimizeBox = false,
            StartPosition = FormStartPosition.CenterParent,
            BackColor = Color.FromArgb(247, 243, 234),
            Font = AppFont(9F),
            Icon = Icon,
            TopMost = true,
        };

        var panel = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            Padding = new Padding(14),
            AutoScroll = true,
        };
        dialog.Controls.Add(panel);

        var accountLabel = new Label { AutoSize = true, MaximumSize = new Size(320, 0), Text = tokenSession.IsGoogle ? tokenSession.UserEmail : state.Sync.AuthPaused ? "Signed out" : "Not signed in" };
        var googleButton = new Button { Text = "Continue with Google", Width = 220, Height = 38, FlatStyle = FlatStyle.Flat, BackColor = Color.White, Font = AppFont(9F, FontStyle.Bold) };
        var googleIcon = Path.Combine(AppContext.BaseDirectory, "google-g.png");
        if (File.Exists(googleIcon)) { using var logo = Image.FromFile(googleIcon); googleButton.Image = new Bitmap(logo, new Size(20, 20)); googleButton.TextImageRelation = TextImageRelation.ImageBeforeText; }
        dialog.FormClosed += (_, _) => googleButton.Image?.Dispose();
        var signOutButton = new Button { Text = "Sign out", Width = 90, Height = 32, Visible = tokenSession.IsGoogle, FlatStyle = FlatStyle.Flat };
        panel.Controls.Add(accountLabel); panel.Controls.Add(googleButton); panel.Controls.Add(signOutButton);

        var snackBox = new TextBox
        {
            Width = 320,
            Height = 92,
            Text = FormatSnackSettings(state.FoodSettings),
            PlaceholderText = "Dental stick | 1 stick\r\nTraining treat | 10g\r\nCarrot | 20g",
            Multiline = true,
        };
        var feedingPlanBox = new TextBox
        {
            Width = 320,
            Height = 72,
            Text = state.FoodSettings.PlanNotice,
            PlaceholderText = "Morning: 50g Food 1 + 30g Food 2",
            Multiline = true,
        };
        var savedSnackText = snackBox.Text; var savedPlanText = feedingPlanBox.Text;
        void SaveDialogEdits()
        {
            SaveSettings(snackText: snackBox.Text == savedSnackText ? null : snackBox.Text,
                feedingPlanTextValue: feedingPlanBox.Text == savedPlanText ? null : feedingPlanBox.Text);
            savedSnackText = snackBox.Text; savedPlanText = feedingPlanBox.Text;
        }
        googleButton.Click += async (_, _) =>
        {
            if (syncInProgress || pullInProgress || googleSignInProgress) { status.Text = "Sync is finishing. Try Google sign-in again in a moment."; return; }
            SaveDialogEdits();
            if (localSaveFailure) return;
            googleButton.Enabled = false;
            var previousTopMost = dialog.TopMost; dialog.TopMost = false;
            try { await SignInGoogle(dialog); }
            finally { dialog.TopMost = previousTopMost; googleButton.Enabled = true; accountLabel.Text = tokenSession.IsGoogle ? tokenSession.UserEmail : "Not signed in"; signOutButton.Visible = tokenSession.IsGoogle; }
        };
        signOutButton.Click += (_, _) =>
        {
            if (syncInProgress || pullInProgress || googleSignInProgress) { status.Text = "Sync is finishing. Try signing out again in a moment."; return; }
            try { tokenSession.SignOut(FirebaseConfig.Parse(state.Sync.FirebaseConfig)); state.Sync.AuthPaused = true; Save(); accountLabel.Text = "Signed out"; signOutButton.Visible = false; status.Text = "Signed out. Local records are kept; cloud sync is paused."; }
            catch (Exception error) { status.Text = "Sign-out failed: " + error.Message; }
        };

        panel.Controls.Add(new Label { Text = "Snack list and default amounts", AutoSize = true, Font = AppFont(8F, FontStyle.Bold), ForeColor = Color.FromArgb(117, 111, 100), Margin = new Padding(0, 12, 0, 0) });
        panel.Controls.Add(snackBox);

        panel.Controls.Add(new Label { Text = "Feeding plan notice", AutoSize = true, Font = AppFont(8F, FontStyle.Bold), ForeColor = Color.FromArgb(117, 111, 100), Margin = new Padding(0, 12, 0, 0) });
        panel.Controls.Add(feedingPlanBox);

        var save = new Button
        {
            Text = "Save",
            Width = 80,
            Height = 32,
            BackColor = Color.FromArgb(97, 120, 97),
            ForeColor = Color.White,
            Font = AppFont(9F, FontStyle.Bold),
            FlatStyle = FlatStyle.Flat,
            Margin = new Padding(240, 12, 0, 0),
        };
        save.Click += (_, _) =>
        {
            SaveDialogEdits();
            dialog.Close();
        };
        panel.Controls.Add(save);

        try
        {
            dialog.ShowDialog(this);
            SaveDialogEdits();
            if (pendingPush) _ = SyncNow();
        }
        finally
        {
            TopMost = wasTopMost;
            Activate();
        }
    }

    async Task HandleQuickAction(string type)
    {
        var changed = true;
        if (timedTypes.Contains(type)) ToggleTimed(type);
        else if (type == "food") RecordFood();
        else if (type == "snack") changed = RecordSnack();
        else if (type == "water") AddQuickRecord("water", "Water", "");
        else AddQuickRecord(type, "", "");
        if (!changed) return;
        QueuePendingSync(250);
        Render();
        await Task.CompletedTask;
    }

    async Task SignInGoogle(Form owner)
    {
        if (googleSignInProgress || syncInProgress || pullInProgress) return;
        googleSignInProgress = true;
        using var cancellation = new System.Threading.CancellationTokenSource();
        using var progress = new Form { Text = "Google sign-in", ClientSize = new Size(340, 180), StartPosition = FormStartPosition.CenterParent, FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false, Font = AppFont(9F), Icon = Icon };
        var message = new Label { Text = "Preparing Google sign-in...", AutoSize = false, Location = new Point(18, 18), Size = new Size(304, 95) };
        var cancel = new Button { Text = "Cancel", Location = new Point(230, 126), Size = new Size(90, 32) };
        cancel.Click += (_, _) => cancellation.Cancel();
        progress.FormClosing += (_, _) => cancellation.Cancel();
        progress.Controls.Add(message); progress.Controls.Add(cancel); progress.Show(owner);
        try
        {
            await EnsureHostedConfiguration();
            var code = state.Sync.Code; var configText = state.Sync.FirebaseConfig;
            var config = FirebaseConfig.Parse(configText);
            var credential = await new DesktopGoogleSignIn(http).Run(config, code, verification => message.Text = "Finish signing in in your browser.\n\nMatching code: " + verification, cancellation.Token);
            EnsureSyncTarget(code, configText);
            tokenSession.UseGoogleCredential(config, credential);
            if (string.IsNullOrEmpty(code)) state.Sync.Code = credential.BookCode;
            state.Sync.AuthPaused = false; joinedBook = ""; lastRemoteVersion = ""; nextPullAt = DateTime.MinValue; nextRetryAt = DateTime.MinValue;
            if (!Save()) return;
            status.Text = "Signed in as " + credential.Email + ". Your existing puppy book is kept.";
        }
        catch (OperationCanceledException) { status.Text = "Google sign-in cancelled. Your data and current connection were kept."; }
        catch (Exception error) { status.Text = "Google sign-in failed: " + error.Message; }
        finally { googleSignInProgress = false; progress.Close(); }
        if (!state.Sync.AuthPaused) { if (pendingPush) await SyncNow(); else await PullQuietly(); }
    }

    async Task EnsureHostedConfiguration()
    {
        if (!string.IsNullOrWhiteSpace(state.Sync.FirebaseConfig)) return;
        var json = await http.GetStringAsync("https://puppy-record-book-hjpy.web.app/__/firebase/init.json");
        var config = FirebaseConfig.Parse(json);
        if (config.ProjectId != "puppy-record-book-hjpy" || string.IsNullOrEmpty(config.ApiKey))
            throw new InvalidOperationException("The app service could not be verified. Your local records were kept.");
        using var document = JsonDocument.Parse(json);
        var options = (Dictionary<string, object?>)JsonElementToObject(document.RootElement)!;
        options["bookAccess"] = "invitation-v1";
        state.Sync.FirebaseConfig = JsonSerializer.Serialize(options);
        if (!Save()) throw new IOException("The connection could not be saved locally. Keep this window open.");
    }

    void ToggleTimed(string type)
    {
        var now = DateTime.Now;
        if (!state.ActiveSessions.TryGetValue(type, out var session))
        {
            state.ActiveSessions[type] = new ActiveSession { Id = CreateId(), Type = type, Start = now, UpdatedAt = now };
            status.Text = $"{types[type].Label} started.";
            return;
        }
        var minutes = Math.Max(1, (int)Math.Round((now - session.Start).TotalMinutes));
        state.StoppedSessionIds.Add(session.Id);
        state.ActiveSessions.Remove(type);
        AddRecord(session.Start.ToString("yyyy-MM-dd"), new PuppyRecord
        {
            Id = $"session-{session.Id}",
            UpdatedAt = DateTime.UtcNow.ToString("O"),
            Type = type,
            Time = session.Start.ToString("HH:mm"),
            StartTime = session.Start.ToString("HH:mm"),
            EndTime = now.ToString("HH:mm"),
            DurationMinutes = minutes,
            Amount = $"{minutes} min",
        });
        status.Text = $"{types[type].Label} stopped. {FormatDuration(minutes)} saved.";
    }

    void RecordFood()
    {
        var nowMinutes = DateTime.Now.Hour * 60 + DateTime.Now.Minute;
        var meals = new[]
        {
            ("Morning", state.FoodTimes.Morning, state.FoodSettings.Amounts.Morning, state.FoodSettings.SecondAmounts.Morning),
            ("Afternoon", state.FoodTimes.Afternoon, state.FoodSettings.Amounts.Afternoon, state.FoodSettings.SecondAmounts.Afternoon),
            ("Evening", state.FoodTimes.Evening, state.FoodSettings.Amounts.Evening, state.FoodSettings.SecondAmounts.Evening),
        }.Where(meal => !string.IsNullOrWhiteSpace(meal.Item2)).ToList();
        var meal = meals.Count == 0 ? ("Food", "", "", "") : meals.OrderBy(item => Math.Abs(MinutesOfDay(item.Item2) - nowMinutes)).First();
        var components = new List<FoodComponent>();
        if (!string.IsNullOrWhiteSpace(meal.Item3)) components.Add(new FoodComponent { Name = string.IsNullOrWhiteSpace(state.FoodSettings.Type) ? "Food 1" : state.FoodSettings.Type, Amount = meal.Item3 });
        if (!string.IsNullOrWhiteSpace(meal.Item4)) components.Add(new FoodComponent { Name = string.IsNullOrWhiteSpace(state.FoodSettings.Type2) ? "Food 2" : state.FoodSettings.Type2, Amount = meal.Item4 });
        var totalGrams = components.Sum(component => ParseAmount(component.Amount, "g"));
        var amount = totalGrams > 0 ? RecordEditing.FormatGrams(totalGrams) : string.Join(" + ", components.Select(component => component.Amount));
        if (string.IsNullOrWhiteSpace(amount)) amount = "Food";
        var mixture = string.Join(" + ", components.Select(component => $"{component.Amount} {component.Name}".Trim()));
        var note = string.Join(" - ", new[] { mixture, meal.Item1 }.Where(value => !string.IsNullOrWhiteSpace(value)));
        AddQuickRecord("food", amount, note, "food", foodComponents: components);
    }

    bool RecordSnack()
    {
        var snacks = NormalizeSnacks(state.FoodSettings.Snacks);
        if (snacks.Count == 0)
        {
            status.Text = "Add a snack and its default amount in Settings first.";
            return false;
        }
        var wasTopMost = TopMost;
        TopMost = false;
        var saved = false;
        using var dialog = new Form
        {
            Text = "Snack",
            ClientSize = new Size(300, 100),
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            MinimizeBox = false,
            StartPosition = FormStartPosition.CenterParent,
            BackColor = Color.FromArgb(247, 243, 234),
            Font = AppFont(9F),
            Icon = Icon,
            TopMost = true,
        };
        var panel = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(14) };
        dialog.Controls.Add(panel);
        var snackSelect = new ComboBox { Width = 250, Height = 30, DropDownStyle = ComboBoxStyle.DropDownList };
        snackSelect.Items.Add("Choose snack");
        snackSelect.Items.AddRange(snacks.Cast<object>().ToArray());
        snackSelect.SelectedIndex = 0;
        snackSelect.SelectedIndexChanged += (_, _) =>
        {
            if (snackSelect.SelectedIndex <= 0) return;
            var snackName = Convert.ToString(snackSelect.SelectedItem) ?? "";
            var amount = GetSnackDefaultAmount(state.FoodSettings, snackName);
            AddQuickRecord("food", amount, "", "snack", snackName);
            status.Text = "Snack saved.";
            saved = true;
            dialog.Close();
        };
        panel.Controls.Add(new Label { Text = "Snack", AutoSize = true, Font = AppFont(8F, FontStyle.Bold), ForeColor = Color.FromArgb(117, 111, 100) });
        panel.Controls.Add(snackSelect);
        try
        {
            dialog.ShowDialog(this);
        }
        finally
        {
            TopMost = wasTopMost;
            Activate();
        }
        return saved;
    }

    void AddQuickRecord(string type, string amount, string note, string foodKind = "", string snackName = "", List<FoodComponent>? foodComponents = null)
    {
        AddRecord(DateTime.Now.ToString("yyyy-MM-dd"), new PuppyRecord { Id = CreateId(), Type = type, Time = DateTime.Now.ToString("HH:mm"), Amount = amount, Note = note, FoodKind = foodKind, SnackName = snackName, FoodComponents = foodComponents ?? new List<FoodComponent>() });
        status.Text = $"{types[type].Label} saved.";
    }

    void AddRecord(string date, PuppyRecord record)
    {
        if (string.IsNullOrWhiteSpace(record.UpdatedAt)) record.UpdatedAt = DateTime.UtcNow.ToString("O");
        if (!state.Records.ContainsKey(date)) state.Records[date] = new List<PuppyRecord>();
        state.Records[date].Add(record);
    }

    void Render()
    {
        renderedDay = DateTime.Today;
        title.Text = string.IsNullOrWhiteSpace(state.Profile.Name) ? "Puppy" : state.Profile.Name;
        var feedingPlan = FeedingPlanSummary();
        feedingPlanText.Text = feedingPlan;
        feedingPlanText.Visible = state.ShowFeedingPlan;
        if (feedingPlanCard != null) feedingPlanCard.Visible = feedingPlan.Length > 0;
        var todayKey = DateTime.Now.ToString("yyyy-MM-dd");
        var records = state.Records.TryGetValue(todayKey, out var list) ? list.OrderByDescending(record => record.Time).ToList() : new List<PuppyRecord>();
        var foodRecords = records.Where(record => record.Type == "food").ToList();
        summary.Text = $"{records.Count(r => r.Type == "pee")} pee, {records.Count(r => r.Type == "poop")} poop, {FoodProgress(foodRecords)}";
        foreach (var type in state.ActiveSessions.Keys.Where(type => timedTypes.Contains(type)).ToList())
        {
            AddQuickActionButton(type);
        }
        foreach (var type in actionButtons.Keys.Where(type => !quickActionTypes.Contains(type) && !state.ActiveSessions.ContainsKey(type)).ToList())
        {
            quickButtons.Controls.Remove(actionButtons[type]);
            actionButtons.Remove(type);
        }
        foreach (var (key, button) in actionButtons)
        {
            if (state.ActiveSessions.TryGetValue(key, out var session))
            {
                button.Text = $"Stop {types[key].Label}\n{Elapsed(session.Start)}";
                button.BackColor = Color.FromArgb(97, 120, 97);
                button.ForeColor = Color.White;
            }
            else
            {
                button.Text = types[key].Label;
                button.ForeColor = Color.FromArgb(37, 35, 31);
                button.BackColor = key == "food" || key == "snack" ? Color.FromArgb(255, 245, 223) : key == "water" ? Color.FromArgb(232, 245, 248) : Color.FromArgb(255, 253, 248);
            }
        }
        var recordSignature = string.Join("|", records.Take(10).Select(record => $"{record.Id}:{record.Type}:{record.Time}:{record.Amount}:{record.Note}:{record.DurationMinutes}:{record.StartTime}:{record.EndTime}:{record.ReminderMinutes}:{record.FoodKind}:{record.SnackName}:{record.Accident}:{record.AbnormalPoop}"));
        if (recordSignature == lastRecordSignature)
        {
            return;
        }
        lastRecordSignature = recordSignature;
        var scrollPosition = mainPanel.AutoScrollPosition;
        recordsPanel.Controls.Clear();
        foreach (var record in records.Take(10))
        {
            recordsPanel.Controls.Add(RecordRow(todayKey, record));
        }
        mainPanel.AutoScrollPosition = new Point(Math.Abs(scrollPosition.X), Math.Abs(scrollPosition.Y));
    }

    Control RecordRow(string dateKey, PuppyRecord record)
    {
        var info = types.ContainsKey(record.Type) ? types[record.Type] : new TypeInfo(record.Type, "?", Color.Gray);
        var panel = new TableLayoutPanel { Width = 270, Height = 50, ColumnCount = 3, Margin = new Padding(0, 6, 0, 0), BackColor = Color.FromArgb(255, 253, 248) };
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 36));
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 46));
        var icon = new Label { Text = info.Icon, BackColor = info.Color, ForeColor = Color.White, Width = 28, Height = 28, TextAlign = ContentAlignment.MiddleCenter, Font = AppFont(8F, FontStyle.Bold), Margin = new Padding(4, 8, 4, 4) };
        var text = new Label { AutoSize = true, MaximumSize = new Size(176, 0), Text = $"{info.Label} - {FormatTime(record.Time)}\n{RecordMeta(record)}", Font = AppFont(8F, FontStyle.Bold), Margin = new Padding(2, 6, 2, 2) };
        var edit = new Button
        {
            Text = "Edit",
            Width = 42,
            Height = 30,
            Margin = new Padding(2, 9, 2, 2),
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(232, 223, 207),
            ForeColor = Color.FromArgb(37, 35, 31),
            Font = AppFont(7.5F, FontStyle.Bold),
        };
        edit.Click += (_, _) => ShowEditRecordDialog(dateKey, record);
        panel.Controls.Add(icon, 0, 0);
        panel.Controls.Add(text, 1, 0);
        panel.Controls.Add(edit, 2, 0);
        return panel;
    }

    void ShowEditRecordDialog(string originalDateKey, PuppyRecord record)
    {
        var wasTopMost = TopMost;
        TopMost = false;
        using var dialog = new Form
        {
            Text = $"Edit {types.GetValueOrDefault(record.Type)?.Label ?? record.Type}",
            ClientSize = new Size(360, Math.Min(Screen.FromControl(this).WorkingArea.Height - 90, 430 + (record.Type == "food" && !IsSnack(record) && record.FoodComponents.Count > 1 ? record.FoodComponents.Count * 64 : 0))),
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            MinimizeBox = false,
            StartPosition = FormStartPosition.CenterParent,
            BackColor = Color.FromArgb(247, 243, 234),
            Font = AppFont(9F),
            Icon = Icon,
            TopMost = true,
            KeyPreview = true,
        };
        var form = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            Padding = new Padding(14),
            AutoScroll = true,
        };
        dialog.Controls.Add(form);

        var datePicker = new DateTimePicker { Width = 300, Format = DateTimePickerFormat.Short };
        if (DateTime.TryParse(originalDateKey, out var originalDate)) datePicker.Value = originalDate;
        var timePicker = new DateTimePicker { Width = 300, Format = DateTimePickerFormat.Custom, CustomFormat = "HH:mm", ShowUpDown = true };
        timePicker.Value = DateTime.Today.AddMinutes(MinutesOfDay(record.StartTime, record.Time));
        var endPicker = new DateTimePicker { Width = 300, Format = DateTimePickerFormat.Custom, CustomFormat = "HH:mm", ShowUpDown = true };
        var endMinutes = !string.IsNullOrWhiteSpace(record.EndTime)
            ? MinutesOfDay(record.EndTime)
            : (MinutesOfDay(record.StartTime, record.Time) + Math.Max(1, record.DurationMinutes)) % 1440;
        endPicker.Value = DateTime.Today.AddMinutes(endMinutes);
        var noteBox = new TextBox { Width = 300, Height = 70, Multiline = true, Text = record.Note ?? "", PlaceholderText = "Optional note" };
        var amountBox = new TextBox { Width = 300, Text = record.Amount ?? "", AccessibleName = "Amount" };
        var componentAmounts = new List<TextBox>();
        var mixedFood = record.Type == "food" && !IsSnack(record) && record.FoodComponents.Count > 1;
        var errorLabel = new Label { AutoSize = true, MaximumSize = new Size(300, 0), ForeColor = Color.FromArgb(160, 54, 43), Visible = false };
        var abnormalPoopBox = new CheckBox { Width = 300, Height = 28, Text = "Abnormal poop", Checked = record.AbnormalPoop, Font = AppFont(8F, FontStyle.Bold), ForeColor = Color.FromArgb(117, 111, 100), Margin = new Padding(0, 10, 0, 0) };

        form.Controls.Add(EditLabel("Date"));
        form.Controls.Add(datePicker);
        form.Controls.Add(EditLabel(timedTypes.Contains(record.Type) ? "Start time" : "Time"));
        form.Controls.Add(timePicker);
        if (timedTypes.Contains(record.Type))
        {
            form.Controls.Add(EditLabel("End time"));
            form.Controls.Add(endPicker);
        }
        else
        {
            form.Controls.Add(EditLabel(mixedFood ? "Total food (g)" : record.Type == "food" && !IsSnack(record) ? "Amount (g)" : "Amount / result"));
            amountBox.ReadOnly = mixedFood;
            form.Controls.Add(amountBox);
            if (mixedFood)
            {
                foreach (var component in record.FoodComponents)
                {
                    var label = EditLabel(component.Name + " (g)");
                    label.MaximumSize = new Size(300, 0);
                    form.Controls.Add(label);
                    var input = new TextBox { Width = 300, Text = component.Amount, AccessibleName = component.Name + " amount" };
                    componentAmounts.Add(input);
                    form.Controls.Add(input);
                    input.TextChanged += (_, _) =>
                    {
                        try
                        {
                            var values = componentAmounts.Select(box => RecordEditing.Grams(box.Text)).ToList();
                            amountBox.Text = values.Any(value => value.HasValue) ? RecordEditing.FormatGrams(values.Sum(value => value ?? 0)) : "";
                            errorLabel.Visible = false;
                        }
                        catch (ArgumentException ex) { errorLabel.Text = ex.Message; errorLabel.Visible = true; }
                    };
                }
            }
        }
        if (record.Type == "poop") form.Controls.Add(abnormalPoopBox);
        form.Controls.Add(EditLabel("Note"));
        form.Controls.Add(noteBox);
        form.Controls.Add(errorLabel);

        var actions = new FlowLayoutPanel { Width = 300, Height = 42, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Margin = new Padding(0, 12, 0, 0) };
        var delete = new Button { Text = "Delete", Width = 82, Height = 32, BackColor = Color.FromArgb(200, 111, 92), ForeColor = Color.White, Font = AppFont(8F, FontStyle.Bold), FlatStyle = FlatStyle.Flat, Margin = new Padding(0) };
        var cancel = new Button { Text = "Cancel", Width = 82, Height = 32, DialogResult = DialogResult.Cancel, Margin = new Padding(24, 0, 0, 0) };
        var save = new Button { Text = "Save", Width = 82, Height = 32, BackColor = Color.FromArgb(97, 120, 97), ForeColor = Color.White, Font = AppFont(8F, FontStyle.Bold), FlatStyle = FlatStyle.Flat, Margin = new Padding(24, 0, 0, 0) };
        actions.Controls.Add(delete);
        actions.Controls.Add(cancel);
        actions.Controls.Add(save);
        form.Controls.Add(actions);
        dialog.AcceptButton = save;
        dialog.CancelButton = cancel;
        var calendarOpen = false;
        datePicker.DropDown += (_, _) => calendarOpen = true;
        datePicker.CloseUp += (_, _) => calendarOpen = false;
        dialog.KeyDown += (_, e) =>
        {
            if (calendarOpen || !RecordEditing.IsSaveKey(e.KeyData)) return;
            e.Handled = true;
            e.SuppressKeyPress = true;
            save.PerformClick();
        };

        save.Click += (_, _) =>
        {
            var startTime = timePicker.Value.ToString("HH:mm");
            var replacement = CopyRecord(record);
            replacement.Id = CreateId();
            replacement.UpdatedAt = DateTime.UtcNow.ToString("O");
            replacement.Time = startTime;
            replacement.Note = noteBox.Text.Trim();
            replacement.AbnormalPoop = record.Type == "poop" && abnormalPoopBox.Checked;
            if (!timedTypes.Contains(record.Type))
            {
                try { RecordEditing.ApplyFoodAmount(record, replacement, amountBox.Text, componentAmounts.Select(box => box.Text).ToList()); }
                catch (ArgumentException ex) { errorLabel.Text = ex.Message; errorLabel.Visible = true; return; }
            }
            if (timedTypes.Contains(record.Type))
            {
                var endTime = endPicker.Value.ToString("HH:mm");
                var duration = MinutesOfDay(endTime) - MinutesOfDay(startTime);
                if (duration < 0) duration += 1440;
                if (duration == 0) duration = Math.Max(1, record.DurationMinutes);
                replacement.StartTime = startTime;
                replacement.EndTime = endTime;
                replacement.DurationMinutes = duration;
                replacement.Amount = $"{duration} min";
            }
            if (!ReplaceRecord(originalDateKey, record, datePicker.Value.ToString("yyyy-MM-dd"), replacement))
            {
                errorLabel.Text = "This log changed on another device. Cancel and reopen the latest record before saving.";
                errorLabel.Visible = true;
                return;
            }
            dialog.Close();
        };
        delete.Click += (_, _) =>
        {
            var answer = MessageBox.Show(dialog, "Delete this log? This change will sync to the other devices.", "Delete log", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
            if (answer != DialogResult.Yes) return;
            DeleteRecord(originalDateKey, record);
            dialog.Close();
        };

        try
        {
            dialog.ShowDialog(this);
        }
        finally
        {
            TopMost = wasTopMost;
            Activate();
        }
    }

    Label EditLabel(string text) => new()
    {
        Text = text,
        AutoSize = true,
        Font = AppFont(8F, FontStyle.Bold),
        ForeColor = Color.FromArgb(117, 111, 100),
        Margin = new Padding(0, 8, 0, 0),
    };

    static PuppyRecord CopyRecord(PuppyRecord record) => new()
    {
        Id = record.Id,
        Type = record.Type,
        Time = record.Time,
        Amount = record.Amount,
        Note = record.Note,
        StartTime = record.StartTime,
        EndTime = record.EndTime,
        DurationMinutes = record.DurationMinutes,
        ReminderMinutes = record.ReminderMinutes,
        FoodKind = record.FoodKind,
        SnackName = record.SnackName,
        FoodComponents = record.FoodComponents.Select(component => new FoodComponent { Name = component.Name, Amount = component.Amount }).ToList(),
        SnackCountsAsFood = record.SnackCountsAsFood,
        Accident = record.Accident,
        AbnormalPoop = record.AbnormalPoop,
    };

    bool ReplaceRecord(string originalDateKey, PuppyRecord original, string newDateKey, PuppyRecord replacement)
    {
        if (!state.Records.TryGetValue(originalDateKey, out var current) || !current.Any(item => item.Id == original.Id)) return false;
        RemoveRecordLocally(originalDateKey, original);
        if (!state.Records.ContainsKey(newDateKey)) state.Records[newDateKey] = new List<PuppyRecord>();
        state.Records[newDateKey].Add(replacement);
        QueueRecordChange("Log updated.");
        return true;
    }

    void DeleteRecord(string dateKey, PuppyRecord record)
    {
        RemoveRecordLocally(dateKey, record);
        QueueRecordChange("Log deleted.");
    }

    void RemoveRecordLocally(string dateKey, PuppyRecord record)
    {
        if (!string.IsNullOrWhiteSpace(record.Id)) state.DeletedRecordIds.Add(record.Id);
        if (!state.Records.TryGetValue(dateKey, out var records)) return;
        state.Records[dateKey] = records
            .Where(item => !ReferenceEquals(item, record) && (string.IsNullOrWhiteSpace(record.Id) || item.Id != record.Id))
            .ToList();
        if (state.Records[dateKey].Count == 0) state.Records.Remove(dateKey);
    }

    void QueueRecordChange(string message)
    {
        lastRecordSignature = "";
        QueuePendingSync(350);
        Render();
        if (!localSaveFailure) status.Text = message;
    }

    void QueuePendingSync(int delayMilliseconds, bool incrementRevision = true)
    {
        pendingPush = true;
        state.Sync.PendingPush = true;
        if (incrementRevision) localChangeRevision += 1;
        Save();
        nextRetryAt = DateTime.UtcNow.AddMilliseconds(delayMilliseconds);
        syncDebounceTimer.Stop();
        syncDebounceTimer.Interval = Math.Max(100, delayMilliseconds);
        syncDebounceTimer.Start();
    }

    string RecordMeta(PuppyRecord record)
    {
        if (timedTypes.Contains(record.Type)) return $"{FormatDuration(record.DurationMinutes)} - {FormatTime(record.StartTime ?? record.Time)} - {FormatTime(record.EndTime)}";
        if (record.Type == "vaccine") return string.Join(" - ", new[] { record.Amount, record.Note, VetReminderText(record) }.Where(value => !string.IsNullOrWhiteSpace(value)));
        if (record.Type == "food") return string.Join(" - ", new[] { FoodKindLabel(record), record.Amount, IsSnack(record) ? SnackDetail(record) : record.Note }.Where(value => !string.IsNullOrWhiteSpace(value)));
        if (record.Type == "poop") return string.Join(" - ", new[] { record.AbnormalPoop ? "Warning: abnormal poop" : "", record.Amount, record.Note }.Where(value => !string.IsNullOrWhiteSpace(value)));
        return string.Join(" - ", new[] { record.Amount, record.Note }.Where(value => !string.IsNullOrWhiteSpace(value)));
    }

    string FeedingPlanSummary()
    {
        var customNotice = (state.FoodSettings.PlanNotice ?? "").Trim();
        if (customNotice.Length > 0) return customNotice;
        var food1 = string.IsNullOrWhiteSpace(state.FoodSettings.Type) ? "Food 1" : state.FoodSettings.Type;
        var food2 = string.IsNullOrWhiteSpace(state.FoodSettings.Type2) ? "Food 2" : state.FoodSettings.Type2;
        var meals = new[]
        {
            ("Morning", state.FoodTimes.Morning, state.FoodSettings.Amounts.Morning, state.FoodSettings.SecondAmounts.Morning),
            ("Afternoon", state.FoodTimes.Afternoon, state.FoodSettings.Amounts.Afternoon, state.FoodSettings.SecondAmounts.Afternoon),
            ("Evening", state.FoodTimes.Evening, state.FoodSettings.Amounts.Evening, state.FoodSettings.SecondAmounts.Evening),
        };
        return string.Join(Environment.NewLine, meals.Select(meal =>
        {
            var components = new[]
            {
                string.IsNullOrWhiteSpace(meal.Item3) ? "" : $"{meal.Item3} {food1}",
                string.IsNullOrWhiteSpace(meal.Item4) ? "" : $"{meal.Item4} {food2}",
            }.Where(value => value.Length > 0);
            var detail = string.Join(" + ", components);
            var time = string.IsNullOrWhiteSpace(meal.Item2) ? "" : $" ({FormatTime(meal.Item2)})";
            return detail.Length > 0 ? $"{meal.Item1}{time}: {detail}" : "";
        }).Where(value => value.Length > 0));
    }

    static string FoodKindLabel(PuppyRecord record) => IsSnack(record) ? "Snack" : "Food";

    static bool IsSnack(PuppyRecord record) =>
        string.Equals(record.FoodKind, "snack", StringComparison.OrdinalIgnoreCase) || !string.IsNullOrWhiteSpace(record.SnackName);

    static string SnackName(PuppyRecord record) => !string.IsNullOrWhiteSpace(record.SnackName) ? record.SnackName : "Snack";

    bool SnackMatchesCurrentFood(PuppyRecord record) =>
        IsSnack(record) && ProductNameMatches(SnackName(record), state.FoodSettings.Type);

    static bool ProductNameMatches(string left, string right)
    {
        var a = CompactProductName(left);
        var b = CompactProductName(right);
        return a.Length > 0 && b.Length > 0 && (a == b || (a.Length >= 4 && b.Contains(a)) || (b.Length >= 4 && a.Contains(b)));
    }

    static string CompactProductName(string value) =>
        Regex.Replace(
            Regex.Replace((value ?? "").ToLowerInvariant().Replace("&", " and "), @"\b(josera|dry|dog|puppy|food|kibble|current|type)\b", " "),
            @"[^a-z0-9]+",
            ""
        );

    string SnackDetail(PuppyRecord record) => string.Join(" - ", new[] { SnackName(record), SnackMatchesCurrentFood(record) ? "same as current food" : "" }.Where(value => !string.IsNullOrWhiteSpace(value)));

    string FoodProgress(List<PuppyRecord> records)
    {
        var consumed = SumGrams(records.Where(record => !IsSnack(record) || SnackMatchesCurrentFood(record)));
        var snack = SumGrams(records.Where(IsSnack));
        var countedSnack = SumGrams(records.Where(record => IsSnack(record) && SnackMatchesCurrentFood(record)));
        if (snack == 0) return $"{consumed}g consumed";
        return countedSnack > 0 ? $"{consumed}g consumed ({countedSnack}g matching snack counted)" : $"{consumed}g consumed ({snack}g snack separate)";
    }

    static decimal SumGrams(IEnumerable<PuppyRecord> records) => records.Sum(record => ParseAmount(record.Amount, "g"));

    static List<string> NormalizeSnacks(string text) => ParseSnackSettings(text).Snacks;

    static List<string> NormalizeSnacks(IEnumerable<string>? snacks)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return (snacks ?? Enumerable.Empty<string>())
            .Select(item => (item ?? "").Trim())
            .Where(item => item.Length > 0)
            .Where(item => seen.Add(item))
            .Take(30)
            .ToList();
    }

    static (List<string> Snacks, Dictionary<string, string> Amounts) ParseSnackSettings(string text)
    {
        var snacks = new List<string>();
        var amounts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var lines = Regex.Split(text ?? "", @"\r?\n")
            .SelectMany(line => line.Contains('|') ? new[] { line } : line.Split(','));
        foreach (var line in lines)
        {
            var parts = line.Split('|');
            var name = parts.FirstOrDefault()?.Trim() ?? "";
            if (name.Length == 0 || !seen.Add(name) || snacks.Count >= 30) continue;
            snacks.Add(name);
            var amount = string.Join("|", parts.Skip(1)).Trim();
            if (amount.Length > 0) amounts[name] = amount[..Math.Min(amount.Length, 40)];
        }
        return (snacks, amounts);
    }

    static Dictionary<string, string> NormalizeSnackAmounts(Dictionary<string, string>? amounts, IEnumerable<string>? snacks)
    {
        var source = amounts ?? new Dictionary<string, string>();
        return NormalizeSnacks(snacks)
            .Select(snack => new { Snack = snack, Match = source.FirstOrDefault(item => string.Equals(item.Key, snack, StringComparison.OrdinalIgnoreCase)) })
            .Where(item => !string.IsNullOrWhiteSpace(item.Match.Value))
            .ToDictionary(item => item.Snack, item => item.Match.Value.Trim()[..Math.Min(item.Match.Value.Trim().Length, 40)], StringComparer.OrdinalIgnoreCase);
    }

    static string FormatSnackSettings(FoodSettings foodSettings)
    {
        var amounts = NormalizeSnackAmounts(foodSettings.SnackAmounts, foodSettings.Snacks);
        return string.Join(Environment.NewLine, NormalizeSnacks(foodSettings.Snacks).Select(snack =>
            amounts.TryGetValue(snack, out var amount) ? $"{snack} | {amount}" : snack));
    }

    static string GetSnackDefaultAmount(FoodSettings foodSettings, string snackName)
    {
        var match = foodSettings.SnackAmounts.FirstOrDefault(item => string.Equals(item.Key, snackName, StringComparison.OrdinalIgnoreCase));
        return match.Value ?? "";
    }

    void ShowDueVetReminder()
    {
        var now = DateTime.Now;
        var due = state.Records
            .SelectMany(day => day.Value.Where(record => record.Type == "vaccine").Select(record => new { DateKey = day.Key, Record = record, ReminderAt = VetReminderDate(day.Key, record) }))
            .Where(item => item.ReminderAt.HasValue && item.ReminderAt.Value <= now && item.ReminderAt.Value > now.AddSeconds(-45))
            .OrderBy(item => item.ReminderAt)
            .FirstOrDefault();
        if (due == null) return;
        var key = $"{due.DateKey}-{due.Record.Id}-{due.ReminderAt:O}";
        if (key == lastVetReminderKey) return;
        lastVetReminderKey = key;
        trayIcon.ShowBalloonTip(5000, "Puppy Record Book reminder", $"Vet: {due.Record.Amount} at {FormatDate(due.DateKey)} {FormatTime(due.Record.Time)}", ToolTipIcon.Info);
    }

    DateTime? VetReminderDate(string dateKey, PuppyRecord record)
    {
        if (!DateTime.TryParse($"{dateKey} {record.Time}", out var visit)) return null;
        return visit.AddMinutes(-Math.Max(0, record.ReminderMinutes));
    }

    string VetReminderText(PuppyRecord record)
    {
        var lead = FormatReminderLead(record.ReminderMinutes);
        return $"Reminder {lead}";
    }

    async Task SyncNow()
    {
        if (googleSignInProgress || state.Sync.AuthPaused) return;
        if (syncInProgress) return;
        if (pullInProgress)
        {
            syncDebounceTimer.Stop();
            syncDebounceTimer.Interval = 350;
            syncDebounceTimer.Start();
            return;
        }
        if (string.IsNullOrWhiteSpace(state.Sync.Code) || state.Sync.Code.Length < 12 || string.IsNullOrWhiteSpace(state.Sync.FirebaseConfig))
        {
            nextRetryAt = DateTime.MaxValue;
            status.Text = "Sign in with Google in Settings to connect your puppy book.";
            return;
        }
        var syncingRevision = localChangeRevision;
        syncInProgress = true;
        try
        {
            status.Text = "Syncing...";
            var code = state.Sync.Code;
            var configText = state.Sync.FirebaseConfig;
            var config = FirebaseConfig.Parse(configText);
            void CheckTarget() => EnsureSyncTarget(code, configText);
            await WriteRemote(config, code, CheckTarget);
            CheckTarget();
            state.Sync.LastSync = DateTime.Now.ToString();
            var fullySynced = localChangeRevision == syncingRevision;
            pendingPush = !fullySynced;
            state.Sync.PendingPush = !fullySynced;
            retryDelaySeconds = 15;
            nextRetryAt = DateTime.MinValue;
            if (!Save()) return;
            Render();
            status.Text = fullySynced ? $"Synced {state.Sync.LastSync}" + (lastPayloadEstimate >= 600 * 1024 ? $". Large book: about {lastPayloadEstimate / 1024} KiB as JSON (estimate). Firestore limit is 1 MiB per document; export records and plan a storage upgrade." : "") : "Newest change is saved locally; finishing sync...";
        }
        catch (Exception ex)
        {
            pendingPush = true;
            state.Sync.PendingPush = true;
            nextRetryAt = DateTime.UtcNow.AddSeconds(retryDelaySeconds);
            retryDelaySeconds = Math.Min(300, retryDelaySeconds * 2);
            if (Save()) status.Text = $"Sync failed: {ex.Message}. Local data is safe; retrying after {Math.Max(1, (int)Math.Ceiling((nextRetryAt - DateTime.UtcNow).TotalSeconds))} sec.";
        }
        finally
        {
            syncInProgress = false;
            if (pendingPush && localChangeRevision > syncingRevision && nextRetryAt == DateTime.MinValue)
            {
                syncDebounceTimer.Stop();
                syncDebounceTimer.Interval = 350;
                syncDebounceTimer.Start();
            }
        }
    }

    async Task PullQuietly()
    {
        if (googleSignInProgress || state.Sync.AuthPaused) return;
        if (pullInProgress || syncInProgress) return;
        if (DateTime.UtcNow - lastPullStartedAt < TimeSpan.FromSeconds(3)) return;
        lastPullStartedAt = DateTime.UtcNow;
        nextPullAt = lastPullStartedAt.AddSeconds(NextPullSeconds(Visible && WindowState != FormWindowState.Minimized));
        pullInProgress = true;
        try
        {
            if (string.IsNullOrWhiteSpace(state.Sync.Code) || string.IsNullOrWhiteSpace(state.Sync.FirebaseConfig)) return;
            var code = state.Sync.Code;
            var configText = state.Sync.FirebaseConfig;
            var config = FirebaseConfig.Parse(configText);
            if (!string.IsNullOrEmpty(lastRemoteVersion))
            {
                var revision = await ReadRemoteDocument(config, code, metadataOnly: true);
                EnsureSyncTarget(code, configText);
                if (revision.Exists && revision.UpdateTime == lastRemoteVersion)
                {
                    if (pullFailureCount > 0) status.Text = "Cloud connection restored. Local changes are kept.";
                    pullFailureCount = 0;
                    return;
                }
            }
            var document = await ReadRemoteDocument(config, code);
            EnsureSyncTarget(code, configText);
            var remote = document.State;
            if (remote == null) return;
            var recovered = pullFailureCount > 0;
            pullFailureCount = 0;
            if (document.UpdateTime == lastRemoteVersion)
            {
                if (recovered) status.Text = "Cloud connection restored. Local changes are kept.";
                return;
            }
            var preview = state.Snapshot();
            MergeInto(preview, remote);
            var (changed, needsPush) = CompareMerged(state, preview, remote);
            if (!changed && !needsPush)
            {
                lastRemoteVersion = document.UpdateTime;
                if (recovered) status.Text = "Cloud connection restored. Local changes are kept.";
                return;
            }
            if (changed) Merge(remote);
            state.Sync.LastSync = DateTime.Now.ToString();
            if (needsPush)
            {
                pendingPush = true;
                state.Sync.PendingPush = true;
            }
            if (!Save()) return;
            lastRemoteVersion = document.UpdateTime;
            Render();
            if (pendingPush && DateTime.UtcNow >= nextRetryAt)
            {
                status.Text = "Local changes need Firebase confirmation; syncing...";
                syncDebounceTimer.Stop();
                syncDebounceTimer.Start();
            }
            else if (!pendingPush) status.Text = $"Updated from Firebase {state.Sync.LastSync}";
        }
        catch (Exception ex)
        {
            pullFailureCount++;
            nextPullAt = DateTime.UtcNow.AddSeconds(Math.Min(300, 30 * Math.Pow(2, Math.Min(pullFailureCount - 1, 4))));
            status.Text = $"Refresh failed: {ex.Message}. Local data is kept; checking again automatically.";
        }
        finally { pullInProgress = false; }
    }

    internal static int NextPullSeconds(bool visible) => visible ? 6 : 120;

    internal static HttpClientHandler CreateFirebaseHttpHandler() => new()
    {
        AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
    };

    void EnsureSyncTarget(string code, string configText)
    {
        if (state.Sync.Code != code || state.Sync.FirebaseConfig != configText)
            throw new InvalidOperationException("Sync settings changed during the request. The previous book was not applied; retry with the current settings.");
    }

    async Task<AppState?> ReadRemote(FirebaseConfig config, string code)
    {
        return (await ReadRemoteDocument(config, code)).State;
    }

    async Task<RemoteDocument> ReadRemoteDocument(FirebaseConfig config, string code, bool metadataOnly = false)
    {
        await EnsureBookMembership(config, code);
        var url = $"https://firestore.googleapis.com/v1/projects/{config.ProjectId}/databases/(default)/documents/puppy_books/{Uri.EscapeDataString(code)}";
        if (metadataOnly) url += "?mask.fieldPaths=updatedAt";
        using var response = await SendFirebaseRequest(config, token =>
        {
            var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
            return request;
        });
        if ((int)response.StatusCode == 404) return new RemoteDocument(false, "", null);
        if (!response.IsSuccessStatusCode) throw await BuildFirebaseHttpException(response, "Firebase read failed");
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        if (metadataOnly) return new RemoteDocument(true, GetStringProperty(doc.RootElement, "updateTime"), null);
        var fields = doc.RootElement.GetProperty("fields");
        if (!fields.TryGetProperty("bookData", out var bookData)) throw new Exception("Firebase puppy book has no bookData. Nothing was overwritten.");
        var payload = FromFirestoreValue(bookData);
        if (payload is string legacyJson)
        {
            using var legacy = JsonDocument.Parse(legacyJson);
            payload = JsonElementToObject(legacy.RootElement);
        }
        if (payload is not Dictionary<string, object?> envelope) throw new Exception("Firebase puppy book is invalid. Nothing was overwritten.");
        var data = envelope.GetValueOrDefault("data") as Dictionary<string, object?> ?? envelope;
        if (data.GetValueOrDefault("records") is not Dictionary<string, object?>) throw new Exception("Firebase records are invalid. Nothing was overwritten.");
        AppState.ValidateRemoteData(data);
        return new RemoteDocument(true, GetStringProperty(doc.RootElement, "updateTime"), AppState.FromUntyped(payload));
    }

    async Task EnsureBookMembership(FirebaseConfig config, string code)
    {
        if (config.BookAccess != "invitation-v1") return;
        await GetIdToken(config);
        var identity = config.ProjectId + "\n" + tokenSession.UserId + "\n" + code;
        if (identity == joinedBook) return;
        if (code.Length < 20 || string.IsNullOrEmpty(tokenSession.UserId)) throw new InvalidOperationException("Enter the private invitation code for this Firebase copy.");
        var url = $"https://firestore.googleapis.com/v1/projects/{config.ProjectId}/databases/(default)/documents/book_memberships/{Uri.EscapeDataString(tokenSession.UserId)}";
        using var previous = await SendFirebaseRequest(config, token => { var request = new HttpRequestMessage(HttpMethod.Get, url); request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token); return request; });
        if (previous.IsSuccessStatusCode)
        {
            using var membership = JsonDocument.Parse(await previous.Content.ReadAsStringAsync());
            if (membership.RootElement.GetProperty("fields").GetProperty("bookCode").GetProperty("stringValue").GetString() != code)
                throw new InvalidOperationException("This Google account is linked to another book. Your local records were kept.");
            joinedBook = identity; return;
        }
        if ((int)previous.StatusCode != 404) throw await BuildFirebaseHttpException(previous, "Firebase membership check failed");
        var body = JsonSerializer.Serialize(new { fields = new { bookCode = new { stringValue = code } } });
        using var response = await SendFirebaseRequest(config, token => {
            var request = new HttpRequestMessage(new HttpMethod("PATCH"), url);
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
            request.Content = new StringContent(body, Encoding.UTF8, "application/json");
            return request;
        });
        if (!response.IsSuccessStatusCode) throw await BuildFirebaseHttpException(response, "Firebase invitation failed");
        joinedBook = identity;
    }

    async Task WriteRemote(FirebaseConfig config, string code, Action checkTarget)
    {
        var baseUrl = $"https://firestore.googleapis.com/v1/projects/{config.ProjectId}/databases/(default)/documents/puppy_books/{Uri.EscapeDataString(code)}";
        for (var attempt = 0; attempt < 4; attempt++)
        {
            var latest = await ReadRemoteDocument(config, code);
            checkTarget();
            var mergedSnapshot = state.Snapshot();
            if (latest.State != null) MergeInto(mergedSnapshot, latest.State);
            if (latest.Exists && string.IsNullOrWhiteSpace(latest.UpdateTime))
                throw new Exception("Firebase did not provide a document revision. Nothing was overwritten.");
            if (latest.State != null && RemoteContainsSnapshot(mergedSnapshot, latest.State))
            {
                MergeInto(state, mergedSnapshot);
                lastRemoteVersion = latest.UpdateTime;
                return;
            }
            var payload = GetSyncPayload(mergedSnapshot);
            var precondition = latest.Exists
                ? $"currentDocument.updateTime={Uri.EscapeDataString(latest.UpdateTime)}"
                : "currentDocument.exists=false";
            var body = JsonSerializer.Serialize(new Dictionary<string, object?> { ["fields"] = new Dictionary<string, object?> { ["bookData"] = ToFirestoreValue(payload), ["updatedAt"] = ToFirestoreValue(DateTime.UtcNow.ToString("O")) } });
            using var response = await SendFirebaseRequest(config, token =>
            {
                var request = new HttpRequestMessage(new HttpMethod("PATCH"), $"{baseUrl}?{precondition}&updateMask.fieldPaths=bookData&updateMask.fieldPaths=updatedAt");
                request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
                request.Content = new StringContent(body, Encoding.UTF8, "application/json");
                return request;
            });
            if (!response.IsSuccessStatusCode)
            {
                if ((int)response.StatusCode == 409 || (int)response.StatusCode == 412)
                {
                    if (attempt < 3) await Task.Delay(200 + attempt * 250);
                    continue;
                }
                throw await BuildFirebaseHttpException(response, "Firebase write failed");
            }
            // Verify the actual PATCH response, not state which may have changed while awaiting it.
            using var receipt = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            checkTarget();
            var acknowledged = AppState.FromUntyped(FromFirestoreValue(receipt.RootElement.GetProperty("fields").GetProperty("bookData")));
            var expected = AppState.FromUntyped(payload);
            if (!RemoteContainsSnapshot(expected, acknowledged))
                throw new Exception("Firebase did not confirm every change. Will retry.");
            MergeInto(state, mergedSnapshot);
            lastRemoteVersion = GetStringProperty(receipt.RootElement, "updateTime");
            lastPayloadEstimate = Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(payload));
            return;
        }
        throw new Exception("Firebase changed during sync. Will retry.");
    }

    internal static (bool LocalChanged, bool NeedsPush) CompareMerged(AppState local, AppState merged, AppState remote) =>
        (!RemoteContainsSnapshot(local, merged) || !RemoteContainsSnapshot(merged, local), !RemoteContainsSnapshot(merged, remote));

    internal static bool RemoteContainsSnapshot(AppState expected, AppState remote)
    {
        var remoteRecords = remote.Records.SelectMany(day => day.Value.Select(record => RecordSignature(day.Key, record))).ToHashSet();
        var localRecords = expected.Records.SelectMany(day => day.Value.Select(record => RecordSignature(day.Key, record)));
        if (localRecords.Any(signature => !remoteRecords.Contains(signature))) return false;

        var remoteSessions = remote.ActiveSessions.Select(item => SessionSignature(item.Key, item.Value)).ToHashSet();
        var localSessions = expected.ActiveSessions.Select(item => SessionSignature(item.Key, item.Value));
        if (localSessions.Any(signature => !remoteSessions.Contains(signature))) return false;

        if (!expected.StoppedSessionIds.All(id => remote.StoppedSessionIds.Contains(id)) ||
            !expected.DeletedRecordIds.All(id => remote.DeletedRecordIds.Contains(id))) return false;
        var wanted = expected.ToUntyped();
        var actual = remote.ToUntyped();
        foreach (var key in new[] { "profile", "owner", "school", "schoolSchedule", "foodTimes", "foodSettings", "bookmarks", "vaccination", "settings" })
        {
            if (key == "settings")
            {
                wanted[key] = expected.Settings.Where(item => item.Key != "lastNotificationKey").ToDictionary(item => item.Key, item => item.Value);
                actual[key] = remote.Settings.Where(item => item.Key != "lastNotificationKey").ToDictionary(item => item.Key, item => item.Value);
            }
            using var expectedJson = JsonDocument.Parse(JsonSerializer.Serialize(wanted[key]));
            using var actualJson = JsonDocument.Parse(JsonSerializer.Serialize(actual[key]));
            if (!ContainsJson(actualJson.RootElement, expectedJson.RootElement)) return false;
        }
        return true;
    }

    static bool ContainsJson(JsonElement actual, JsonElement expected)
    {
        if (actual.ValueKind != expected.ValueKind) return false;
        if (expected.ValueKind == JsonValueKind.Object)
            return expected.EnumerateObject().All(property => actual.TryGetProperty(property.Name, out var value) && ContainsJson(value, property.Value));
        if (expected.ValueKind == JsonValueKind.Array)
        {
            var a = actual.EnumerateArray().ToArray();
            var e = expected.EnumerateArray().ToArray();
            return a.Length == e.Length && e.Select((item, index) => ContainsJson(a[index], item)).All(result => result);
        }
        if (expected.ValueKind == JsonValueKind.Number) return actual.GetDouble() == expected.GetDouble();
        return actual.GetRawText() == expected.GetRawText();
    }

    static string RecordSignature(string date, PuppyRecord record) =>
        Pack(new[] { record.Id, VersionTime(record.UpdatedAt).ToString(CultureInfo.InvariantCulture), RecordConflictKey(date, record) });

    internal static long VersionTime(string? value) => DateTimeOffset.TryParse(value, out var time) ? time.ToUnixTimeMilliseconds() : 0;

    internal static string Pack(IEnumerable<string?> values) => string.Concat(values.Select(value => $"{(value ?? "").Length}:{value ?? ""}"));

    internal static string RecordConflictKey(string date, PuppyRecord record) => Pack(new[] {
        date, record.Type, record.Time, record.Amount, record.Note, record.StartTime, record.EndTime,
        record.DurationMinutes.ToString(CultureInfo.InvariantCulture), record.ReminderMinutes.ToString(CultureInfo.InvariantCulture), record.FoodKind, record.SnackName,
        record.FoodComponents.Count.ToString(CultureInfo.InvariantCulture)
    }.Concat(record.FoodComponents.SelectMany(part => new[] { part.Name, part.Amount }))
        .Concat(new[] { record.SnackCountsAsFood ? "1" : "0", record.Accident ? "1" : "0", record.AbnormalPoop ? "1" : "0" }));

    static string SessionSignature(string type, ActiveSession session) =>
        string.Join("|", session.Id, type, session.Start.ToString("O"), session.UpdatedAt.ToString("O"));

    Task<string> GetIdToken(FirebaseConfig config) => tokenSession.GetToken(config);

    void ClearFirebaseAuth()
    {
        tokenSession.InvalidateAccessToken();
    }

    async Task<HttpResponseMessage> SendFirebaseRequest(FirebaseConfig config, Func<string, HttpRequestMessage> buildRequest)
    {
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var token = await GetIdToken(config);
            using var request = buildRequest(token);
            var response = await http.SendAsync(request);
            if ((int)response.StatusCode == 401 && attempt == 0)
            {
                response.Dispose();
                ClearFirebaseAuth();
                continue;
            }
            return response;
        }
        throw new Exception("Firebase authorization failed after refreshing login.");
    }

    async Task<Exception> BuildFirebaseHttpException(HttpResponseMessage response, string action)
    {
        var body = await response.Content.ReadAsStringAsync();
        var firebaseMessage = ExtractFirebaseErrorMessage(body);
        var status = $"{(int)response.StatusCode} {response.ReasonPhrase}".Trim();
        if ((int)response.StatusCode == 401)
        {
            ClearFirebaseAuth();
            return new Exception($"{action}: Firebase rejected login ({status}). Sign in with Google again in Settings; local data is kept.");
        }
        if ((int)response.StatusCode == 403)
        {
            return new Exception($"{action}: Firestore rejected access ({status}). Check your connected Google account; local data is kept.");
        }
        return new Exception(string.IsNullOrWhiteSpace(firebaseMessage) ? $"{action}: {status}" : $"{action}: {status} - {firebaseMessage}");
    }

    static string ExtractFirebaseErrorMessage(string body)
    {
        if (string.IsNullOrWhiteSpace(body)) return "";
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("error", out var error) &&
                error.TryGetProperty("message", out var message))
            {
                return message.GetString() ?? "";
            }
        }
        catch
        {
            // Fall back to a short raw body below.
        }
        return body.Length > 180 ? body[..180] : body;
    }

    internal static Dictionary<string, object?> GetSyncPayload(AppState source)
    {
        var data = source.ToUntyped();
        ((Dictionary<string, object?>)data["sync"]!)["firebaseConfig"] = "";
        data["photos"] = new List<object?>();
        data["settings"] = source.Settings.Where(item => item.Key != "lastNotificationKey").ToDictionary(item => item.Key, item => item.Value);
        return new Dictionary<string, object?> { ["version"] = 1, ["storageFormat"] = "compact-v1", ["exportedAt"] = DateTime.UtcNow.ToString("O"), ["data"] = data };
    }

    void Merge(AppState remote)
    {
        MergeInto(state, remote);
    }

    internal static void MergeInto(AppState state, AppState remote)
    {
        if (state.Records.Values.SelectMany(records => records).Any(record => string.IsNullOrWhiteSpace(record.Id)) ||
            remote.Records.Values.SelectMany(records => records).Any(record => string.IsNullOrWhiteSpace(record.Id)))
            throw new InvalidDataException("A record has no ID. Sync stopped without replacing data; export a backup and repair it in the main app.");
        state.DeletedRecordIds.UnionWith(remote.DeletedRecordIds);
        var combined = state.Records.SelectMany(day => day.Value.Select(record => (Date: day.Key, Record: record)))
            .Concat(remote.Records.SelectMany(day => day.Value.Select(record => (Date: day.Key, Record: record))))
            .Where(item => !state.DeletedRecordIds.Contains(item.Record.Id))
            .GroupBy(item => item.Record.Id)
            .Select(group => group.OrderBy(item => VersionTime(item.Record.UpdatedAt))
                .ThenBy(item => RecordConflictKey(item.Date, item.Record), StringComparer.Ordinal).Last());
        var mergedRecords = combined.GroupBy(item => item.Date).ToDictionary(group => group.Key,
            group => group.Select(item => item.Record).OrderBy(record => record.Time).ToList());
        state.Records = mergedRecords;
        foreach (var (type, session) in remote.ActiveSessions)
        {
            if (!state.StoppedSessionIds.Contains(session.Id) &&
                (!state.ActiveSessions.TryGetValue(type, out var localSession) || session.UpdatedAt >= localSession.UpdatedAt))
            {
                state.ActiveSessions[type] = session;
            }
        }
        state.StoppedSessionIds.UnionWith(remote.StoppedSessionIds);
        foreach (var stoppedId in state.StoppedSessionIds)
        {
            var stoppedTypes = state.ActiveSessions.Where(item => item.Value.Id == stoppedId).Select(item => item.Key).ToList();
            foreach (var type in stoppedTypes) state.ActiveSessions.Remove(type);
        }
        var localFoodSettings = state.FoodSettings;
        var firstSync = string.IsNullOrWhiteSpace(state.Sync.LastSync);
        if (ShouldUseRemote(state.Profile.UpdatedAt, remote.Profile.UpdatedAt, firstSync)) state.Profile = remote.Profile;
        state.Owner = ChooseLatestDictionary(state.Owner, remote.Owner, firstSync);
        state.School = ChooseLatestDictionary(state.School, remote.School, firstSync);
        state.SchoolSchedule = ChooseLatestDictionary(state.SchoolSchedule, remote.SchoolSchedule, firstSync);
        if (ShouldUseRemote(state.FoodTimes.UpdatedAt, remote.FoodTimes.UpdatedAt, firstSync)) state.FoodTimes = remote.FoodTimes;
        if (ShouldUseRemote(state.FoodSettings.UpdatedAt, remote.FoodSettings.UpdatedAt, firstSync)) state.FoodSettings = remote.FoodSettings;
        state.Bookmarks = MergeBookmarks(state.Bookmarks, remote.Bookmarks);
        state.Vaccination = ChooseLatestDictionary(state.Vaccination, remote.Vaccination);
        state.Settings = ChooseLatestDictionary(state.Settings, remote.Settings);
        var localSnackUpdate = DateTime.TryParse(localFoodSettings.SnacksUpdatedAt, out var parsedLocalSnackUpdate) ? parsedLocalSnackUpdate : DateTime.MinValue;
        var remoteSnackUpdate = DateTime.TryParse(remote.FoodSettings.SnacksUpdatedAt, out var parsedRemoteSnackUpdate) ? parsedRemoteSnackUpdate : DateTime.MinValue;
        var snackSource = (firstSync && localSnackUpdate == DateTime.MinValue) || remoteSnackUpdate > localSnackUpdate ? remote.FoodSettings : localFoodSettings;
        state.FoodSettings.Snacks = NormalizeSnacks(snackSource.Snacks);
        state.FoodSettings.SnackAmounts = NormalizeSnackAmounts(snackSource.SnackAmounts, state.FoodSettings.Snacks);
        state.FoodSettings.SnacksUpdatedAt = snackSource.SnacksUpdatedAt;
    }

    static bool IsRemoteNewer(string? localUpdatedAt, string? remoteUpdatedAt)
    {
        var localTime = DateTime.TryParse(localUpdatedAt, out var parsedLocal) ? parsedLocal : DateTime.MinValue;
        var remoteTime = DateTime.TryParse(remoteUpdatedAt, out var parsedRemote) ? parsedRemote : DateTime.MinValue;
        return remoteTime > localTime;
    }

    static bool ShouldUseRemote(string? localUpdatedAt, string? remoteUpdatedAt, bool firstSync) =>
        (firstSync && !DateTimeOffset.TryParse(localUpdatedAt, out _)) || IsRemoteNewer(localUpdatedAt, remoteUpdatedAt);

    static Dictionary<string, object?> ChooseLatestDictionary(Dictionary<string, object?> local, Dictionary<string, object?> remote, bool firstSync = false)
    {
        var localUpdatedAt = Convert.ToString(local.GetValueOrDefault("updatedAt"));
        var remoteUpdatedAt = Convert.ToString(remote.GetValueOrDefault("updatedAt"));
        return ShouldUseRemote(localUpdatedAt, remoteUpdatedAt, firstSync) ? remote : local;
    }

    static Dictionary<string, object?> MergeBookmarks(Dictionary<string, object?> local, Dictionary<string, object?> remote)
    {
        var merged = new Dictionary<string, object?>(local);
        foreach (var (date, remoteValue) in remote)
        {
            if (!merged.TryGetValue(date, out var localValue))
            {
                merged[date] = remoteValue;
                continue;
            }
            var normalizedLocal = localValue is JsonElement localJson ? JsonElementToObject(localJson) : localValue;
            var normalizedRemote = remoteValue is JsonElement remoteJson ? JsonElementToObject(remoteJson) : remoteValue;
            if (normalizedLocal is not Dictionary<string, object?> localBookmark || normalizedRemote is not Dictionary<string, object?> remoteBookmark)
            {
                if (normalizedRemote is Dictionary<string, object?>) merged[date] = normalizedRemote;
                continue;
            }
            var localUpdatedAt = Convert.ToString(localBookmark.GetValueOrDefault("updatedAt"));
            var remoteUpdatedAt = Convert.ToString(remoteBookmark.GetValueOrDefault("updatedAt"));
            if (IsRemoteNewer(localUpdatedAt, remoteUpdatedAt)) merged[date] = remoteValue;
        }
        return merged;
    }

    static object ToFirestoreValue(object? value)
    {
        if (value == null) return new Dictionary<string, object?> { ["nullValue"] = null };
        if (value is JsonElement jsonElement) return ToFirestoreValue(JsonElementToObject(jsonElement));
        if (value is string text) return new Dictionary<string, object?> { ["stringValue"] = text };
        if (value is bool boolean) return new Dictionary<string, object?> { ["booleanValue"] = boolean };
        if (value is int or long) return new Dictionary<string, object?> { ["integerValue"] = Convert.ToInt64(value).ToString() };
        if (value is double or float or decimal) return new Dictionary<string, object?> { ["doubleValue"] = Convert.ToDouble(value) };
        if (value is Dictionary<string, object?> dict) return new Dictionary<string, object?> { ["mapValue"] = new Dictionary<string, object?> { ["fields"] = dict.ToDictionary(pair => pair.Key, pair => ToFirestoreValue(pair.Value)) } };
        if (value is IEnumerable<object?> list) return new Dictionary<string, object?> { ["arrayValue"] = new Dictionary<string, object?> { ["values"] = list.Select(ToFirestoreValue).ToList() } };
        return new Dictionary<string, object?> { ["stringValue"] = value.ToString() };
    }

    internal static object? JsonElementToObject(JsonElement element)
    {
        return element.ValueKind switch
        {
            JsonValueKind.Object => element.EnumerateObject().ToDictionary(property => property.Name, property => JsonElementToObject(property.Value)),
            JsonValueKind.Array => element.EnumerateArray().Select(JsonElementToObject).Cast<object?>().ToList(),
            JsonValueKind.String => element.GetString(),
            JsonValueKind.Number => element.TryGetInt64(out var integer) ? integer : element.GetDouble(),
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => null,
        };
    }

    internal static object? FromFirestoreValue(JsonElement element)
    {
        if (element.TryGetProperty("stringValue", out var str)) return str.GetString();
        if (element.TryGetProperty("integerValue", out var integer)) return long.TryParse(integer.GetString(), out var number) ? number : throw new FormatException("Invalid Firestore integer. Nothing was overwritten.");
        if (element.TryGetProperty("doubleValue", out var dbl)) return dbl.GetDouble();
        if (element.TryGetProperty("booleanValue", out var boolean)) return boolean.GetBoolean();
        if (element.TryGetProperty("arrayValue", out var arrayValue))
        {
            var values = new List<object?>();
            if (arrayValue.TryGetProperty("values", out var arr)) values.AddRange(arr.EnumerateArray().Select(FromFirestoreValue));
            return values;
        }
        if (element.TryGetProperty("mapValue", out var mapValue))
        {
            var dict = new Dictionary<string, object?>();
            if (mapValue.TryGetProperty("fields", out var fields))
                foreach (var prop in fields.EnumerateObject()) dict[prop.Name] = FromFirestoreValue(prop.Value);
            return dict;
        }
        return null;
    }

    static string GetStringProperty(JsonElement element, string name) =>
        element.TryGetProperty(name, out var property) ? property.GetString() ?? "" : "";

    void SaveSettings(string? code = null, string? config = null, string? snackText = null, string? feedingPlanTextValue = null)
    {
        var targetChanged = (code != null && state.Sync.Code != code.Trim()) || (config != null && state.Sync.FirebaseConfig != config.Trim());
        if (code != null)
        {
            state.Sync.Code = code.Trim();
        }
        if (config != null)
        {
            state.Sync.FirebaseConfig = config.Trim();
        }
        var foodSettingsChanged = false;
        if (snackText != null)
        {
            var nextSnackSettings = ParseSnackSettings(snackText);
            var currentAmounts = NormalizeSnackAmounts(state.FoodSettings.SnackAmounts, state.FoodSettings.Snacks);
            var amountsChanged = currentAmounts.Count != nextSnackSettings.Amounts.Count ||
                currentAmounts.Any(item => !nextSnackSettings.Amounts.TryGetValue(item.Key, out var amount) || !string.Equals(item.Value, amount, StringComparison.Ordinal));
            if (!state.FoodSettings.Snacks.SequenceEqual(nextSnackSettings.Snacks, StringComparer.OrdinalIgnoreCase) || amountsChanged)
            {
                state.FoodSettings.SnacksUpdatedAt = DateTime.UtcNow.ToString("O");
                foodSettingsChanged = true;
            }
            state.FoodSettings.Snacks = nextSnackSettings.Snacks;
            state.FoodSettings.SnackAmounts = nextSnackSettings.Amounts;
        }
        if (feedingPlanTextValue != null)
        {
            var nextPlan = feedingPlanTextValue.Trim();
            if (!string.Equals(state.FoodSettings.PlanNotice, nextPlan, StringComparison.Ordinal))
            {
                state.FoodSettings.PlanNotice = nextPlan;
                foodSettingsChanged = true;
            }
        }
        if (foodSettingsChanged)
        {
            state.FoodSettings.UpdatedAt = DateTime.UtcNow.ToString("O");
        }
        if (foodSettingsChanged || targetChanged)
        {
            pendingPush = true;
            state.Sync.PendingPush = true;
            localChangeRevision += 1;
        }
        Save();
    }

    bool Save()
    {
        try
        {
            state.Save(statePath);
            localSaveFailure = false;
            return true;
        }
        catch (Exception)
        {
            localSaveFailure = true;
            pendingPush = true;
            state.Sync.PendingPush = true;
            nextRetryAt = DateTime.UtcNow.AddSeconds(15);
            status.Text = "Local save failed. Keep this window open and free disk space; changes may exist only in memory.";
            return false;
        }
    }

    void RestoreFromTray()
    {
        Show();
        WindowState = FormWindowState.Normal;
        ShowInTaskbar = true;
        BringToFront();
        Activate();
        _ = pendingPush ? SyncNow() : PullQuietly();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        showWindowEvent.Dispose();
        base.OnFormClosed(e);
    }

    void CopyIconIfNeeded(string root)
    {
        var source = Path.Combine(Path.GetDirectoryName(root.TrimEnd(Path.DirectorySeparatorChar)) ?? root, "leo-widget.ico");
        var target = Path.Combine(root, "leo-widget.ico");
        if (File.Exists(source) && !File.Exists(target)) File.Copy(source, target, true);
    }

    static int MinutesOfDay(string? time, string? fallback = null)
    {
        if (TryMinutesOfDay(time, out var minutes)) return minutes;
        if (TryMinutesOfDay(fallback, out minutes)) return minutes;
        return DateTime.Now.Hour * 60 + DateTime.Now.Minute;
    }

    static bool TryMinutesOfDay(string? value, out int minutes)
    {
        minutes = 0;
        var text = (value ?? "").Trim();
        if (text.Length == 0) return false;

        var match = Regex.Match(text, @"^(?:(AM|PM)\s*)?(\d{1,2}):(\d{2})(?:\s*(AM|PM))?$", RegexOptions.IgnoreCase);
        if (!match.Success ||
            !int.TryParse(match.Groups[2].Value, out var hour) ||
            !int.TryParse(match.Groups[3].Value, out var minute) ||
            minute < 0 || minute > 59)
        {
            return false;
        }

        var suffix = (match.Groups[1].Success ? match.Groups[1].Value : match.Groups[4].Value).ToUpperInvariant();
        if (suffix.Length > 0)
        {
            if (hour < 1 || hour > 12) return false;
            hour %= 12;
            if (suffix == "PM") hour += 12;
        }
        else if (hour < 0 || hour > 23)
        {
            return false;
        }

        minutes = hour * 60 + minute;
        return true;
    }

    static string FormatDuration(int minutes) => $"{minutes / 60:00}hr {minutes % 60:00}min";

    internal static decimal ParseAmount(string? value, string unit)
    {
        var text = (value ?? "").ToLowerInvariant();
        var unitPattern = unit == "ml" ? @"m\s*l|ml|milliliter|milliliters" : @"g|gram|grams";
        var unitMatch = Regex.Match(text, $@"(\d+(?:[\.,]\d+)?)\s*(?:{unitPattern})");
        var match = unitMatch.Success ? unitMatch : Regex.Match(text, @"(\d+(?:[\.,]\d+)?)");
        return match.Success && decimal.TryParse(match.Groups[1].Value.Replace(",", "."), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number) ? number : 0;
    }

    static string Elapsed(DateTime start)
    {
        var elapsed = DateTime.Now - start;
        return elapsed.TotalHours >= 1 ? $"{(int)elapsed.TotalHours}:{elapsed.Minutes:00}:{elapsed.Seconds:00}" : $"{elapsed.Minutes}:{elapsed.Seconds:00}";
    }

    static string FormatTime(string? time)
    {
        if (string.IsNullOrWhiteSpace(time)) return "";
        if (!TryMinutesOfDay(time, out var minutes)) return time.Trim();
        var hour = minutes / 60;
        var minute = minutes % 60;
        var suffix = hour >= 12 ? "PM" : "AM";
        var display = hour % 12 == 0 ? 12 : hour % 12;
        return $"{suffix}{display}:{minute:00}";
    }

    static string FormatDate(string dateKey) => DateTime.TryParse(dateKey, out var date) ? date.ToString("MMM d") : dateKey;

    static string FormatReminderLead(int minutes)
    {
        if (minutes <= 0) return "at visit time";
        if (minutes < 60) return $"{minutes} min before";
        if (minutes % 1440 == 0)
        {
            var days = minutes / 1440;
            return $"{days} day{(days == 1 ? "" : "s")} before";
        }
        if (minutes % 60 == 0)
        {
            var hours = minutes / 60;
            return $"{hours} hr before";
        }
        return $"{minutes} min before";
    }

    static string CreateId() => $"record-{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}-{Guid.NewGuid():N}";
}

record TypeInfo(string Label, string Icon, Color Color);
record RemoteDocument(bool Exists, string UpdateTime, AppState? State);

public class AppState
{
    public bool ShowFeedingPlan { get; set; } = true;
    public Profile Profile { get; set; } = new();
    public Dictionary<string, object?> Owner { get; set; } = new();
    public Dictionary<string, object?> School { get; set; } = new();
    public Dictionary<string, object?> SchoolSchedule { get; set; } = new();
    public SyncSettings Sync { get; set; } = new();
    public FoodTimes FoodTimes { get; set; } = new();
    public FoodSettings FoodSettings { get; set; } = new();
    public Dictionary<string, List<PuppyRecord>> Records { get; set; } = new();
    public Dictionary<string, ActiveSession> ActiveSessions { get; set; } = new();
    public HashSet<string> StoppedSessionIds { get; set; } = new();
    public HashSet<string> DeletedRecordIds { get; set; } = new();
    public Dictionary<string, object?> Bookmarks { get; set; } = new();
    public Dictionary<string, object?> Vaccination { get; set; } = new();
    public Dictionary<string, object?> Settings { get; set; } = new();
    public List<object?> Photos { get; set; } = new();

    internal AppState Snapshot() => JsonSerializer.Deserialize<AppState>(JsonSerializer.Serialize(this, JsonOptions()), JsonOptions())
        ?? throw new InvalidDataException("The local puppy book could not be copied for sync.");

    internal static void ValidateRemoteData(Dictionary<string, object?> data)
    {
        void CheckKeys(Dictionary<string, object?> value, string section, params string[] allowed)
        {
            var unknown = value.Keys.FirstOrDefault(key => !allowed.Contains(key, StringComparer.Ordinal));
            if (unknown != null) throw new InvalidDataException($"The Firebase {section} contains unsupported data ({unknown}). The Windows widget stopped without overwriting it. Update the widget or use the main app.");
        }
        Dictionary<string, object?>? Section(string name)
        {
            if (!data.TryGetValue(name, out var value)) return null;
            if (value is Dictionary<string, object?> section) return section;
            throw new InvalidDataException($"The Firebase {name} is invalid. Nothing was overwritten.");
        }
        CheckKeys(data, "book", "profile", "owner", "school", "schoolSchedule", "sync", "foodTimes", "foodSettings", "records", "activeSessions", "stoppedSessionIds", "deletedRecordIds", "bookmarks", "vaccination", "settings", "photos");
        var profile = Section("profile");
        if (profile != null) CheckKeys(profile, "profile", "name", "birthday", "breed", "weightKg", "notes", "updatedAt");
        var foodTimes = Section("foodTimes");
        if (foodTimes != null) CheckKeys(foodTimes, "food times", "morning", "afternoon", "evening", "updatedAt");
        var food = Section("foodSettings");
        if (food != null)
        {
            CheckKeys(food, "food settings", "targetMode", "type", "type2", "planNotice", "reminderMinutes", "dailyTargetGrams", "expectedAdultWeightKg", "estimatedAdultWeightKg", "estimatedAdultWeightConfidence", "useEstimatedAdultWeight", "autoTarget", "recommendationWeek", "recommendationRange", "recommendationSource", "snacks", "snackAmounts", "snacksUpdatedAt", "updatedAt", "amounts", "secondAmounts");
            foreach (var key in new[] { "amounts", "secondAmounts" })
                if (food.TryGetValue(key, out var amounts))
                {
                    if (amounts is not Dictionary<string, object?> fields) throw new InvalidDataException($"Firebase {key} is invalid. Nothing was overwritten.");
                    CheckKeys(fields, key, "morning", "afternoon", "evening");
                }
            if (food.TryGetValue("snacks", out var snacksValue))
            {
                if (snacksValue is not List<object?> snacks || snacks.Count > 30 || snacks.Any(item => item is not string name || string.IsNullOrWhiteSpace(name)) ||
                    snacks.Select(item => ((string)item!).Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Count() != snacks.Count)
                    throw new InvalidDataException("Firebase snack settings cannot be represented safely. Nothing was overwritten.");
                if (food.TryGetValue("snackAmounts", out var amountsValue))
                {
                    if (amountsValue is not Dictionary<string, object?> amounts || amounts.Any(item => item.Value is not string amount || string.IsNullOrWhiteSpace(amount) ||
                        !snacks.Any(snack => string.Equals(((string)snack!).Trim(), item.Key, StringComparison.OrdinalIgnoreCase))))
                        throw new InvalidDataException("Firebase snack amounts cannot be represented safely. Nothing was overwritten.");
                }
            }
        }
        var records = Section("records") ?? throw new InvalidDataException("Firebase records are missing. Nothing was overwritten.");
        foreach (var (date, entries) in records)
        {
            if (entries is not List<object?> list) throw new InvalidDataException($"Firebase records for {date} are invalid. Nothing was overwritten.");
            foreach (var entry in list)
            {
                if (entry is not Dictionary<string, object?> record || record.GetValueOrDefault("id") is not string id || string.IsNullOrWhiteSpace(id))
                    throw new InvalidDataException($"A Firebase record for {date} is invalid or has no ID. Nothing was overwritten.");
                CheckKeys(record, "record", "id", "updatedAt", "type", "time", "amount", "note", "startTime", "endTime", "durationMinutes", "reminderMinutes", "foodKind", "snackName", "foodComponents", "snackCountsAsFood", "accident", "abnormalPoop");
                foreach (var key in new[] { "updatedAt", "type", "time", "amount", "note", "startTime", "endTime", "foodKind", "snackName" })
                    if (record.TryGetValue(key, out var value) && value is not string)
                        throw new InvalidDataException($"Firebase record {key} is unsupported. Nothing was overwritten.");
                foreach (var key in new[] { "durationMinutes", "reminderMinutes" })
                    if (record.TryGetValue(key, out var value) && !int.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
                        throw new InvalidDataException($"Firebase record {key} is unsupported. Nothing was overwritten.");
                foreach (var key in new[] { "snackCountsAsFood", "accident", "abnormalPoop" })
                    if (record.TryGetValue(key, out var value) && value is not bool)
                        throw new InvalidDataException($"Firebase record {key} is unsupported. Nothing was overwritten.");
                if (record.TryGetValue("foodComponents", out var components))
                {
                    if (components is not List<object?> parts || parts.Count > 2) throw new InvalidDataException("A Firebase food record has unsupported components. Nothing was overwritten.");
                    foreach (var part in parts)
                    {
                        if (part is not Dictionary<string, object?> component) throw new InvalidDataException("A Firebase food component is invalid. Nothing was overwritten.");
                        CheckKeys(component, "food component", "name", "amount");
                        if (component.Values.Any(value => value is not string)) throw new InvalidDataException("A Firebase food component is unsupported. Nothing was overwritten.");
                    }
                }
            }
        }
        var sessions = Section("activeSessions");
        if (sessions != null) foreach (var (_, value) in sessions)
        {
            if (value is not Dictionary<string, object?> session) throw new InvalidDataException("A Firebase timer has unsupported data. Nothing was overwritten.");
            CheckKeys(session, "timer", "id", "type", "start", "updatedAt");
            if (session.GetValueOrDefault("id") is not string sessionId || string.IsNullOrWhiteSpace(sessionId) ||
                session.GetValueOrDefault("start") is not string start || !DateTimeOffset.TryParse(start, out _) ||
                session.GetValueOrDefault("updatedAt") is not string updated || !DateTimeOffset.TryParse(updated, out _))
                throw new InvalidDataException("A Firebase timer is incomplete. Nothing was overwritten.");
        }
        foreach (var key in new[] { "deletedRecordIds", "stoppedSessionIds" })
            if (data.TryGetValue(key, out var value) && (value is not List<object?> items || items.Any(item => item is not string)))
                throw new InvalidDataException($"Firebase {key} is invalid. Nothing was overwritten.");
    }

    public static AppState Load(string path)
    {
        if (!File.Exists(path)) return new AppState();
        try
        {
            return JsonSerializer.Deserialize<AppState>(File.ReadAllText(path), JsonOptions()) ?? new AppState();
        }
        catch (Exception ex)
        {
            BackupInvalidState(path, ex);
            foreach (var backup in new[] { path + ".tmp", path + ".bak" })
            {
                try
                {
                    if (!File.Exists(backup)) continue;
                    var recovered = JsonSerializer.Deserialize<AppState>(File.ReadAllText(backup), JsonOptions());
                    if (recovered == null) continue;
                    recovered.Sync.PendingPush = true;
                    return recovered;
                }
                catch { }
            }
            throw new IOException("The local puppy book could not be read. The original file was preserved; refusing to replace it with an empty book.", ex);
        }
    }

    public void Save(string path)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var tempPath = path + ".tmp";
        File.WriteAllText(tempPath, JsonSerializer.Serialize(this, JsonOptions()));
        if (File.Exists(path))
        {
            try
            {
                var existing = JsonSerializer.Deserialize<AppState>(File.ReadAllText(path), JsonOptions());
                if (existing != null) File.Copy(path, path + ".bak", true);
            }
            catch
            {
            }
        }
        File.Move(tempPath, path, true);
    }

    static void BackupInvalidState(string path, Exception ex)
    {
        try
        {
            var backupPath = $"{path}.invalid-{DateTime.Now:yyyyMMdd-HHmmss}.json";
            File.Copy(path, backupPath, false);
            File.WriteAllText(backupPath + ".error.txt", ex.ToString());
        }
        catch
        {
        }
    }

    public Dictionary<string, object?> ToUntyped() => new()
    {
        ["profile"] = new Dictionary<string, object?> { ["name"] = Profile.Name, ["birthday"] = Profile.Birthday, ["breed"] = Profile.Breed, ["weightKg"] = Profile.WeightKg, ["notes"] = Profile.Notes, ["updatedAt"] = Profile.UpdatedAt },
        ["owner"] = Owner,
        ["school"] = School,
        ["schoolSchedule"] = SchoolSchedule,
        ["sync"] = new Dictionary<string, object?> { ["code"] = Sync.Code, ["firebaseConfig"] = Sync.FirebaseConfig, ["lastSync"] = Sync.LastSync },
        ["foodTimes"] = new Dictionary<string, object?> { ["morning"] = FoodTimes.Morning, ["afternoon"] = FoodTimes.Afternoon, ["evening"] = FoodTimes.Evening, ["updatedAt"] = FoodTimes.UpdatedAt },
        ["foodSettings"] = new Dictionary<string, object?>
        {
            ["targetMode"] = FoodSettings.TargetMode,
            ["type"] = FoodSettings.Type,
            ["type2"] = FoodSettings.Type2,
            ["planNotice"] = FoodSettings.PlanNotice,
            ["reminderMinutes"] = FoodSettings.ReminderMinutes,
            ["dailyTargetGrams"] = FoodSettings.DailyTargetGrams,
            ["expectedAdultWeightKg"] = FoodSettings.ExpectedAdultWeightKg,
            ["estimatedAdultWeightKg"] = FoodSettings.EstimatedAdultWeightKg,
            ["estimatedAdultWeightConfidence"] = FoodSettings.EstimatedAdultWeightConfidence,
            ["useEstimatedAdultWeight"] = FoodSettings.UseEstimatedAdultWeight,
            ["autoTarget"] = FoodSettings.AutoTarget,
            ["recommendationWeek"] = FoodSettings.RecommendationWeek,
            ["recommendationRange"] = FoodSettings.RecommendationRange,
            ["recommendationSource"] = FoodSettings.RecommendationSource,
            ["snacks"] = FoodSettings.Snacks.Cast<object?>().ToList(),
            ["snackAmounts"] = FoodSettings.SnackAmounts.ToDictionary(item => item.Key, item => (object?)item.Value),
            ["snacksUpdatedAt"] = FoodSettings.SnacksUpdatedAt,
            ["updatedAt"] = FoodSettings.UpdatedAt,
            ["amounts"] = new Dictionary<string, object?> { ["morning"] = FoodSettings.Amounts.Morning, ["afternoon"] = FoodSettings.Amounts.Afternoon, ["evening"] = FoodSettings.Amounts.Evening },
            ["secondAmounts"] = new Dictionary<string, object?> { ["morning"] = FoodSettings.SecondAmounts.Morning, ["afternoon"] = FoodSettings.SecondAmounts.Afternoon, ["evening"] = FoodSettings.SecondAmounts.Evening }
        },
        ["records"] = Records.ToDictionary(date => date.Key, date => (object?)date.Value.Select(record => (object?)record.ToUntyped()).ToList()),
        ["activeSessions"] = ActiveSessions.ToDictionary(item => item.Key, item => (object?)item.Value.ToUntyped()),
        ["stoppedSessionIds"] = StoppedSessionIds.Cast<object?>().ToList(),
        ["deletedRecordIds"] = DeletedRecordIds.Cast<object?>().ToList(),
        ["bookmarks"] = Bookmarks,
        ["vaccination"] = Vaccination,
        ["settings"] = Settings,
        ["photos"] = Photos,
    };

    public static AppState FromUntyped(object? value)
    {
        var root = value as Dictionary<string, object?>;
        var data = root != null && root.TryGetValue("data", out var wrapped) ? wrapped as Dictionary<string, object?> : root;
        var state = new AppState();
        if (data == null) return state;
        if (data.TryGetValue("profile", out var profileValue) && profileValue is Dictionary<string, object?> profile)
        {
            state.Profile.Name = GetString(profile, "name", "Leo");
            state.Profile.Birthday = GetString(profile, "birthday", "2026-03-14");
            state.Profile.Breed = GetString(profile, "breed", "");
            state.Profile.WeightKg = GetDouble(profile, "weightKg", 5.1);
            state.Profile.Notes = GetString(profile, "notes", "");
            state.Profile.UpdatedAt = GetString(profile, "updatedAt", "");
        }
        if (data.TryGetValue("owner", out var ownerValue) && ownerValue is Dictionary<string, object?> owner)
        {
            state.Owner = owner;
        }
        if (data.TryGetValue("school", out var schoolValue) && schoolValue is Dictionary<string, object?> school)
        {
            state.School = school;
        }
        if (data.TryGetValue("schoolSchedule", out var schoolScheduleValue) && schoolScheduleValue is Dictionary<string, object?> schoolSchedule)
        {
            state.SchoolSchedule = schoolSchedule;
        }
        if (data.TryGetValue("foodTimes", out var foodTimesValue) && foodTimesValue is Dictionary<string, object?> foodTimes)
        {
            state.FoodTimes.Morning = GetString(foodTimes, "morning", "07:30");
            state.FoodTimes.Afternoon = GetString(foodTimes, "afternoon", "");
            state.FoodTimes.Evening = GetString(foodTimes, "evening", "18:30");
            state.FoodTimes.UpdatedAt = GetString(foodTimes, "updatedAt", "");
        }
        if (data.TryGetValue("foodSettings", out var foodSettingsValue) && foodSettingsValue is Dictionary<string, object?> foodSettings)
        {
            state.FoodSettings.TargetMode = GetString(foodSettings, "targetMode", GetBool(foodSettings, "autoTarget", true) ? "josera" : "manual");
            state.FoodSettings.Type = GetString(foodSettings, "type", "Puppy food");
            state.FoodSettings.Type2 = GetString(foodSettings, "type2", "");
            state.FoodSettings.PlanNotice = GetString(foodSettings, "planNotice", "");
            state.FoodSettings.ReminderMinutes = GetInt(foodSettings, "reminderMinutes", 5);
            state.FoodSettings.DailyTargetGrams = GetDouble(foodSettings, "dailyTargetGrams", 223);
            state.FoodSettings.ExpectedAdultWeightKg = GetDouble(foodSettings, "expectedAdultWeightKg", 30);
            state.FoodSettings.EstimatedAdultWeightKg = GetDouble(foodSettings, "estimatedAdultWeightKg", 0);
            state.FoodSettings.EstimatedAdultWeightConfidence = GetString(foodSettings, "estimatedAdultWeightConfidence", "");
            state.FoodSettings.UseEstimatedAdultWeight = GetBool(foodSettings, "useEstimatedAdultWeight", false);
            state.FoodSettings.AutoTarget = GetBool(foodSettings, "autoTarget", true);
            state.FoodSettings.RecommendationWeek = GetString(foodSettings, "recommendationWeek", "");
            state.FoodSettings.RecommendationRange = GetString(foodSettings, "recommendationRange", "");
            state.FoodSettings.RecommendationSource = GetString(foodSettings, "recommendationSource", "Josera YoungStar");
            state.FoodSettings.SnacksUpdatedAt = GetString(foodSettings, "snacksUpdatedAt", "");
            state.FoodSettings.UpdatedAt = GetString(foodSettings, "updatedAt", "");
            if (foodSettings.TryGetValue("snacks", out var snacksValue) && snacksValue is List<object?> snacks)
            {
                state.FoodSettings.Snacks = snacks.Select(item => Convert.ToString(item) ?? "").Where(item => !string.IsNullOrWhiteSpace(item)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            }
            if (foodSettings.TryGetValue("snackAmounts", out var snackAmountsValue) && snackAmountsValue is Dictionary<string, object?> snackAmounts)
            {
                state.FoodSettings.SnackAmounts = snackAmounts
                    .Where(item => !string.IsNullOrWhiteSpace(item.Key) && !string.IsNullOrWhiteSpace(Convert.ToString(item.Value)))
                    .ToDictionary(item => item.Key, item => Convert.ToString(item.Value) ?? "", StringComparer.OrdinalIgnoreCase);
            }
            state.FoodSettings.SnackAmounts = state.FoodSettings.Snacks
                .Select(snack => new { Snack = snack, Match = state.FoodSettings.SnackAmounts.FirstOrDefault(item => string.Equals(item.Key, snack, StringComparison.OrdinalIgnoreCase)) })
                .Where(item => !string.IsNullOrWhiteSpace(item.Match.Value))
                .ToDictionary(item => item.Snack, item => item.Match.Value, StringComparer.OrdinalIgnoreCase);
            if (foodSettings.TryGetValue("amounts", out var amountsValue) && amountsValue is Dictionary<string, object?> amounts)
            {
                state.FoodSettings.Amounts.Morning = GetString(amounts, "morning", "110g");
                state.FoodSettings.Amounts.Afternoon = GetString(amounts, "afternoon", "");
                state.FoodSettings.Amounts.Evening = GetString(amounts, "evening", "120g");
            }
            if (foodSettings.TryGetValue("secondAmounts", out var secondAmountsValue) && secondAmountsValue is Dictionary<string, object?> secondAmounts)
            {
                state.FoodSettings.SecondAmounts.Morning = GetString(secondAmounts, "morning", "");
                state.FoodSettings.SecondAmounts.Afternoon = GetString(secondAmounts, "afternoon", "");
                state.FoodSettings.SecondAmounts.Evening = GetString(secondAmounts, "evening", "");
            }
        }
        if (data.TryGetValue("records", out var recordsValue) && recordsValue is Dictionary<string, object?> records)
        {
            foreach (var (date, listValue) in records)
            {
                if (listValue is List<object?> items) state.Records[date] = items.OfType<Dictionary<string, object?>>().Select(PuppyRecord.FromUntyped).ToList();
            }
        }
        if (data.TryGetValue("activeSessions", out var sessionsValue) && sessionsValue is Dictionary<string, object?> sessions)
        {
            foreach (var (type, sessionValue) in sessions)
                if (sessionValue is Dictionary<string, object?> session) state.ActiveSessions[type] = ActiveSession.FromUntyped(type, session);
        }
        if (data.TryGetValue("stoppedSessionIds", out var stoppedValue) && stoppedValue is List<object?> stoppedItems)
        {
            state.StoppedSessionIds = stoppedItems.Select(item => Convert.ToString(item) ?? "").Where(item => item.Length > 0).ToHashSet();
        }
        if (data.TryGetValue("deletedRecordIds", out var deletedValue) && deletedValue is List<object?> deletedItems)
        {
            state.DeletedRecordIds = deletedItems.Select(item => Convert.ToString(item) ?? "").Where(item => item.Length > 0).ToHashSet();
        }
        if (data.TryGetValue("bookmarks", out var bookmarksValue) && bookmarksValue is Dictionary<string, object?> bookmarks)
        {
            state.Bookmarks = bookmarks;
        }
        if (data.TryGetValue("vaccination", out var vaccinationValue) && vaccinationValue is Dictionary<string, object?> vaccination)
        {
            state.Vaccination = vaccination;
        }
        if (data.TryGetValue("settings", out var settingsValue) && settingsValue is Dictionary<string, object?> settings)
        {
            state.Settings = settings;
        }
        if (data.TryGetValue("photos", out var photosValue) && photosValue is List<object?> photos)
        {
            state.Photos = photos;
        }
        return state;
    }

    static JsonSerializerOptions JsonOptions() => new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = false };
    static string GetString(Dictionary<string, object?> dict, string key, string fallback) => dict.TryGetValue(key, out var value) ? Convert.ToString(value) ?? fallback : fallback;
    static int GetInt(Dictionary<string, object?> dict, string key, int fallback) => dict.TryGetValue(key, out var value) && int.TryParse(Convert.ToString(value), out var number) ? number : fallback;
    static double GetDouble(Dictionary<string, object?> dict, string key, double fallback)
    {
        if (!dict.TryGetValue(key, out var value) || value == null) return fallback;
        var text = Convert.ToString(value, CultureInfo.InvariantCulture)?.Replace(',', '.');
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number) ? number : fallback;
    }
    static bool GetBool(Dictionary<string, object?> dict, string key, bool fallback) => dict.TryGetValue(key, out var value) && bool.TryParse(Convert.ToString(value), out var parsed) ? parsed : fallback;
}

public class Profile
{
    public string Name { get; set; } = "Leo";
    public string Birthday { get; set; } = "2026-03-14";
    public string Breed { get; set; } = "";
    public double WeightKg { get; set; } = 5.1;
    public string Notes { get; set; } = "";
    public string UpdatedAt { get; set; } = "";
}
public class SyncSettings { public string Code { get; set; } = ""; public string FirebaseConfig { get; set; } = ""; public string LastSync { get; set; } = ""; public bool PendingPush { get; set; } public bool AuthPaused { get; set; } }
public class FoodTimes { public string Morning { get; set; } = "07:30"; public string Afternoon { get; set; } = ""; public string Evening { get; set; } = "18:30"; public string UpdatedAt { get; set; } = ""; }
public class FoodSettings
{
    public string TargetMode { get; set; } = "josera";
    public string Type { get; set; } = "Josera YoungStar dry food";
    public string Type2 { get; set; } = "";
    public string PlanNotice { get; set; } = "";
    public int ReminderMinutes { get; set; } = 5;
    public double DailyTargetGrams { get; set; } = 223;
    public double ExpectedAdultWeightKg { get; set; } = 30;
    public double EstimatedAdultWeightKg { get; set; }
    public string EstimatedAdultWeightConfidence { get; set; } = "";
    public bool UseEstimatedAdultWeight { get; set; }
    public bool AutoTarget { get; set; } = true;
    public string RecommendationWeek { get; set; } = "";
    public string RecommendationRange { get; set; } = "";
    public string RecommendationSource { get; set; } = "Josera YoungStar";
    public List<string> Snacks { get; set; } = new() { "Dental stick", "Training treat", "Carrot" };
    public Dictionary<string, string> SnackAmounts { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public string SnacksUpdatedAt { get; set; } = "";
    public string UpdatedAt { get; set; } = "";
    public FoodAmounts Amounts { get; set; } = new();
    public FoodAmounts SecondAmounts { get; set; } = new() { Morning = "", Evening = "" };
}
public class FoodAmounts { public string Morning { get; set; } = "110g"; public string Afternoon { get; set; } = ""; public string Evening { get; set; } = "120g"; }
public class FoodComponent { public string Name { get; set; } = ""; public string Amount { get; set; } = ""; }

public class PuppyRecord
{
    public string Id { get; set; } = "";
    public string UpdatedAt { get; set; } = "";
    public string Type { get; set; } = "";
    public string Time { get; set; } = "";
    public string Amount { get; set; } = "";
    public string Note { get; set; } = "";
    public string? StartTime { get; set; }
    public string? EndTime { get; set; }
    public int DurationMinutes { get; set; }
    public int ReminderMinutes { get; set; } = 60;
    public string FoodKind { get; set; } = "";
    public string SnackName { get; set; } = "";
    public List<FoodComponent> FoodComponents { get; set; } = new();
    public bool SnackCountsAsFood { get; set; }
    public bool Accident { get; set; }
    public bool AbnormalPoop { get; set; }

    public Dictionary<string, object?> ToUntyped()
    {
        var record = new Dictionary<string, object?> { ["id"] = Id, ["type"] = Type, ["time"] = Time };
        if (!string.IsNullOrWhiteSpace(UpdatedAt)) record["updatedAt"] = UpdatedAt;
        if (!string.IsNullOrWhiteSpace(Amount)) record["amount"] = Amount;
        if (!string.IsNullOrWhiteSpace(Note)) record["note"] = Note;
        if (!string.IsNullOrWhiteSpace(StartTime)) record["startTime"] = StartTime;
        if (!string.IsNullOrWhiteSpace(EndTime)) record["endTime"] = EndTime;
        if (DurationMinutes > 0) record["durationMinutes"] = DurationMinutes;
        if (Type == "vaccine" || ReminderMinutes != 60) record["reminderMinutes"] = ReminderMinutes;
        if (!string.IsNullOrWhiteSpace(FoodKind)) record["foodKind"] = FoodKind;
        if (!string.IsNullOrWhiteSpace(SnackName)) record["snackName"] = SnackName;
        if (FoodComponents.Count > 0)
        {
            record["foodComponents"] = FoodComponents.Select(component => (object?)new Dictionary<string, object?> { ["name"] = component.Name, ["amount"] = component.Amount }).ToList();
        }
        if (SnackCountsAsFood) record["snackCountsAsFood"] = true;
        if (Accident) record["accident"] = true;
        if (AbnormalPoop) record["abnormalPoop"] = true;
        return record;
    }

    public static PuppyRecord FromUntyped(Dictionary<string, object?> dict)
    {
        var record = new PuppyRecord
        {
            Id = Convert.ToString(dict.GetValueOrDefault("id")) ?? "",
            UpdatedAt = Convert.ToString(dict.GetValueOrDefault("updatedAt")) ?? "",
            Type = Convert.ToString(dict.GetValueOrDefault("type")) ?? "",
            Time = Convert.ToString(dict.GetValueOrDefault("time")) ?? "",
            Amount = Convert.ToString(dict.GetValueOrDefault("amount")) ?? "",
            Note = Convert.ToString(dict.GetValueOrDefault("note")) ?? "",
            StartTime = Convert.ToString(dict.GetValueOrDefault("startTime")),
            EndTime = Convert.ToString(dict.GetValueOrDefault("endTime")),
            DurationMinutes = int.TryParse(Convert.ToString(dict.GetValueOrDefault("durationMinutes")), out var minutes) ? minutes : 0,
            ReminderMinutes = int.TryParse(Convert.ToString(dict.GetValueOrDefault("reminderMinutes")), out var reminderMinutes) ? reminderMinutes : 60,
            FoodKind = Convert.ToString(dict.GetValueOrDefault("foodKind")) ?? "",
            SnackName = Convert.ToString(dict.GetValueOrDefault("snackName")) ?? "",
            SnackCountsAsFood = bool.TryParse(Convert.ToString(dict.GetValueOrDefault("snackCountsAsFood")), out var snackCountsAsFood) && snackCountsAsFood,
            Accident = bool.TryParse(Convert.ToString(dict.GetValueOrDefault("accident")), out var accident) && accident,
            AbnormalPoop = bool.TryParse(Convert.ToString(dict.GetValueOrDefault("abnormalPoop")), out var abnormalPoop) && abnormalPoop,
        };
        if (dict.TryGetValue("foodComponents", out var componentsValue) && componentsValue is List<object?> components)
        {
            record.FoodComponents = components
                .OfType<Dictionary<string, object?>>()
                .Select(component => new FoodComponent
                {
                    Name = Convert.ToString(component.GetValueOrDefault("name")) ?? "",
                    Amount = Convert.ToString(component.GetValueOrDefault("amount")) ?? "",
                })
                .Where(component => !string.IsNullOrWhiteSpace(component.Name) || !string.IsNullOrWhiteSpace(component.Amount))
                .Take(2)
                .ToList();
        }
        return record;
    }
}

public class ActiveSession
{
    public string Id { get; set; } = "";
    public string Type { get; set; } = "";
    public DateTime Start { get; set; }
    public DateTime UpdatedAt { get; set; }
    public Dictionary<string, object?> ToUntyped() => new() { ["id"] = Id, ["type"] = Type, ["start"] = Start.ToString("O"), ["updatedAt"] = UpdatedAt.ToString("O") };
    public static ActiveSession FromUntyped(string fallbackType, Dictionary<string, object?> dict) => new()
    {
        Id = Convert.ToString(dict.GetValueOrDefault("id")) ?? Guid.NewGuid().ToString("N"),
        Type = Convert.ToString(dict.GetValueOrDefault("type")) ?? fallbackType,
        Start = DateTime.TryParse(Convert.ToString(dict.GetValueOrDefault("start")), out var start) ? start : DateTime.Now,
        UpdatedAt = DateTime.TryParse(Convert.ToString(dict.GetValueOrDefault("updatedAt")), out var updated) ? updated : DateTime.Now,
    };
}

public class FirebaseConfig
{
    public string BookAccess { get; set; } = "";
    public string ApiKey { get; set; } = "";
    public string ProjectId { get; set; } = "";
    public static FirebaseConfig Parse(string value)
    {
        var text = Regex.Replace(value.Trim(), @"//.*?$|/\*[\s\S]*?\*/", "", RegexOptions.Multiline).Trim();
        var match = Regex.Match(text, @"(?:const|let|var)?\s*(?:window\.)?firebaseConfig\s*=\s*(\{[\s\S]*?\})\s*;?");
        if (match.Success) text = match.Groups[1].Value;
        text = Regex.Replace(text, @"^(?:const|let|var)\s+firebaseConfig\s*=", "").Trim().TrimEnd(';');
        if (!text.StartsWith("{") && text.Contains("{") && text.Contains("}")) text = text[text.IndexOf('{')..(text.LastIndexOf('}') + 1)];
        text = Regex.Replace(text, @"([{,]\s*)([A-Za-z0-9_]+)\s*:", "$1\"$2\":").Replace("'", "\"");
        using var doc = JsonDocument.Parse(text);
        return new FirebaseConfig
        {
            BookAccess = doc.RootElement.TryGetProperty("bookAccess", out var bookAccess) ? bookAccess.GetString() ?? "" : "",
            ApiKey = doc.RootElement.TryGetProperty("apiKey", out var apiKey) ? apiKey.GetString() ?? "" : "",
            ProjectId = doc.RootElement.TryGetProperty("projectId", out var projectId) ? projectId.GetString() ?? "" : "",
        };
    }
}
