<#
.SYNOPSIS
  デスクトップアプリ（Blazor Hybrid の WPF のホスト）の Store 用のパッケージ（.msixupload。署名なし。x64・arm64）を作り、中身を確かめる
  （docs/design/desktop/desktop-blazor-hybrid.md の 16.27、docs/design/desktop/desktop-app-store.md の 4）。

.DESCRIPTION
  release.yml の desktop ジョブと、CI（ci.yml の blazor-prototype-windows）が同じ作り方で使う。
  1. マニフェストの版をタグの X.Y.Z.0 に、ID を Partner Center の値にする（set-msix-identity.ps1。Name を渡さなければ TTDeployTool）
  2. .wapproj（Windows Application Packaging Project）で、x64 と arm64 のバンドルの .msixupload を作る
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
# 試作の ID（TTDeployTool.BlazorPrototype。CI で WinUI 3 版と並べて入れるための名前）のまま出さない
$identityName = if ($Name) { $Name } else { "TTDeployTool" }
& "$PSScriptRoot/set-msix-identity.ps1" -Manifest $manifest -Tag $Tag -Name $identityName -Publisher $Publisher -PublisherDisplayName $PublisherDisplayName

$out = [IO.Path]::GetFullPath($OutputDir) + [IO.Path]::DirectorySeparatorChar
# .wapproj は参照のライブラリにも RID で問い合わせるため、両方のアーキテクチャの RID で復元する（無いと NETSDK1047。src/Directory.Build.props の DesktopStoreBuild）
msbuild src/TTDeployTool.Controller.Desktop.Blazor.Package/TTDeployTool.Controller.Desktop.Blazor.Package.wapproj /restore `
    /p:Configuration=Release /p:Platform=x64 /p:DesktopStoreBuild=true /p:WindowsPackageType=MSIX `
    "/p:AppxBundlePlatforms=x64|arm64" /p:AppxBundle=Always /p:UapAppxPackageBuildMode=StoreUpload `
    /p:AppxPackageSigningEnabled=false "/p:AppxPackageDir=$out" "/p:DesktopClientId=$ClientId"
if ($LASTEXITCODE -ne 0) { throw "Store 用のパッケージを作れませんでした（msbuild の終了コード $LASTEXITCODE）。" }

if ($Tag -notmatch '^v(\d+\.\d+\.\d+)$') { throw "タグ '$Tag' は vX.Y.Z の形ではありません。" }
& "$PSScriptRoot/check-msix.ps1" -PackageDir $OutputDir -ExpectedVersion "$($Matches[1]).0"
