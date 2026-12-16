using FlaUI.Core.WindowsAPI;
using FluentAssertions;
using TTDeployTool.Controller.Desktop.Fixtures;
using Xunit;
using static TTDeployTool.Controller.Desktop.UITests.MockUiTests;

namespace TTDeployTool.Controller.Desktop.UITests;

/// <summary>
/// 左のメニューの幅・畳む・アカウントの欄とメニュー・料金の数える範囲（No.94。Blazor 版の desktop-blazor-hybrid.md の 16.24・16.25 と同じ仕様）のモックの UI テスト。
/// 幅の決まり（180〜420・10 ずつ・保存）、アカウントのメニューの項目、削除したデプロイの料金は Core の AccountAndNavigationTests・DeletedDeploymentCostTests で確かめている。
/// ここでは、画面の部品が Core につながることを見る。
/// </summary>
public class MockAccountTests
{
    [Fact]
    public void The_Account_Menu_Should_Copy_The_Name_And_Open_The_Portal() => WithFixture(app =>
    {
        // サインインする前は「サインインする」だけ
        app.Invoke("Nav.Account");
        app.FindAnywhere("Menu.Account.SignIn");
        AppSession.Press(VirtualKeyShort.ESCAPE);

        SignIn(app);
        app.TextOf("Account.Name").Should().NotContain("@", "1 行目はユーザー名");
        app.TextOf("Account.Domain").Should().StartWith("@", "2 行目はドメイン");
        app.Invoke("Nav.Account");
        app.FindAnywhere("Account.Menu").Name.Should().Contain("@", "メニューの頭に全文");
        app.FindAnywhere("Menu.Account.Copy").Patterns.Invoke.Pattern.Invoke();
        AppSession.WaitUntil(() => AppSession.Clipboard().Contains('@'), "アカウント名がコピーされる");

        app.Invoke("Nav.Account");
        // 押すとメニューが閉じるため、先にほかの項目を確かめる
        app.FindAnywhere("Menu.Account.SignOut");
        app.FindAnywhere("Menu.Account.Switch");
        app.FindAnywhere("Menu.Account.Portal").Patterns.Invoke.Pattern.Invoke();
        AppSession.WaitUntil(() => Events().Any(e => e.Kind == FixtureEvents.OpenUri && e.Text.StartsWith("https://portal.azure.com/", StringComparison.Ordinal)), "Azure Portal を開く");
    });

    [Fact]
    public void The_Cost_Band_Should_Say_What_It_Counts_And_Open_Cost_Management() => WithFixture(app =>
    {
        SignIn(app);
        Load(app);
        app.TextOf("Deployments.Cost.Scope").Should().NotBeEmpty("料金の目安が数える範囲を書く");
        app.Exists("Deployments.Cost.Deleted").Should().BeFalse("このアプリで削除したデプロイが無ければ出さない");
        app.Invoke("Deployments.Cost.OpenCostManagement");
        AppSession.WaitUntil(() => Events().Any(e => e.Kind == FixtureEvents.OpenUri && e.Text.Contains("CostManagement", StringComparison.Ordinal)), "Cost Management を開く");
    });

    [Fact]
    public void The_Pane_Width_And_Collapse_Should_Survive_A_Restart() => WithFixture(app =>
    {
        // 幅は、左のメニューの項目（サインイン）の幅で測る（つまみは中身の無い部品のため、UI Automation の位置が 0 で返った。CI run 49744135279）
        int PaneWidth(AppSession a) => a.Find("Nav.Target").BoundingRectangle.Width;
        var before = PaneWidth(app);
        // つまみにフォーカスして → を 2 回（10 ずつ）
        app.Find("Nav.Grip").Focus();
        AppSession.Press(VirtualKeyShort.RIGHT);
        AppSession.Press(VirtualKeyShort.RIGHT);
        var now = before;
        AppSession.TryWait(() => Math.Abs((now = PaneWidth(app)) - (before + 20)) <= 3, null);
        now.Should().BeCloseTo(before + 20, 3, $"→ を 2 回で 20 広がる（前 {before}・後 {now}）");
        var widened = PaneWidth(app);

        app.CloseAndWait().Should().BeTrue("ジョブが無ければ閉じると終わる");
        using (var again = AppSession.Launch())
        {
            AppSession.WaitUntil(() => Math.Abs(PaneWidth(again) - widened) <= 3, "幅は起動し直しても同じ");
            // ≡ で畳むと、つまみは出さない。起動し直しても畳んだまま
            again.FindAnywhere("TogglePaneButton").Patterns.Invoke.Pattern.Invoke();
            AppSession.WaitUntil(() => PaneWidth(again) < 100 && !again.Exists("Nav.Grip"), "畳むとアイコンだけの幅になり、つまみを出さない");
            again.CloseAndWait().Should().BeTrue();
        }
        using var third = AppSession.Launch();
        AppSession.WaitUntil(() => PaneWidth(third) < 100, "畳んだのは起動し直しても同じ");
        third.Exists("Nav.Grip").Should().BeFalse();
    }, layout: false);
}
