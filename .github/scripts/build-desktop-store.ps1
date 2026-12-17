<#
.SYNOPSIS
  デスクトップアプリ（Blazor Hybrid の WPF のホスト）の Store 用のパッケージ（.msixupload。署名なし。x64・arm64）を作り、中身を確かめる
  （docs/design/desktop/desktop-blazor-hybrid.md の 16.27、docs/design/desktop/desktop-app-store.md の 4）。

.DESCRIPTION
  release.yml の desktop ジョブと、CI（ci.yml の blazor-prototype-windows）が同じ作り方で使う。
  1. マニフェストの版をタグの X.Y.Z.0 に、ID を Partner Center の値にする（set-msix-identity.ps1。渡さなければマニフェストの TTDeployTool / CN=TTDeployTool のまま）
  2. .wapproj（Windows Application Packaging Project）で、x64 と arm64 のバンドルの .msixupload を作る（パスの長さの上限を避けるため、subst の短いドライブ名で）
  3. .msixupload の中のマニフェストを確かめる（check-msix.ps1）
  マニフェストは書き換えたままにする（CI では、後の手順のために呼び出し側で戻す）。

.EXAMPLE
  ./.github/scripts/build-desktop-store.ps1 -Tag v1.0.0 -OutputDir AppPackages
#>
#Requires -Version 7
param(
    [Parameter(Mandatory)] [string] $Tag,
    [Parameter(Mandatory)] [string] $OutputDir,
    [string] $Name,
    [string] $Publisher,
    [string] $PublisherDisplayName,
    [string] $ClientId
)
$ErrorActionPreference = "Stop"

$manifest = "src/TTDeployTool.Controller.Desktop.Blazor.Package/Package.appxmanifest"
& "$PSScriptRoot/set-msix-identity.ps1" -Manifest $manifest -Tag $Tag -Name $Name -Publisher $Publisher -PublisherDisplayName $PublisherDisplayName

$out = [IO.Path]::GetFullPath($OutputDir) + [IO.Path]::DirectorySeparatorChar
# arm64 のアップロード用のレイアウト（obj\arm64\Release\PackageUploadLayout\...\wwwroot\_content\...）が 260 文字を超えて
# コピーできなかった（MSB3021。CI、2026-12-17）ため、リポジトリを短いドライブ名（subst）に割り当てて、そこでビルドする
$root = (Resolve-Path "$PSScriptRoot/../..").Path
$used = @(Get-PSDrive -PSProvider FileSystem | ForEach-Object Name)
$letter = @("T", "S", "R", "Q", "P") | Where-Object { $used -notcontains $_ } | Select-Object -First 1
if (-not $letter) { throw "subst に使える空きのドライブ名がありません。" }
subst "${letter}:" $root
if ($LASTEXITCODE -ne 0) { throw "subst ${letter}: に失敗しました（終了コード $LASTEXITCODE）。" }
Push-Location "${letter}:\"
try {
    # .wapproj は参照のライブラリにも RID で問い合わせるため、両方のアーキテクチャの RID で復元する（無いと NETSDK1047。src/Directory.Build.props の DesktopStoreBuild）
    msbuild src/TTDeployTool.Controller.Desktop.Blazor.Package/TTDeployTool.Controller.Desktop.Blazor.Package.wapproj /restore `
        /p:Configuration=Release /p:Platform=x64 /p:DesktopStoreBuild=true /p:WindowsPackageType=MSIX `
        "/p:AppxBundlePlatforms=x64|arm64" /p:AppxBundle=Always /p:UapAppxPackageBuildMode=StoreUpload `
        /p:AppxPackageSigningEnabled=false "/p:AppxPackageDir=$out" "/p:DesktopClientId=$ClientId"
    $code = $LASTEXITCODE
}
finally {
    Pop-Location
    subst "${letter}:" /D
}
if ($code -ne 0) { throw "Store 用のパッケージを作れませんでした（msbuild の終了コード $code）。" }

if ($Tag -notmatch '^v(\d+\.\d+\.\d+)$') { throw "タグ '$Tag' は vX.Y.Z の形ではありません。" }
& "$PSScriptRoot/check-msix.ps1" -PackageDir $OutputDir -ExpectedVersion "$($Matches[1]).0"
