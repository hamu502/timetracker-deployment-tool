using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using FluentAssertions;
using Microsoft.Playwright;
using TTDeployTool.Controller.Desktop.Blazor.BrowserTests.UiTests;

namespace TTDeployTool.Controller.Desktop.Blazor.BrowserTests;

/// <summary>
/// 本物の Azure を使う UI テスト（Desktop System Test。.github/workflows/desktop-system-test.yml・scripts/run-desktop-ui-tests.ps1）。
/// WinUI 3 版の AzureUiTests（FlaUI）を、Blazor Hybrid 版に移した（オーナーの判断、2026-12-17。docs/design/desktop/desktop-blazor-hybrid.md の 16.28）。
/// WPF のホストの UI テスト用のビルド（/p:UiTestSignIn=true。WAM の代わりに Azure CLI のサインイン）を起動し、WebView2 に CDP でつないで操作する
/// （画面の名前〔data-id〕は WinUI 3 版の AutomationId と同じ）。サインイン → 新しくデプロイ（計画・今すぐ実行・完了と実行状況）→ デプロイの一覧
/// （絞り込み・パスワードの表示・期限の変更）→ Azure から削除（リソースグループも）→ 同じ対象のジョブがあれば計画できない → 別の対象の予定と取り消し →
/// 削除が終わり一覧から消える、を確かめる。
/// 料金が発生するため、TT_UITEST_EXE（UI テスト用のビルドの exe）・TT_UITEST_SUBSCRIPTION_ID・TT_UITEST_RESOURCE_GROUP が無ければスキップする。
/// </summary>
public sealed class AzureUiTests
{
    private static readonly TimeSpan SignInTimeout = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan LoadTimeout = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan JobTimeout = TimeSpan.FromMinutes(40);

    private static string? Setting(string name) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } value ? value : null;

    private static LocatorAssertionsToContainTextOptions Within(TimeSpan timeout) => new() { Timeout = (float)timeout.TotalMilliseconds };

    [Fact]
    public async Task Sign_In_Then_Deploy_Check_And_Delete_On_Azure()
    {
        var exe = Setting("TT_UITEST_EXE");
        var subscription = Setting("TT_UITEST_SUBSCRIPTION_ID");
        var resourceGroup = Setting("TT_UITEST_RESOURCE_GROUP");
        Assert.SkipWhen(exe == null || subscription == null || resourceGroup == null,
            "TT_UITEST_EXE・TT_UITEST_SUBSCRIPTION_ID・TT_UITEST_RESOURCE_GROUP が無いため、Azure を使う UI テストはスキップします（scripts/run-desktop-ui-tests.ps1）。");
        var appName = Setting("TT_UITEST_APP_NAME") ?? "ttui";
        var location = Setting("TT_UITEST_LOCATION") ?? "japaneast";

        await using var app = await WpfApp.StartAsync(exe!);
        var page = app.Page;

        // サインイン（UI テスト用のビルドは、起動時に Azure CLI のサインインを使って復元する。できなければ「サインイン」を押す）
        await Ui.WaitUntilAsync(async () => await page.Id("SignIn.SignOut").IsEnabledAsync() || await page.Id("SignIn.SignIn").IsEnabledAsync(),
            "前回のサインインの確認が終わる", LoadTimeout);
        if (!await page.Id("SignIn.SignOut").IsEnabledAsync())
            await page.ClickIdAsync("SignIn.SignIn");
        await Ui.WaitUntilAsync(() => page.Id("SignIn.SignOut").IsEnabledAsync(), "サインインが終わる", SignInTimeout);
        (await page.Id("SignIn.Error").CountAsync()).Should().Be(0);
        (await page.Id("Nav.Deployments").IsEnabledAsync()).Should().BeTrue("サインインすると、デプロイの一覧を使える");

        // 新しくデプロイ: 対象 → DB → パスワード → スペックと利用可能期限 → 確認と実行
        await page.ShowAsync("Wizard");
        await StepAsync(page, "対象");
        await SelectSubscriptionAsync(page, subscription!);
        Log($"サブスクリプションの一覧: {string.Join(" / ", await page.Id("Target.Subscription").Locator("option").AllTextContentsAsync())}");
        // 「サブスクリプションを読み直す」を続けて押しても、一覧が重複せず、選んだサブスクリプションが残る
        await page.ClickIdAsync("Target.Reload");
        await page.ClickIdAsync("Target.Reload");
        await Ui.WaitUntilAsync(() => page.Id("Target.Reload").IsEnabledAsync(), "読み直しが終わる", LoadTimeout);
        (await page.Id("Target.Subscription").Locator("option").AllTextContentsAsync()).Should().OnlyHaveUniqueItems();
        (await page.Id("Target.Subscription").EvaluateAsync<string>("s => s.options[s.selectedIndex]?.text ?? ''")).Should().Contain(subscription);

        // 対象: 次へ進むと誤りを出す（リソースグループが無い）
        await page.Id("Target.ResourceGroup").FillAsync(resourceGroup!);
        await page.Id("Target.AppName").FillAsync(appName);
        await page.Id("Target.Location").FillAsync(location);
        await NextAsync(page, "DB");
        await NextAsync(page, "パスワード");
        // パスワード: 入れないと「次へ」が押せず、誤りを画面の名前で出す（Blazor 版は押してから出すのでなく、押せなくして先に出す。
        // WinUI 3 版から移したときは押す前提のままで、Desktop System Test〔run 50047515133〕で押せずに失敗した）
        await Assertions.Expect(page.Id("Wizard.Next")).ToBeDisabledAsync();
        await Assertions.Expect(page.Id("Wizard.Errors")).ToContainTextAsync("DB のパスワードを 8 文字以上で入力してください。");
        await Assertions.Expect(page.Id("Wizard.Blocked")).ToContainTextAsync("次へ進めません");
        var dbPassword = "Ui" + Guid.NewGuid().ToString("N")[..12] + "!";
        await page.Id("Settings.DbPassword").FillAsync(dbPassword);
        await page.Id("Settings.TrackerPassword").FillAsync("Ui" + Guid.NewGuid().ToString("N")[..12] + "!");
        await NextAsync(page, "スペックと利用可能期限");

        // 確認と実行: 開くと計画を作る。作るリソースが計画に出る
        await NextAsync(page, "確認と実行");
        await Ui.WaitUntilAsync(async () => await page.Id("Deploy.Error").CountAsync() > 0 || await page.Id("Deploy.Start").IsEnabledAsync(),
            "デプロイの計画が出る", LoadTimeout);
        (await page.Id("Deploy.Error").CountAsync()).Should().Be(0, await TextOrEmptyAsync(page, "Deploy.Error"));
        await Assertions.Expect(page.Id("Panel.Wizard")).ToContainTextAsync($"{appName}-env");

        // 今すぐ実行 → 完了の表示 →「実行状況（ログ）を見る」で実行状況の画面。終わると Azure の状態を読み直す
        await page.ClickIdAsync("Deploy.Start");
        await StepAsync(page, "完了");
        await page.ExpectTextAsync("Wizard.ShowJob", "実行状況（ログ）を見る");
        await page.ClickIdAsync("Wizard.ShowJob");
        await Assertions.Expect(page.Id("Panel.Status")).ToBeVisibleAsync();
        await page.ExpectTextAsync("Job.Title", "デプロイ");
        await Ui.WaitUntilAsync(async () => (await page.Id("Job.Status").TextContentAsync() ?? "") is var s && (s.Contains("完了") || s.Contains("失敗")),
            "デプロイが終わる", JobTimeout);
        (await page.Id("Job.Status").TextContentAsync()).Should().Contain("完了", await TextOrEmptyAsync(page, "Job.Error"));
        await Assertions.Expect(page.Id("Status.Summary")).ToContainTextAsync("Container Apps Environment", Within(LoadTimeout));

        // デプロイの一覧: 表の上の絞り込み（リソースグループ）→ 読み込む → 1 行を選んで詳細のパスワードと、期限の変更
        await page.ShowAsync("Deployments");
        await page.TextTargetAsync("deployments", "リソースグループ");
        await page.TextFilterAsync("deployments", resourceGroup!);
        await LoadDeploymentsAsync(page);
        await Assertions.Expect(page.PageText("deployments")).ToContainTextAsync("件目", Within(LoadTimeout));
        await page.SelectDeploymentAsync(appName);
        await page.ClickIdAsync("Row.ShowPasswords");
        await Assertions.Expect(page.Id("Row.DbPassword")).ToHaveTextAsync("••••••••", new() { Timeout = (float)LoadTimeout.TotalMilliseconds });
        await page.ClickIdAsync("Row.TogglePasswords");
        await Assertions.Expect(page.Id("Row.DbPassword")).ToHaveTextAsync(dbPassword);
        await page.Id("Deployments.BatchNoExpiry").CheckAsync();
        await page.ClickIdAsync("Deployments.ChangeExpiry");
        await Assertions.Expect(page.Id("Deployments.BatchMessage")).ToContainTextAsync("1 件の利用可能期限を変えました", Within(LoadTimeout));

        // Azure から削除（リソースグループも）: アプリ名を入れるまで削除できない
        await page.SelectDeploymentAsync(appName);
        await page.ClickIdAsync("Deployments.Delete");
        await Assertions.Expect(page.Id("Panel.Delete")).ToBeVisibleAsync();
        await Assertions.Expect(page.Id("Delete.ConfirmAppName")).ToBeVisibleAsync(new() { Timeout = (float)LoadTimeout.TotalMilliseconds });
        await page.Id("Delete.DeleteResourceGroup").CheckAsync();
        await page.ClickIdAsync("Delete.Plan");
        await Assertions.Expect(page.Id("Panel.Delete")).ToContainTextAsync($"リソースグループ {resourceGroup} も削除します。元に戻せません。", Within(LoadTimeout));
        (await page.Id("Delete.Start").IsEnabledAsync()).Should().BeFalse("アプリ名を入れるまで削除できない");
        await page.Id("Delete.ConfirmAppName").FillAsync(appName);
        await page.ClickIdAsync("Delete.Start");
        await Assertions.Expect(page.Id("Panel.Status")).ToBeVisibleAsync();
        await page.ExpectTextAsync("Job.Title", "削除");

        // 同じ対象のジョブがあれば計画できない（完了の表示の「続けてデプロイ」で対象に戻ると、同じ対象のジョブを知らせる）
        await page.ShowAsync("Wizard");
        await StepAsync(page, "完了");
        await page.ClickIdAsync("Wizard.Continue");
        await StepAsync(page, "対象");
        await page.ExpectTextAsync("Wizard.ActiveJobNotice", "削除（");
        await NextAsync(page, "DB");
        await NextAsync(page, "パスワード");
        await NextAsync(page, "スペックと利用可能期限");
        await NextAsync(page, "確認と実行");
        await Assertions.Expect(page.Id("Deploy.Error")).ToContainTextAsync("この対象のジョブ", Within(LoadTimeout));

        // 別の対象を 1 時間後の予定に追加し、ジョブの一覧で取り消す（本物のデプロイは始めない）
        var second = appName + "b";
        await page.ClickIdAsync("Wizard.Step1");
        await StepAsync(page, "対象");
        await page.Id("Target.AppName").FillAsync(second);
        (await page.Id("Wizard.ActiveJobNotice").CountAsync()).Should().Be(0, "別の対象にはジョブが無い");
        await NextAsync(page, "DB");
        await NextAsync(page, "パスワード");
        await NextAsync(page, "スペックと利用可能期限");
        await NextAsync(page, "確認と実行");
        await Ui.WaitUntilAsync(() => page.Id("Deploy.Schedule").IsEnabledAsync(), "2 つ目の対象の計画が出る", LoadTimeout);
        await page.ScheduleInAnHourAsync("Deploy.Schedule");
        await page.ClickIdAsync("Deploy.Schedule");
        await StepAsync(page, "完了");
        await page.ExpectTextAsync("Wizard.ShowJob", "ジョブの一覧を見る");
        await page.ClickIdAsync("Wizard.ShowJob");
        await Assertions.Expect(page.Id("Panel.Jobs")).ToBeVisibleAsync();
        await page.ExpectTextAsync("Jobs.Banner", "予定 1");
        var secondTarget = $"{resourceGroup} / {second}";
        var row = page.RowWith("Jobs", "Target", secondTarget);
        await Assertions.Expect(row.Locator("td[data-key='State']")).ToContainTextAsync("予定");
        await row.ClickAsync();
        await page.ClickIdAsync("Jobs.CancelSelected");
        await Assertions.Expect(row.Locator("td[data-key='State']")).ToContainTextAsync("取り消し");
        await page.ExpectTextAsync("Jobs.Message", "1 件の取り消し");

        // 削除（リソースグループを含む）が終わるのを待つ
        await Ui.WaitUntilAsync(async () => !(await page.Id("Jobs.Count").TextContentAsync() ?? "").Contains("終わっていないもの"), "終わっていないジョブが無くなる", JobTimeout);
        Log($"ジョブ: {await page.Id("Panel.Jobs").InnerTextAsync()}");
        await Assertions.Expect(page.Id("Panel.Jobs")).ToContainTextAsync($"リソースグループ {resourceGroup} も削除しました。");

        // 削除した後は、一覧に出ない
        await page.ShowAsync("Deployments");
        await LoadDeploymentsAsync(page);
        await Assertions.Expect(page.PageText("deployments")).ToContainTextAsync("表示するデプロイはありません", Within(LoadTimeout));
    }

    // デプロイの一覧の「読み込む」を押し、読み込みが始まってから終わるのを待つ。押した直後はまだ始まっておらず「読み込む」が押せるため、
    // それだけを待つと読み込みの途中で行を選んでしまい、終わったときに行が作り直されて、読んだパスワードが前の行に残った
    // （Desktop System Test、run 50048993664）
    private static async Task LoadDeploymentsAsync(IPage page)
    {
        await page.ClickIdAsync("Deployments.Load");
        var until = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (DateTime.UtcNow < until
               && await page.Id("Deployments.Busy").CountAsync() == 0 && await page.Id("Deployments.Load").IsEnabledAsync())
            await Task.Delay(50);
        await Ui.WaitUntilAsync(async () => await page.Id("Deployments.Busy").CountAsync() == 0 && await page.Id("Deployments.Load").IsEnabledAsync(),
            "デプロイの一覧の読み込みが終わる", LoadTimeout);
    }

    // ウィザードの今の手順（「対象（1 / 5）」「完了」など）
    private static Task StepAsync(IPage page, string step) =>
        Assertions.Expect(page.Id("Wizard.Step")).ToContainTextAsync(step, Within(LoadTimeout));

    private static async Task NextAsync(IPage page, string step)
    {
        await page.ClickIdAsync("Wizard.Next");
        await StepAsync(page, step);
    }

    // サブスクリプションの一覧が読めるまで待ち、ID を含むものを選ぶ
    private static async Task SelectSubscriptionAsync(IPage page, string subscription)
    {
        var select = page.Id("Target.Subscription");
        string? label = null;
        await Ui.WaitUntilAsync(async () =>
        {
            label = (await select.Locator("option").AllTextContentsAsync()).FirstOrDefault(t => t.Contains(subscription, StringComparison.OrdinalIgnoreCase));
            return label != null;
        }, $"サブスクリプション {subscription} が一覧に出る", LoadTimeout);
        await select.SelectOptionAsync(new SelectOptionValue { Label = label! });
    }

    private static async Task<string> TextOrEmptyAsync(IPage page, string id) =>
        await page.Id(id).CountAsync() > 0 ? await page.Id(id).First.InnerTextAsync() : "";

    private static void Log(string message) => TestContext.Current.TestOutputHelper?.WriteLine(message);

    /// <summary>WPF のホストを、CDP のポートと一時的なデータのフォルダーで起動し、WebView2 につないだページ。</summary>
    private sealed class WpfApp : IAsyncDisposable
    {
        private readonly Process _process;
        private readonly IPlaywright _playwright;
        private readonly string _root;

        private WpfApp(Process process, IPlaywright playwright, IPage page, string root)
        {
            _process = process;
            _playwright = playwright;
            Page = page;
            _root = root;
        }

        public IPage Page { get; }

        public static async Task<WpfApp> StartAsync(string exe)
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            var root = Path.Combine(Path.GetTempPath(), "ttdeploytool-azure-ui", Guid.NewGuid().ToString("N"));
            var start = new ProcessStartInfo(exe) { UseShellExecute = false };
            start.Environment["TT_BLAZOR_CDP_PORT"] = port.ToString(System.Globalization.CultureInfo.InvariantCulture);
            start.Environment["TT_BLAZOR_USER_DATA"] = Path.Combine(root, "webview2");
            start.Environment["TT_BLAZOR_DATA_DIRECTORY"] = Path.Combine(root, "data");
            var process = Process.Start(start)!;
            var clock = Stopwatch.StartNew();
            using (var http = new HttpClient { Timeout = TimeSpan.FromSeconds(2) })
            {
                while (true)
                {
                    try
                    {
                        await http.GetStringAsync($"http://127.0.0.1:{port}/json/version");
                        break;
                    }
                    catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && clock.Elapsed < TimeSpan.FromSeconds(120))
                    {
                        process.HasExited.Should().BeFalse("WPF のホストが CDP のポートを開く前に終わった");
                        await Task.Delay(200);
                    }
                }
            }
            var playwright = await Playwright.CreateAsync();
            var browser = await playwright.Chromium.ConnectOverCDPAsync($"http://127.0.0.1:{port}");
            IPage? page = null;
            for (var i = 0; i < 300 && page == null; i++)
            {
                page = browser.Contexts.SelectMany(c => c.Pages).FirstOrDefault();
                if (page == null)
                    await Task.Delay(200);
            }
            await page!.Locator("[data-id='Panel.Target']").WaitForAsync(new() { Timeout = 60_000 });
            return new WpfApp(process, playwright, page, root);
        }

        public ValueTask DisposeAsync()
        {
            if (!_process.HasExited)
                _process.Kill(entireProcessTree: true);
            _process.Dispose();
            _playwright.Dispose();
            // アプリの診断用のログ（パスワード・トークン・アカウント名は含まない）を、テストの結果のフォルダーに残す
            if (Environment.GetEnvironmentVariable("TT_UITEST_RESULTS_DIRECTORY") is { Length: > 0 } results && Directory.Exists(Path.Combine(_root, "data", "logs")))
            {
                Directory.CreateDirectory(results);
                foreach (var log in Directory.GetFiles(Path.Combine(_root, "data", "logs")))
                    File.Copy(log, Path.Combine(results, Path.GetFileName(log)), overwrite: true);
            }
            try
            {
                Directory.Delete(_root, recursive: true);
            }
            catch (IOException)
            {
                // WebView2 のプロセスが残っていれば、消せないことがある
            }
            return ValueTask.CompletedTask;
        }
    }
}
