<#
.SYNOPSIS
  デスクトップアプリ（Blazor Hybrid の WPF のホスト）の、本物の Azure を使う UI テストを、手元の Windows で実行する。
  手順は docs/design/desktop/desktop-ui-tests.md の 6・7（desktop-blazor-hybrid.md の 16.28 で Blazor Hybrid 版に移した）。

.DESCRIPTION
  WPF のホストの UI テスト用のビルド（/p:UiTestSignIn=true。WAM の代わりに Azure CLI のサインインを使う）を作り、
  テスト（tests/TTDeployTool.Controller.Desktop.Blazor.BrowserTests の AzureUiTests）がそれを起動して、WebView2 に CDP でつないで操作する。
  サブスクリプションの読み込み、デプロイ（計画 → 実行）、デプロイの一覧、削除までを確かめる。先に az login でサインインしておく。
  Azure にリソースを作るため、実行の前に、作るもの・料金・後片付けを示して確認を求める。
  結果（trx・診断用のログの写し）は TestResults/desktop-ui に置く。

.EXAMPLE
  az login
  ./scripts/run-desktop-ui-tests.ps1 -SubscriptionId <ID>
  ./scripts/run-desktop-ui-tests.ps1 -SubscriptionId <ID> -ResourceGroup rg-ttui-test -Location japaneast
#>
param(
    [Parameter(Mandatory)] [string] $SubscriptionId,
    [string] $ResourceGroup = "rg-ttui-$(Get-Date -Format 'yyyyMMddHHmm')",
    [string] $AppName = "ttui",
    [string] $Location = "japaneast"
)
$ErrorActionPreference = "Stop"
$repo = Split-Path -Parent $PSScriptRoot

if (-not (Get-Command az -ErrorAction SilentlyContinue)) { throw "Azure CLI（az）がありません。UI テスト用のビルドは Azure CLI のサインインを使います。" }
az account show --output none 2>$null
if ($LASTEXITCODE -ne 0) { throw "Azure CLI にサインインしていません。先に az login を実行してください。" }

Write-Host @"
次の内容で、本物の Azure を使う UI テストを実行します。
  サブスクリプション: $SubscriptionId
  リソースグループ:   $ResourceGroup（無ければアプリが作ります）
  アプリ名:           $AppName（Container Apps Environment と 3 つの Container App を作り、最後にアプリの削除で消します）
  リージョン:         $Location
  サインイン:         Azure CLI（az login）のアカウント
所要時間は 20〜30 分で、Azure Container Apps の料金が発生します。
テストが途中で止まったときのため、テストの後にリソースグループを削除するかを確認します。
"@
if ((Read-Host "実行しますか？ (yes/no)") -ne "yes") {
    Write-Host "取りやめました。"
    exit 1
}

# UI テスト用のビルド（Azure CLI のサインイン）を作る
$app = Join-Path $repo "artifacts/ui-test-app"
dotnet build (Join-Path $repo "src/TTDeployTool.Controller.Desktop.Blazor.Wpf/TTDeployTool.Controller.Desktop.Blazor.Wpf.csproj") `
    --configuration Release -p:Platform=x64 -p:UiTestSignIn=true -p:OutDir="$app\"
if ($LASTEXITCODE -ne 0) { throw "UI テスト用のビルドに失敗しました。" }

# 設定する環境変数は、終了時に元に戻す（あとで普通に dotnet test を実行したときに、料金の発生するテストを実行しないように）
$names = "TT_UITEST_EXE", "TT_UITEST_SUBSCRIPTION_ID", "TT_UITEST_RESOURCE_GROUP", "TT_UITEST_APP_NAME", "TT_UITEST_LOCATION", "TT_UITEST_RESULTS_DIRECTORY"
$saved = @{}
foreach ($name in $names) { $saved[$name] = [Environment]::GetEnvironmentVariable($name) }

$results = Join-Path $repo "TestResults/desktop-ui"
# global.json（Microsoft.Testing.Platform を使う設定）を読むため、リポジトリのディレクトリで実行する
Push-Location $repo
try {
    $env:TT_UITEST_EXE = Join-Path $app "ttdeploytool-blazor.exe"
    $env:TT_UITEST_SUBSCRIPTION_ID = $SubscriptionId
    $env:TT_UITEST_RESOURCE_GROUP = $ResourceGroup
    $env:TT_UITEST_APP_NAME = $AppName
    $env:TT_UITEST_LOCATION = $Location
    $env:TT_UITEST_RESULTS_DIRECTORY = $results

    # Azure を使うテストだけを実行する
    dotnet test --project (Join-Path $repo "tests/TTDeployTool.Controller.Desktop.Blazor.BrowserTests") --configuration Release -- `
        --filter-class TTDeployTool.Controller.Desktop.Blazor.BrowserTests.AzureUiTests `
        --output detailed --report-xunit-trx "--results-directory=$results"
    $exitCode = $LASTEXITCODE
}
finally {
    Pop-Location
    foreach ($name in $names) { [Environment]::SetEnvironmentVariable($name, $saved[$name]) }
}

Write-Host ($exitCode -eq 0 ? "UI テストは成功しました。" : "UI テストは失敗しました（結果: $results）。途中で止まった場合は、作ったリソースが残っています。")
if ((Read-Host "リソースグループ $ResourceGroup を削除しますか？（中のリソースもすべて消えます） (yes/no)") -eq "yes") {
    az group delete --subscription $SubscriptionId --name $ResourceGroup --yes --no-wait
    Write-Host "削除を始めました（数分かかります）。"
}
exit $exitCode
